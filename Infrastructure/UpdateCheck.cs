using Microsoft.Win32;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace KeeneticClients;

internal sealed record Release(Version Version, Uri? Asset, long Size, string? Digest);

internal static class UpdateCheck
{
    private const string Repository = "laZuR1s/keenetic-client";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };
    internal static Version Current => typeof(UpdateCheck).Assembly.GetName().Version!;
    internal static string Format(Version version) => version.Revision > 0 ? version.ToString() : version.ToString(3);

    // TOKEN_STATISTICS starts with TokenId and AuthenticationId (two 64-bit LUIDs).
    // AuthenticationId is shared by processes in the same Windows logon session.
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token,
        int informationClass, byte[] buffer, int length, out int returned);

    internal static bool FirstLaunch()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            const int tokenStatistics = 10;
            var buffer = new byte[128];
            if (!GetTokenInformation(identity.AccessToken, tokenStatistics, buffer, buffer.Length, out var length) || length < 16)
                return true;
            var logon = Convert.ToHexString(buffer.AsSpan(8, 8));
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\keenetic-client\Checks", true, RegistryOptions.Volatile);
            if (key.GetValue(logon) != null) return false;
            key.SetValue(logon, 1);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return true; }
    }

    internal static async Task<Release> Latest()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd($"keenetic-client/{Format(Current)}");
        using var response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync());
    }

    internal static Release Parse(string json)
    {
        using var data = JsonDocument.Parse(json);
        var root = data.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean() ||
            !Version.TryParse(tag?.TrimStart('v', 'V'), out var v))
            throw new JsonException("Неизвестный формат версии.");
        var version = new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        var expected = new Uri($"https://github.com/{Repository}/releases/download/{tag}/keenetic-client.exe");
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != "keenetic-client.exe" ||
                asset.GetProperty("browser_download_url").GetString() != expected.AbsoluteUri ||
                asset.GetProperty("size").GetInt64() is not (> 0 and <= 524288000)) continue;
            return new(version, expected, asset.GetProperty("size").GetInt64(),
                asset.TryGetProperty("digest", out var hash) ? hash.GetString() : null);
        }
        return new(version, null, 0, null);
    }

    [DllImport("shell32.dll", PreserveSig = false)]
    private static extern void SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token,
        [MarshalAs(UnmanagedType.LPWStr)] out string path);

    internal static async Task<string> Download(Release release, IProgress<int> progress, CancellationToken token)
    {
        SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out var folder);
        using var request = new HttpRequestMessage(HttpMethod.Get, release.Asset);
        request.Headers.UserAgent.ParseAdd("keenetic-client");
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        using var input = await response.Content.ReadAsStreamAsync(token);
        return await Store(input, folder, release, progress, token).ConfigureAwait(false);
    }

    internal static async Task<string> Store(Stream input, string folder, Release release, IProgress<int> progress, CancellationToken token)
    {
        var temp = Path.Combine(folder, $".keenetic-{Guid.NewGuid():N}.part");
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                var buffer = new byte[65536];
                long total = 0;
                int last = -1;
                while (true)
                {
                    var count = await input.ReadAsync(buffer, token).ConfigureAwait(false);
                    if (count == 0) break;
                    total += count;
                    if (total > release.Size) throw new InvalidDataException("Размер файла превышает указанный в релизе.");
                    sha.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    int percent = (int)(100 * total / release.Size);
                    if (percent != last) progress.Report(last = percent);
                }
                if (total != release.Size) throw new InvalidDataException("Загрузка прервалась.");
            }
            var digest = "sha256:" + Convert.ToHexString(sha.GetHashAndReset());
            if (!digest.Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Не удалось подтвердить SHA-256 файла.");
            token.ThrowIfCancellationRequested();
            for (int n = 0; ; n++)
            {
                var suffix = n == 0 ? "" : $" ({n})";
                var file = Path.Combine(folder, $"keenetic-client-{Format(release.Version)}{suffix}.exe");
                try { File.Move(temp, file); return file; }
                catch (IOException) when (File.Exists(file)) { }
            }
        }
        finally { File.Delete(temp); }
    }
}
