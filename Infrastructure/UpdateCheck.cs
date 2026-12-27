using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace KeeneticClients;

internal sealed record Release(Version Version, Uri? Asset, long Size, string? Digest);

internal static class UpdateCheck
{
    private const string Repository = "laZuR1s/keenetic-client";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(15) };
    internal static Version Current => typeof(UpdateCheck).Assembly.GetName().Version!;
    internal static string Format(Version version) => version.Revision > 0 ? version.ToString() : version.ToString(3);

    internal static string AssetName => Deployment.Installed ? Deployment.Setup : Deployment.Client;
    private static Task<Release>? checking;
    internal static Task<Release> Check()
        => checking is { IsCompleted: false } ? checking : checking = Latest();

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
            throw new JsonException(Ui.T("Неизвестный формат версии.", "Unknown version format."));
        var version = new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        var expected = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{AssetName}");
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName ||
                asset.GetProperty("browser_download_url").GetString() != expected.AbsoluteUri ||
                asset.GetProperty("size").GetInt64() is not (> 0 and <= 524288000)) continue;
            return new(version, expected, asset.GetProperty("size").GetInt64(),
                asset.TryGetProperty("digest", out var hash) ? hash.GetString() : null);
        }
        return new(version, null, 0, null);
    }

    internal static async Task<string> Download(Release release, IProgress<int> progress, CancellationToken token)
    {
        string folder = Path.Combine(Deployment.TempRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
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
                    if (total > release.Size) throw new InvalidDataException(Ui.T("Размер файла превышает указанный в релизе.", "The file is larger than the release asset."));
                    sha.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                    int percent = (int)(100 * total / release.Size);
                    if (percent != last) progress.Report(last = percent);
                }
                if (total != release.Size) throw new InvalidDataException(Ui.T("Загрузка прервалась.", "Download interrupted."));
            }
            var digest = "sha256:" + Convert.ToHexString(sha.GetHashAndReset());
            if (!digest.Equals(release.Digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Ui.T("Не удалось подтвердить SHA-256 файла.", "SHA-256 verification failed."));
            token.ThrowIfCancellationRequested();
            for (int n = 0; ; n++)
            {
                var suffix = n == 0 ? "" : $" ({n})";
                var file = Path.Combine(folder, Path.GetFileNameWithoutExtension(AssetName) + suffix + ".exe");
                try { File.Move(temp, file); return file; }
                catch (IOException) when (File.Exists(file)) { }
            }
        }
        finally { File.Delete(temp); }
    }
}
