using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KeeneticClients;

internal static class SessionCache
{
    private sealed record Entry(string Name, string Value, string Path, bool Secure, bool HttpOnly, DateTime Expires);

    private static byte[] Origin(Uri router) => SHA256.HashData(Encoding.UTF8.GetBytes(router.GetLeftPart(UriPartial.Authority)));

    private static string FileName(byte[] origin) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KeeneticClients", "Sessions", Convert.ToHexString(origin) + ".bin");

    public static void Restore(Uri router, CookieContainer cookies)
    {
        var origin = Origin(router);
        var path = FileName(origin);
        try
        {
            if (!File.Exists(path)) return;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), origin, DataProtectionScope.CurrentUser);
            try
            {
                foreach (var entry in JsonSerializer.Deserialize<Entry[]>(bytes) ?? [])
                {
                    if (entry.Expires != DateTime.MinValue && entry.Expires <= DateTime.UtcNow) continue;
                    cookies.Add(router, new Cookie(entry.Name, entry.Value, entry.Path)
                        { Secure = entry.Secure, HttpOnly = entry.HttpOnly, Expires = entry.Expires });
                }
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException or CookieException)
        {
            // A missing or unusable session is recovered through the normal login flow.
        }
    }

    public static bool Save(Uri router, CookieContainer cookies)
    {
        var origin = Origin(router);
        var path = FileName(origin);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            var entries = cookies.GetCookies(new Uri(router, "/rci/show/ip/hotspot")).Cast<Cookie>()
                .Select(c => new Entry(c.Name, c.Value, c.Path, c.Secure, c.HttpOnly, c.Expires)).ToArray();
            if (entries.Length == 0) return false;
            var bytes = JsonSerializer.SerializeToUtf8Bytes(entries);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(temp, ProtectedData.Protect(bytes, origin, DataProtectionScope.CurrentUser));
                File.Move(temp, path, true);
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return false;
        }
    }
}