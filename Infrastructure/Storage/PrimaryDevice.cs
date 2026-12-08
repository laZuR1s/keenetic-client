using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KeeneticClients;

internal static class PrimaryDevice
{
    private static string PathFor(Uri router)
    {
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(router.GetLeftPart(UriPartial.Authority)));
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KeeneticClients", "Devices", Convert.ToHexString(key) + ".txt");
    }

    internal static string? Read(Uri router)
    {
        var path = PathFor(router);
        return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
    }

    internal static void Save(Uri router, string mac)
    {
        var path = PathFor(router);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, mac);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
