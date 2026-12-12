using System.Net.Http;
using System.Text.Json;

namespace KeeneticClients;

internal static class UpdateCheck
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(12) };
    internal static Version Current => typeof(UpdateCheck).Assembly.GetName().Version!;

    internal static async Task<Version> Latest()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            "https://api.github.com/repos/laZuR1s/keenetic-client/releases/latest");
        request.Headers.UserAgent.ParseAdd($"keenetic-client/{Current.ToString(3)}");
        using var response = await Client.SendAsync(request);
        response.EnsureSuccessStatusCode();
        using var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var tag = data.RootElement.GetProperty("tag_name").GetString();
        if (!Version.TryParse(tag?.TrimStart('v', 'V'), out var version))
            throw new JsonException("Неизвестный формат версии.");
        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
    }
}
