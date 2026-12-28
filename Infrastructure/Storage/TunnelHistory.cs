using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace KeeneticClients;

internal sealed record TunnelProfile(string Interface, string Policy, string Address, string Endpoint,
    string[] Allowed, Routes List, string[] Clients, string Provider, string Group = "");
internal sealed record Change(DateTimeOffset When, TunnelProfile? Previous, TunnelProfile Next,
    Dictionary<string,string> Before, string Result, bool DefaultScope = false);

// История разделена по адресу роутера и защищена для текущего пользователя Windows.
// В ней хранятся параметры маршрутизации и привязки по MAC. Ключи остаются вне истории.
internal sealed class TunnelHistory(Uri router)
{
    readonly byte[] origin = Encoding.UTF8.GetBytes(router.GetLeftPart(UriPartial.Authority));
    string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KeeneticClients","Tunnels",Convert.ToHexString(SHA256.HashData(origin))+".dat");
    internal List<Change> Entries { get; private set; } = [];
    internal TunnelProfile? Current => Entries.LastOrDefault(c => c.DefaultScope && c.Result == Applied)?.Next;
    internal const string Pending = "Результат не подтверждён", Applied = "Применено", Restored = "Привязки восстановлены";
    internal void Read()
    {
        if (File.Exists(FileName))
            Entries = JsonSerializer.Deserialize<List<Change>>(ProtectedData.Unprotect(File.ReadAllBytes(FileName),origin,DataProtectionScope.CurrentUser))
                ?? throw new InvalidDataException();
    }
    internal void UpdateTunnel(string id,TunnelFile file)
    {
        var current=Current;
        if (current?.Interface!=id) return;
        var copy = Entries.Select(entry=>ReferenceEquals(entry.Next,current)
            ? entry with { Next=current with { Address=file.Address,Endpoint=file.Endpoint,Allowed=file.Allowed } }
            : entry).ToList();
        Write(copy);
    }
    internal void Store(Change entry, bool append = false)
    {
        List<Change> copy = [..Entries];
        if (append) copy.Add(entry);
        else copy[^1] = entry;
        Write(copy);
    }
    private void Write(List<Change> copy)
    {
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(copy),origin,DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        string temp = FileName + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temp,bytes);
            File.Move(temp,FileName,true);
            Entries = copy;
        }
        finally { Deployment.TryDelete(temp); }
    }
}
