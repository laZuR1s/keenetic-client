using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KeeneticClients;

internal record Policy(string Id, string Name);
internal record Device(string Mac, string Name, string Ip, bool Active, bool Registered, string PolicyId, string PolicyName)
{
    public string Status => Active ? "В сети" : "Не в сети";
    public string Dot => Active ? "#77D4AE" : "#686975";
}

internal sealed class RouterApi : IDisposable
{
    private readonly HttpClient http;
    public RouterApi(Uri router, CookieContainer cookies)
    {
        http = new HttpClient(new HttpClientHandler { CookieContainer = cookies, AllowAutoRedirect = false, UseProxy = false })
            { BaseAddress = router, Timeout = TimeSpan.FromSeconds(12) };
        http.DefaultRequestHeaders.Referrer = router;
        http.DefaultRequestHeaders.Add("Origin", router.GetLeftPart(UriPartial.Authority));
        http.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");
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
            throw new InvalidOperationException("Keenetic отклонил вход. Проверьте логин и пароль.");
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

    public async Task Apply(Device device, Policy policy, List<Policy> policies)
    {
        var current = (await Devices(policies)).SingleOrDefault(x => x.Mac == device.Mac);
        if (current?.Registered != true || current.PolicyId != device.PolicyId)
            throw new InvalidOperationException("Карточка изменилась. Обновите список и повторите выбор.");
        if (policy.Id == "") await Request("/rci/ip/hotspot/host/policy", new { mac = device.Mac, no = true });
        else await Request("/rci/ip/hotspot/host", new { mac = device.Mac, policy = policy.Id });
        if (!(await Devices(policies)).Any(x => x.Mac == device.Mac && x.PolicyId == policy.Id))
            throw new InvalidOperationException("Роутер не подтвердил выбранную политику.");
        try { await Request("/rci/system/configuration/save", new { }); }
        catch (Exception e) { throw new InvalidOperationException("Политика применена, но сохранение после перезапуска не подтверждено.", e); }
    }

    public void Dispose() => http.Dispose();
}
