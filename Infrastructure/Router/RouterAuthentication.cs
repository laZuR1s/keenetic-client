using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KeeneticClients;

internal enum LoginError { Offline, Timeout, Certificate, Address, Unsupported, Rejected, Limited, Denied, Data, Signature }

internal sealed class LoginException(LoginError reason, HttpStatusCode? status = null)
    : HttpRequestException(Describe(reason), null, status)
{
    internal LoginError Reason => reason;

    private static string Describe(LoginError error) => error switch
    {
        LoginError.Offline => Ui.T("Роутер недоступен. Проверьте сеть и адрес.", "Router unavailable. Check your network and address."),
        LoginError.Timeout => Ui.T("Роутер не ответил вовремя. Проверьте подключение.", "Router timed out. Check your connection."),
        LoginError.Certificate => Ui.T("Не удалось установить защищённое соединение. Проверьте адрес и сертификат.", "Secure connection failed. Check the address and certificate."),
        LoginError.Address => Ui.T("Проверьте адрес панели Keenetic, порт и протокол HTTP или HTTPS.", "Check the Keenetic address, port and HTTP or HTTPS scheme."),
        LoginError.Unsupported => Ui.T("Способ входа не поддерживается или ответ Keenetic неполный.", "Unsupported sign-in method or incomplete Keenetic response."),
        LoginError.Rejected => Ui.T("Keenetic отклонил вход. Проверьте учётную запись и пароль.", "Keenetic rejected sign-in. Check your account and password."),
        LoginError.Limited => Ui.T("Keenetic ограничил попытки входа. Подождите перед повторной попыткой.", "Keenetic limited sign-in attempts. Wait before trying again."),
        LoginError.Denied => Ui.T("Недостаточно прав. Проверьте доступ к панели и политикам Keenetic.", "Insufficient permissions. Check access to the Keenetic dashboard and policies."),
        LoginError.Signature => Ui.T("Не удалось подтвердить подлинность ответа Keenetic. Вход остановлен.", "Could not verify the Keenetic server signature. Sign-in stopped."),
        _ => Ui.T("Вход принят, но не удалось получить данные Keenetic. Проверьте доступ к политикам и сессию.", "Sign-in accepted, but Keenetic data could not be loaded. Check policy access and the session.")
    };
}

internal sealed partial class RouterApi
{
    // Use the raw header. Keenetic can separate parameters by spaces instead of commas.
    private static string? Header(HttpResponseMessage response, string name)
    {
        if (!response.Headers.NonValidated.TryGetValues(name, out var values)) return null;
        if (values.Count != 1) throw new LoginException(LoginError.Unsupported);
        return values.First().Trim();
    }

    private static string? Scheme(HttpResponseMessage response, string name)
    {
        if (!response.Headers.NonValidated.TryGetValues("WWW-Authenticate", out var headers)) return null;
        foreach (var header in headers)
        {
            var match = Regex.Match(header, @"(?:^|,)\s*" + name + @"(?=\s|,|$)([^,]*)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (match.Success) return match.Groups[1].Value;
        }
        return null;
    }

    private static string? Parameter(string? scheme, string name)
    {
        if (scheme == null) return null;
        var match = Regex.Match(scheme, @"(?:^|\s)" + name + @"\s*=\s*(?:""([^""]*)""|(\S+))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return !match.Success ? null : match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
    }

    private static (string Realm, string Challenge)? LegacyOffer(HttpResponseMessage response)
    {
        var scheme = Scheme(response,"x-ndw2-interactive");
        if (scheme == null && response.Headers.Contains("WWW-Authenticate")) return null;
        var realm = Header(response,"X-NDM-Realm") ?? Parameter(scheme,"realm");
        var challenge = Header(response,"X-NDM-Challenge") ?? Parameter(scheme,"challenge");
        return string.IsNullOrWhiteSpace(realm) || string.IsNullOrWhiteSpace(challenge) ? null : (realm, challenge);
    }

    // Keep an explicit content length even for embedded HTTP servers without chunked request support.
    private async Task<HttpResponseMessage> PostLogin(string endpoint, object payload)
    {
        using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(payload));
        content.Headers.ContentType = new("application/json");
        return await http.PostAsync(endpoint, content);
    }

    private static void CheckLoginStatus(HttpResponseMessage response, bool intermediate = false)
    {
        if (response.IsSuccessStatusCode || intermediate && response.StatusCode == HttpStatusCode.Unauthorized) return;
        throw new LoginException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => LoginError.Rejected,
            HttpStatusCode.Forbidden => LoginError.Denied,
            HttpStatusCode.TooManyRequests or HttpStatusCode.Locked => LoginError.Limited,
            >= HttpStatusCode.InternalServerError => LoginError.Offline,
            _ => LoginError.Address
        }, response.StatusCode);
    }

    public async Task SignIn(string login, string password)
    {
        try
        {
            await LoginExchange(login, password);
        }
        catch (LoginException) { throw; }
        catch (OperationCanceledException) { throw new LoginException(LoginError.Timeout); }
        catch (HttpRequestException ex)
        {
            throw new LoginException(ex.HttpRequestError == HttpRequestError.SecureConnectionError
                ? LoginError.Certificate : LoginError.Offline);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException or InvalidOperationException)
        {
            throw new LoginException(LoginError.Unsupported);
        }

        // A 2xx login alone does not confirm that the session can read RCI data.
        try { await Policies(); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
        { throw new LoginException(LoginError.Denied, ex.StatusCode); }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException)
        { throw new LoginException(LoginError.Data, (ex as HttpRequestException)?.StatusCode); }
    }

    private async Task LoginExchange(string login, string password)
    {
        using var start = await http.GetAsync("/auth");
        CheckLoginStatus(start, intermediate:true);
        if (start.IsSuccessStatusCode) return;

        var modern = Scheme(start, "x-ndw4-interactive");
        if (modern != null)
        {
            var endpoint = Parameter(modern, "endpoint") ?? "/auth";
            // Never forward credentials to another origin or to router command endpoints.
            if (!Regex.IsMatch(endpoint, @"\A/auth(?:/[A-Za-z0-9_-]+)*/?\z"))
                throw new LoginException(LoginError.Unsupported);
            if (await InteractiveLogin(endpoint, login, password)) return;

            // Only a missing initial challenge permits one legacy exchange in a fresh session.
            if (LegacyOffer(start) == null) throw new LoginException(LoginError.Unsupported);
            foreach (Cookie cookie in session.GetAllCookies()) cookie.Expired = true;
            using var fresh = await http.GetAsync("/auth");
            CheckLoginStatus(fresh, intermediate:true);
            if (fresh.IsSuccessStatusCode) return;
            await LegacyLogin(fresh, login, password);
            return;
        }
        await LegacyLogin(start, login, password);
    }

    private async Task LegacyLogin(HttpResponseMessage start, string login, string password)
    {
        var (realm, challenge) = LegacyOffer(start) ?? throw new LoginException(LoginError.Unsupported);
        static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
        var secret = Encoding.UTF8.GetBytes($"{login}:{realm}:{password}");
        string digest;
        try { digest = Hex(MD5.HashData(secret)); }
        finally { CryptographicOperations.ZeroMemory(secret); }
        var proof = Hex(SHA256.HashData(Encoding.UTF8.GetBytes(challenge + digest)));
        using var result = await PostLogin("/auth", new { login, password = proof });
        CheckLoginStatus(result);
    }

    private static JsonElement ReadStep(string encoded)
    {
        if (encoded.Length is 0 or > 8192) throw new LoginException(LoginError.Unsupported);
        var fields = JsonSerializer.Deserialize<JsonElement>(Decode(encoded));
        if (fields.ValueKind != JsonValueKind.Object) throw new LoginException(LoginError.Unsupported);
        foreach (var name in new[] { "error", "e" })
            if (fields.TryGetProperty(name, out var error) && (error.ValueKind != JsonValueKind.String || error.GetString() != ""))
                throw new LoginException(LoginError.Rejected, HttpStatusCode.Unauthorized);
        return fields;
    }

    private static byte[] Decode(string text) => Convert.FromBase64String(text.PadRight((text.Length+3)/4*4, '='));

    private static string FieldText(JsonElement fields, string name)
    {
        if (!fields.TryGetProperty(name, out var field) || field.ValueKind != JsonValueKind.String ||
            field.GetString() is not { Length: >0 } value) throw new LoginException(LoginError.Unsupported);
        return value;
    }

    private static int Cost(JsonElement fields, string name, int min, int max, out string raw)
    {
        if (!fields.TryGetProperty(name, out var value)) throw new LoginException(LoginError.Unsupported);
        raw = value.ToString();
        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int cost) || cost < min || cost > max)
            throw new LoginException(LoginError.Unsupported);
        return cost;
    }

    private async Task<bool> InteractiveLogin(string endpoint, string login, string password)
    {
        var clientNonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        using var first = await PostLogin(endpoint, new { login, nonce = clientNonce });
        CheckLoginStatus(first, intermediate:true);
        if (Header(first, "X-NDM-Data") is not { } encoded)
        {
            if (first.StatusCode == HttpStatusCode.Unauthorized) return false;
            throw new LoginException(LoginError.Unsupported);
        }
        var fields = ReadStep(encoded);
        var nonce = FieldText(fields, "nonce");
        var saltText = FieldText(fields, "salt");
        var salt = Decode(saltText);
        var iterations = Cost(fields, "iter", 1, 64, out var iter);
        var memory = Cost(fields, "memcost", 8, 262144, out var memcost);
        if (!nonce.StartsWith(clientNonce, StringComparison.Ordinal) || nonce.Length <= clientNonce.Length || salt.Length != 16)
            throw new LoginException(LoginError.Unsupported);

        var message = $"login1={login},nonce1={clientNonce};iter2={iter},memcost2={memcost},nonce2={nonce},salt2={saltText};login3={login},nonce3={nonce}";
        using var keys = await Task.Run(() => new Ndw4Keys(password, salt, iterations, memory));
        using var second = await PostLogin(endpoint, new { login, nonce, proof = keys.Proof(message) });
        CheckLoginStatus(second, intermediate:true);
        var data = Header(second, "X-NDM-Data");
        if (data == null) throw new LoginException(LoginError.Rejected, HttpStatusCode.Unauthorized);
        var signature = FieldText(ReadStep(data), "signature");
        if (!keys.Verify(message, Decode(signature))) throw new LoginException(LoginError.Signature);

        using var last = await PostLogin(endpoint, new Dictionary<string,string>
        {
            ["login"] = login, ["nonce"] = nonce, ["signature-proof"] = keys.Proof(message + ";signature4=" + signature)
        });
        CheckLoginStatus(last);
        if (Header(last, "X-NDM-Data") is { } final) ReadStep(final);
        return true;
    }
}
