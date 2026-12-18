using KeeneticClients;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

static void Check(bool ok, string test)
{
    if (!ok) throw new Exception(test);
    Console.WriteLine("PASS " + test);
}

var uri = new Uri("http://router.invalid/");
foreach (var scenario in new[] { "valid", "idle", "wrong", "missing", "other", "twice", "denied", "offline", "timeout",
    "conflict", "removed", "expired-write", "retry-write", "expired-readback", "expired-save", "lost-write", "lost-save" })
{
    var handler = new Router(scenario);
    using var api = new RouterApi(uri, handler)
    {
        SavedLogin = () => scenario == "missing" ? null : new(scenario == "other" ? new Uri("http://other.invalid/") : uri, "test", "test")
    };
    api.BeginAction();
    Exception? error = null;
    try { await api.Apply(new("A", "device", "", true, true, "", "default"), new("vpn", "vpn"), [new("vpn", "vpn")]); }
    catch (Exception e) { error = e; }
    bool success = scenario is "retry-write" or "valid" or "idle" or "expired-write" or "expired-readback" or "expired-save" or "lost-write";
    int logins = scenario is "retry-write" or "idle" or "wrong" or "twice" or "expired-write" or "expired-readback" or "expired-save" ? 1 : 0;
    Check((error == null) == success && handler.Logins == logins &&
        handler.Writes == (success || scenario == "lost-save" ? 1 : 0) &&
        handler.Saves == (scenario == "expired-save" ? 2 : success || scenario == "lost-save" ? 1 : 0) &&
        (scenario != "lost-save" || error!.Message.Contains("сохранение")), scenario + " " + error?.Message);
}

var sample = new { show = new { ip = new { hotspot = new { rrd = new { data = new[] {
    new { t = "9.0", v = 0 }, new { t = "3.0", v = 300 }, new { t = "-3.0", v = 0 } } } } } } };
var traffic = Traffic.Parse(JsonSerializer.SerializeToNode(Enumerable.Repeat(sample, 4))!, 0);
Check(traffic.Received[^1] == 0 && traffic.Received[^2] == null && traffic.Received.Sum() == 300 &&
    traffic.Received.Count(x => x != null) == 2, "missing intervals and real zeros");

var bytes = "test binary"u8.ToArray();
var digest = "sha256:" + Convert.ToHexString(SHA256.HashData(bytes));
var json = JsonSerializer.Serialize(new { tag_name = "v1.2.3", draft = false, prerelease = false, assets = new[] {
    new { name = "keenetic-client.exe", size = bytes.Length, digest,
        browser_download_url = "https://github.com/laZuR1s/keenetic-client/releases/download/v1.2.3/keenetic-client.exe" } } });
var release = UpdateCheck.Parse(json);
var patch = UpdateCheck.Parse(json.Replace("v1.2.3", "v1.2.3.1"));
Check(patch.Version > release.Version && UpdateCheck.Format(patch.Version) == "1.2.3.1" &&
    UpdateCheck.Format(release.Version) == "1.2.3", "four-part hotfix version and regular release");
Check(release.Asset != null && release.Version > UpdateCheck.Current &&
    UpdateCheck.Parse(json.Replace("github.com", "other.invalid")).Asset == null, "release asset selection");
var dir = Directory.CreateTempSubdirectory("keenetic-check-");
try
{
    Task<string> Save(byte[] data) => UpdateCheck.Store(new MemoryStream(data), dir.FullName, release, new Progress<int>(), default);
    foreach (var bad in new[] { bytes[..3], new byte[bytes.Length], new byte[bytes.Length+1] })
    {
        try { await Save(bad); throw new Exception("invalid file accepted"); }
        catch (InvalidDataException) { Check(!dir.EnumerateFiles().Any(), "failed download cleaned up"); }
    }
    var path = await Save(bytes);
    var second = await Save(bytes);
    Check(path != second && File.ReadAllBytes(path).SequenceEqual(bytes), "verified download and filename collisions");
}
finally { dir.Delete(true); }

sealed class Router(string mode) : HttpMessageHandler
{
    public int Logins, Writes, Saves;
    bool expired = mode is "idle" or "wrong" or "missing" or "other" or "twice";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        Task<HttpResponseMessage> Reply(int code, string json = "{}") =>
            Task.FromResult(new HttpResponseMessage((HttpStatusCode)code) { Content = new StringContent(json) });
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/auth")
        {
            if (request.Method == HttpMethod.Get)
            {
                var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
                challenge.Headers.Add("X-NDM-Realm", "test");
                challenge.Headers.Add("X-NDM-Challenge", "test");
                return Task.FromResult(challenge);
            }
            Logins++;
            expired = mode == "twice";
            return Reply(mode == "wrong" ? 401 : 200);
        }
        if (mode == "offline") throw new HttpRequestException();
        if (mode == "timeout") throw new TaskCanceledException();
        if (mode == "denied") return Reply(403);
        if (expired) return Reply(401);
        if (path.EndsWith("/ip/policy")) return Reply(200, mode == "removed" ? "{}" : """{"vpn":{}}""");
        if (path.EndsWith("/ip/hotspot"))
        {
            var policy = mode == "conflict" ? "other" : Writes == 0 ? "" : "vpn";
            return Reply(200, JsonSerializer.Serialize(new { host = new[] { new { mac = "A", registered = true, policy } } }));
        }
        if (path.EndsWith("/host"))
        {
            if (mode == "retry-write" && Logins == 0) return Reply(401);
            Writes++;
            if (mode == "expired-write") return Reply(401);
            if (mode == "expired-readback") expired = true;
            if (mode == "lost-write") throw new HttpRequestException();
            return Reply(200);
        }
        if (path.EndsWith("/save"))
        {
            Saves++;
            if (mode == "expired-save" && Saves == 1) return Reply(401);
            if (mode == "lost-save") throw new TaskCanceledException();
            return Reply(200);
        }
        throw new Exception(path);
    }
}
