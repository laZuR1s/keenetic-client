using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KeeneticClients;

internal sealed partial class RouterApi : IDisposable
{
    private readonly HttpClient http;
    private readonly CookieContainer session;
    private bool canRecover;
    private bool disposed;
    internal Func<LoginProfile?> SavedLogin { get; init; } = LoginProfile.Load;

    internal void BeginAction(bool allowRecovery = true) => canRecover = allowRecovery;

    internal event Action<bool>? Recovering;
    private Task? recovery;
    private int epoch;
    private bool rejected;

    private Task Recover()
    {
        canRecover = false;
        if (recovery is { IsCompleted: false }) return recovery;
        if (rejected || disposed) throw new HttpRequestException("Требуется вход.", null, HttpStatusCode.Unauthorized);
        return recovery = Authenticate();
    }

    private async Task Authenticate()
    {
        Recovering?.Invoke(true);
        try
        {
            await RestoreSession();
            epoch++;
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            rejected = true;
            throw;
        }
        finally { Recovering?.Invoke(false); }
    }

    private async Task RestoreSession()
    {
        var router = http.BaseAddress!;
        if (disposed || SavedLogin() is not { } profile || profile.Router != router)
            throw new HttpRequestException("Войдите в Keenetic.", null, HttpStatusCode.Unauthorized);
        foreach (Cookie cookie in session.GetAllCookies()) cookie.Expired = true;
        await SignIn(profile.Login, profile.Password);
        if (!disposed) SessionCache.Save(router, session);
    }

    // Чтение → при 401 общий повторный вход → одна повторная попытка чтения.
    // Если epoch уже изменился, другой запрос успел восстановить сессию.
    private async Task<T> AuthorizedRead<T>(Func<Task<T>> read, bool independent = false)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        var before = epoch;
        if (recovery is { IsCompleted: false } pending) await pending;
        try { return await read(); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized)
        {
            if (before == epoch)
            {
                if (!independent && !canRecover) throw;
                await Recover();
            }
            return await read();
        }
    }

    internal Task<(List<Policy> Policies, List<Device> Devices)> ReadState() => AuthorizedRead(async () =>
    {
        var available = await Policies();
        return (available, await Devices(available));
    });

    public RouterApi(Uri router, CookieContainer cookies)
    {
        session = cookies;
        http = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false, UseProxy = false })
            { BaseAddress = router, Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.Referrer = router;
        http.DefaultRequestHeaders.Add("Origin", router.GetLeftPart(UriPartial.Authority));
        http.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
    }

    internal RouterApi(Uri router, HttpMessageHandler transport)
    {
        session = new CookieContainer();
        http = new HttpClient(transport) { BaseAddress = router };
    }

    public async Task SignIn(string login, string password)
    {
        using var challenge = await http.GetAsync("/auth");
        if (challenge.StatusCode != HttpStatusCode.Unauthorized ||
            !challenge.Headers.TryGetValues("X-NDM-Realm", out var realms) ||
            !challenge.Headers.TryGetValues("X-NDM-Challenge", out var challenges))
            throw new InvalidOperationException("По этому адресу не получен запрос авторизации Keenetic. Проверьте адрес и протокол.");

        static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
        var secret = System.Text.Encoding.UTF8.GetBytes($"{login}:{realms.Single()}:{password}");
        string digest;
        try { digest = Hex(System.Security.Cryptography.MD5.HashData(secret)); }
        finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(secret); }
        var proof = Hex(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(challenges.Single() + digest)));
        using var result = await http.PostAsJsonAsync("/auth", new { login, password = proof });
        if (result.StatusCode == HttpStatusCode.Unauthorized)
            throw new HttpRequestException("Keenetic отклонил вход. Проверьте логин и пароль.", null, HttpStatusCode.Unauthorized);
        result.EnsureSuccessStatusCode();
        await Policies();
    }

    private async Task<JsonNode> Request(string path, object? data = null)
    {
        using var response = data == null ? await http.GetAsync(path) : await http.PostAsJsonAsync(path, data);
        response.EnsureSuccessStatusCode();
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync()) ?? throw new JsonException("Пустой ответ Keenetic.");
        CheckStatus(json);
        return json;
    }

    private static void CheckStatus(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            if (obj["status"] is JsonValue value && value.ToString() == "error")
                throw new InvalidOperationException(obj["message"]?.ToString() ?? "Keenetic отклонил команду.");
            foreach (var child in obj) CheckStatus(child.Value);
        }
        else if (node is JsonArray list)
            foreach (var child in list) CheckStatus(child);
    }

    public async Task<List<Policy>> Policies()
    {
        var result = new List<Policy> { new("", "По умолчанию") };
        foreach (var (id, item) in (await Request("/rci/show/ip/policy")).AsObject())
            result.Add(new(id, item?["description"]?.ToString() ?? id));
        return result;
    }

    public async Task<List<Device>> Devices(List<Policy> policies)
    {
        var hosts = (await Request("/rci/show/ip/hotspot"))["host"]?.AsArray() ?? throw new JsonException("Список клиентов недоступен.");
        var devices = new List<Device>();
        foreach (var host in hosts.OfType<JsonObject>())
        {
            var mac = host["mac"]?.ToString();
            if (string.IsNullOrWhiteSpace(mac)) continue;
            var name = new[] { host["name"]?.ToString(), host["hostname"]?.ToString(), mac }.First(s => !string.IsNullOrWhiteSpace(s))!;
            var id = host["policy"]?.ToString() ?? "";
            devices.Add(new(mac, name, host["ip"]?.ToString() ?? "", (bool?)host["active"] == true,
                (bool?)host["registered"] == true, id, policies.Find(x => x.Id == id)?.Name ?? id));
        }
        return devices.OrderByDescending(d => d.Active).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal async Task<Traffic> TrafficFor(string mac, int detail)
    {
        var batch = new[] { "rxbytes", "txbytes", "rxspeed", "txspeed" }.Select(attribute =>
            new { show = new { ip = new { hotspot = new { mac, rrd = new { attribute,
                detail = attribute.EndsWith("speed", StringComparison.Ordinal) ? 0 : detail } } } } }).ToArray();
        return await AuthorizedRead(async () => Traffic.Parse(await Request("/rci/", batch), detail), true);
    }

    // Потерянный ответ не означает, что запись не прошла. Сначала сверяем политику по MAC.
    // Если назначение уже изменилось как нужно, остаётся сохранить конфигурацию.
    public async Task Apply(Device device, Policy policy, List<Policy> policies)
    {
        if (!policies.Any(p => p.Id == policy.Id))
            throw new InvalidOperationException("Политика недоступна. Повторите выбор.");
        var sent = false;
        var confirmed = false;
        Exception? lostReply = null;
        try
        {
            while (true)
            {
                var state = await ReadState();
                var current = state.Devices.SingleOrDefault(x => string.Equals(x.Mac, device.Mac, StringComparison.OrdinalIgnoreCase));
                if (current?.Registered != true || !state.Policies.Any(p => p.Id == policy.Id))
                    throw new InvalidOperationException("Устройство или политика недоступны. Повторите выбор.");
                if (sent && current.PolicyId == policy.Id)
                {
                    confirmed = true;
                    lostReply = null;
                    try
                    {
                        await Request("/rci/system/configuration/save", new { });
                        return;
                    }
                    catch (HttpRequestException e) when (canRecover && e.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        await Recover();
                        continue; // Confirm the assignment again before saving.
                    }
                }
                confirmed = false;
                if (current.PolicyId != device.PolicyId)
                    throw new InvalidOperationException($"Назначение изменилось. Сейчас «{current.PolicyName}». Повторите выбор.");
                if (sent && lostReply is not HttpRequestException { StatusCode: HttpStatusCode.Unauthorized })
                {
                    var reason = lostReply switch
                    {
                        OperationCanceledException => "Истекло время ожидания.",
                        HttpRequestException => "Связь с роутером прервалась.",
                        _ => "Изменение не подтверждено."
                    };
                    throw new InvalidOperationException($"Сейчас «{current.PolicyName}». {reason} Повторите выбор.");
                }

                sent = true;
                lostReply = null;
                try
                {
                    if (policy.Id == "") await Request("/rci/ip/hotspot/host/policy", new { mac = device.Mac, no = true });
                    else await Request("/rci/ip/hotspot/host", new { mac = device.Mac, policy = policy.Id });
                }
                catch (HttpRequestException e) when (canRecover && e.StatusCode == HttpStatusCode.Unauthorized)
                {
                    lostReply = e;
                    await Recover();
                }
                catch (Exception e) when (e is TaskCanceledException or JsonException or HttpRequestException { StatusCode: null or >= HttpStatusCode.InternalServerError })
                {
                    lostReply = e; // Reconcile an ambiguous write without blindly submitting it twice.
                }
            }
        }
        catch (Exception e) when (confirmed)
        {
            throw new InvalidOperationException("Политика применена, сохранение после перезапуска не подтверждено.", e);
        }
        catch (Exception e) when (sent && e is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new InvalidOperationException("Результат назначения не подтверждён.", e);
        }
    }

    public void Dispose()
    {
        disposed = true;
        http.Dispose();
    }
}
