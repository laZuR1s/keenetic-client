using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace KeeneticClients;

// Never persist this object or the source file. Only the public routing profile is serializable.
internal sealed partial class TunnelFile
{
    internal required string Address, Endpoint, Private, Peer;
    internal string? Shared;
    internal int KeepAlive, KeepAliveEnd, Mtu;
    internal required string[] Allowed, Dns;

    internal static string ReadText(string path)
    {
        if (new FileInfo(path).Length is 0 or > 1048576) throw new InvalidDataException(Ui.T("Пустой файл или размер более 1 МБ.", "File is empty or larger than 1 MB."));
        return File.ReadAllText(path,new UTF8Encoding(false,true));
    }

    internal static TunnelFile Load(string path)
    {
        if (!Path.GetExtension(path).Equals(".conf",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(Ui.T("Выберите .conf WireGuard.", "Select a WireGuard .conf file."));
        return Parse(ReadText(path));
    }

    // От исходного .conf нужен только ключ. Адрес, peer и сети берём с роутера.
    internal static string ReadRollbackKey(string path)
    {
        var matches=Regex.Matches(ReadText(path),@"(?im)^[ \t]*PrivateKey[ \t]*=[ \t]*([a-z0-9+/]{43}=)[ \t]*(?:#.*)?\r?$");
        Span<byte> bytes=stackalloc byte[32];
        try
        {
            if (matches.Count==1 && Convert.TryFromBase64String(matches[0].Groups[1].Value,bytes,out int length) &&
                length==32 && bytes.IndexOfAnyExcept((byte)0)>=0) return matches[0].Groups[1].Value;
            throw new InvalidDataException(Ui.T("В исходном .conf нужен один PrivateKey.", "The original .conf must contain one PrivateKey."));
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    internal static TunnelFile Parse(string text)
    {
        var values = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        int section = 0;
        foreach (string raw in text.Split('\n'))
        {
            var line = raw.Split('#',2)[0].Trim();
            if (line.Length == 0 || line.StartsWith(';')) continue;
            if (line == "[Interface]" && section == 0) { section++; continue; }
            if (line == "[Peer]" && section == 1) { section++; continue; }
            var pair = line.Split('=',2,StringSplitOptions.TrimEntries);
            string[] valid = section == 1 ? ["Address","PrivateKey","MTU","DNS"] :
                ["PublicKey","PresharedKey","AllowedIPs","Endpoint","PersistentKeepalive"];
            if (section == 0 || pair.Length != 2 ||
                !(valid.Contains(pair[0],StringComparer.OrdinalIgnoreCase) || section == 1 && AscFields.ContainsKey(pair[0])) ||
                pair[1].Length == 0 || pair[1].Any(char.IsControl) || !values.TryAdd(pair[0],pair[1]))
                throw new InvalidDataException(Ui.T("Поддерживается один узел WireGuard. Есть неизвестное поле, повтор или неверная секция.", "Only one WireGuard peer is supported. Check for unknown fields, duplicates or invalid sections."));
        }
        string Required(string name) => values.GetValueOrDefault(name) ?? throw new InvalidDataException((Ui.English ? $"Missing field: {name}." : $"Не заполнено поле {name}."));
        string Key(string name)
        {
            var key = Required(name);
            Span<byte> bytes = stackalloc byte[32];
            if (!Regex.IsMatch(key,@"^[A-Za-z0-9+/]{43}=$") || !Convert.TryFromBase64String(key,bytes,out var n) ||
                n != 32 || bytes.IndexOfAnyExcept((byte)0) < 0) throw new InvalidDataException((Ui.English ? $"Invalid {name} key." : $"Некорректный ключ {name}."));
            CryptographicOperations.ZeroMemory(bytes);
            return key;
        }
        int Number(string name, int min, int max)
        {
            if (!values.ContainsKey(name)) return 0;
            return int.TryParse(Required(name),out var value) && value >= min && value <= max ? value :
                throw new InvalidDataException((Ui.English ? $"Check {name}." : $"Проверьте {name}."));
        }
        var endpoint = Required("Endpoint").Split(':');
        if (endpoint.Length != 2 || !Routes.Host(endpoint[0]) || !ushort.TryParse(endpoint[1],NumberStyles.None,CultureInfo.InvariantCulture,out var port) || port == 0)
            throw new InvalidDataException(Ui.T("Ожидается адрес сервера и порт. В этой сборке доступны только IPv4 и доменные имена.", "Enter a server and port. This build supports IPv4 and domain names only."));
        string[] List(string field) => Required(field).Split(',',StringSplitOptions.TrimEntries);
        var addresses = List("Address");
        if (addresses.Length != 1 || !Routes.V4(addresses[0].Split('/')[0]) || !IPNetwork.TryParse(addresses[0],out var address)
            || address.PrefixLength != 32 || IPAddress.IsLoopback(address.BaseAddress) || address.BaseAddress.Equals(IPAddress.Any))
            throw new InvalidDataException(Ui.T("Для безопасной замены нужен один IPv4-адрес интерфейса с маской /32.", "Safe replacement requires one IPv4 interface address with a /32 prefix."));
        string[] dns = values.ContainsKey("DNS") ? List("DNS") : [];
        if (dns.Any(ip => !Routes.V4(ip))) throw new InvalidDataException(Ui.T("Для DNS нужны IPv4-адреса.", "Use IPv4 addresses for DNS."));
        var allowed = List("AllowedIPs").Select(AllowedNetwork).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (!allowed.Any(n=>!n.Contains(':'))) throw new InvalidDataException(Ui.T("Для маршрутизации нужен IPv4.", "IPv4 routes are required."));
        if (values.ContainsKey("HeaderProtectionKey")) Key("HeaderProtectionKey");
        var asc = ReadAsc(values);
        var interval=values.GetValueOrDefault("PersistentKeepalive","0").Split('-');
        if (interval.Length>2 || interval.Any(s=>!ushort.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out _))
            || int.Parse(interval[0])>int.Parse(interval[^1]) || interval.Length==2 && (int.Parse(interval[0])==0 || asc.Count==0))
            throw new InvalidDataException(Ui.T("Проверьте диапазон PersistentKeepalive.","Check the PersistentKeepalive range."));
        return new TunnelFile { Address = address.BaseAddress.ToString(), Allowed = allowed, Dns = dns,
            Asc = asc,
            Private = Key("PrivateKey"), Peer = Key("PublicKey"), Endpoint = Required("Endpoint"),
            Shared = values.ContainsKey("PresharedKey") ? Key("PresharedKey") : null,
            KeepAlive = int.Parse(interval[0]), KeepAliveEnd=int.Parse(interval[^1]), Mtu = Number("MTU",576,1500) };
    }

    // AllowedIPs задаёт сети peer. Пользовательский список маршрутов остаётся IPv4 + домены.
    internal bool HasIpv6 => Allowed.Any(n=>n.Contains(':'));
    internal static string AllowedNetwork(string input)
    {
        if (!input.Contains(':')) return Routes.Network(input);
        if (input.Contains('%') || !IPNetwork.TryParse(input,out var net) ||
            net.BaseAddress.AddressFamily!=AddressFamily.InterNetworkV6 || net.BaseAddress.IsIPv4MappedToIPv6)
            throw new InvalidDataException(Ui.T("Проверьте IPv6 в AllowedIPs.", "Check IPv6 in AllowedIPs."));
        return net.ToString();
    }

    internal static string RouterNetwork(string address,string mask)
    {
        if (Routes.V4(address) && Routes.V4(mask))
        {
            uint bits=System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(IPAddress.Parse(mask).GetAddressBytes());
            int prefix=System.Numerics.BitOperations.LeadingZeroCount(~bits);
            if (bits!=(prefix==0 ? 0u : uint.MaxValue<<(32-prefix))) throw new InvalidDataException();
            mask=prefix.ToString(CultureInfo.InvariantCulture);
        }
        if (!byte.TryParse(mask,NumberStyles.None,CultureInfo.InvariantCulture,out _) || address.Contains('/'))
            throw new InvalidDataException();
        return AllowedNetwork($"{address}/{mask}");
    }
}

// Локальные правила до обращения к роутеру. IP приводим к CIDR, домены оставляем именами.
// Версия своего списка вычисляется по нормализованным правилам и не зависит от порядка строк.
internal sealed record Routes(string Name, string Version, string[] Rules)
{
    internal static bool V4(string ip) => IPAddress.TryParse(ip,out var addr) && addr.AddressFamily == AddressFamily.InterNetwork &&
        addr.ToString() == ip;
    internal static bool Host(string name) => V4(name) || (name.Length <= 253 && name.Contains('.') &&
        Regex.IsMatch(name,@"^(?:[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?\.)+[a-zA-Z]{2,63}$"));
    internal static string Network(string ip)
    {
        if (V4(ip)) ip += "/32";
        if (!V4(ip.Split('/')[0]) || !IPNetwork.TryParse(ip,out var net))
            throw new InvalidDataException(Ui.T("Проверьте IPv4-адреса, маски подсетей и AllowedIPs. IPv6 не поддерживается.", "Check IPv4 addresses, subnet masks and AllowedIPs. IPv6 is unsupported."));
        return net.ToString();
    }
    internal static Routes All => new("Весь трафик IPv4","1",["0.0.0.0/0"]);
    internal static Routes BuiltIn => new("keenetic-client · основные сервисы","2026.12",
        ["chatgpt.com","openai.com","oaistatic.com","oaiusercontent.com","tiktok.com","tiktokcdn.com","tiktokv.com","instagram.com","cdninstagram.com"]);
    internal bool Domains => Rules.Any(r => !r.Contains('/'));
    internal static Routes Load(string path)
    {
        var rules = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var raw in TunnelFile.ReadText(path).Split('\n'))
        {
            string line = raw.Split('#',2)[0].Trim().ToLowerInvariant();
            if (line.Length == 0) continue;
            string normalized = !V4(line) && Host(line) ? line : Network(line);
            if (normalized == "0.0.0.0/0") throw new InvalidDataException(Ui.T("Для маршрута по умолчанию выберите весь трафик.", "Select all traffic for the default route."));
            rules.Add(normalized);
        }
        if (rules.Count is 0 or > 2000) throw new InvalidDataException(Ui.T("Нужно от 1 до 2000 правил, по одному на строку.", "Enter 1 to 2,000 rules, one per line."));
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',rules))))[..10];
        return new(Path.GetFileNameWithoutExtension(path),id,rules.ToArray());
    }
    internal void Validate(string[] allowed)
    {
        var nets = allowed.Where(s=>!s.Contains(':')).Select(s => IPNetwork.Parse(s)).ToArray();
        if (Domains && !allowed.Contains("0.0.0.0/0")) throw new InvalidDataException(Ui.T("Для доменов нужен AllowedIPs 0.0.0.0/0.", "Domains require AllowedIPs 0.0.0.0/0."));
        foreach (var range in Rules.Where(r => r.Contains('/')).Select(s => IPNetwork.Parse(s)))
            if (!nets.Any(n => n.PrefixLength <= range.PrefixLength && n.Contains(range.BaseAddress)))
                throw new InvalidDataException((Ui.English ? $"AllowedIPs does not cover {range}." : $"AllowedIPs не покрывает сеть {range}."));
    }
}
