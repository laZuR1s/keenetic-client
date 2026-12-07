using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace KeeneticClients;

internal sealed record LoginProfile(Uri Router, string Login, string Password)
{
    private static string FilePath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "KeeneticClients", "login.bin");

    public static LoginProfile? Load()
    {
        try
        {
            var data = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<LoginProfile>(data); }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            return null;
        }
    }

    public static void Forget()
    {
        var root = Path.GetDirectoryName(FilePath)!;
        if (!Directory.Exists(root)) return;
        File.Delete(FilePath);
        foreach (var temp in Directory.EnumerateFiles(root, "login.bin.*"))
            File.Delete(temp);
        // Older releases also kept cookies and saved form passwords in a dedicated WebView2 profile.
        foreach (var folder in new[] { "Sessions", "WebView2" })
        {
            var path = Path.Combine(root, folder);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    public void Save()
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(this);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(temp, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
            File.Move(temp, FilePath, true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
            File.Delete(temp);
        }
    }
}
