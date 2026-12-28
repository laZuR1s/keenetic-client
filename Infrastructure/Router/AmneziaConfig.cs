using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KeeneticClients;

internal sealed partial class TunnelFile
{
    internal bool SkipsIpv6;
    internal Dictionary<string,string> Asc = new();
    internal bool Amnezia => Asc.Count != 0;
    internal Version MinimumOs => KeepAliveEnd>KeepAlive || Asc.Keys.Any(IsV3) ? new(5,2) :
        Asc.Keys.Any(k=>k is "S3" or "S4" || k.StartsWith('I')) ? new(5,1) : new(5,0);
    private static bool IsV3(string key) => AscFields[key].Contains('-');

    // Имена слева используются в .conf, справа — в ответах RCI.
    private static readonly Dictionary<string,string> AscFields = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Jc"]="jc", ["Jmin"]="jmin", ["Jmax"]="jmax",
        ["S1"]="s1", ["S2"]="s2", ["S3"]="s3", ["S4"]="s4",
        ["H1"]="h1", ["H2"]="h2", ["H3"]="h3", ["H4"]="h4",
        ["I1"]="i1", ["I2"]="i2", ["I3"]="i3", ["I4"]="i4", ["I5"]="i5",
        ["HeaderProtectionKey"]="header-protection-key",
        ["ContentPaddingAddition"]="content-padding-addition",
        ["RekeyAfterTime"]="rekey-after-time", ["RekeyTimeout"]="rekey-timeout",
        ["RejectAfterTime"]="reject-after-time", ["KeepaliveTimeout"]="keepalive-timeout",
        ["MaxHandshakeAttempts"]="max-handshake-attempts"
    };

    private static Dictionary<string,string> ReadAsc(Dictionary<string,string> fields)
    {
        var asc = new Dictionary<string,string>();
        foreach (var key in AscFields.Keys)
        {
            if (!fields.TryGetValue(key,out var value)) continue;
            bool ok;
            if (key.StartsWith('I'))
                ok = value.Length<=8192 && Regex.IsMatch(value,@"\A(?:<[A-Za-z][A-Za-z0-9 .,:_+-]*>)+\z",RegexOptions.NonBacktracking);
            else if (key=="HeaderProtectionKey") ok=true; // Проверен как Base64-ключ в Parse.
            else
            {
                var range = value.Split('-');
                ok = range.Length<=2 && range.All(n=>Regex.IsMatch(n,@"\A[0-9]{1,10}\z") && uint.TryParse(n,out _))
                     && uint.Parse(range[0])<=uint.Parse(range[^1]);
            }
            if (!ok) throw new InvalidDataException(Ui.T($"Проверьте параметр {key}.",$"Check {key}."));
            asc.Add(key,value);
        }
        return asc;
    }

    // Собираем только проверенные поля. DNS и маршруты IPv6 не меняем.
    internal string NativeConfig()
    {
        var text = new StringBuilder("[Interface]\n");
        void Add(string name,object value) => text.Append(name).Append(" = ").Append(value).Append('\n');
        Add("Address",Address+"/32");
        Add("PrivateKey",Private);
        if (Mtu>0) Add("MTU",Mtu);
        foreach (var (key,value) in Asc) Add(key,value);
        text.Append("[Peer]\n");
        Add("PublicKey",Peer);
        if (Shared!=null) Add("PresharedKey",Shared);
        Add("Endpoint",Endpoint);
        Add("AllowedIPs",string.Join(", ",Allowed));
        if (KeepAlive>0) Add("PersistentKeepalive",KeepAliveEnd>KeepAlive ? $"{KeepAlive}-{KeepAliveEnd}" : KeepAlive.ToString());
        return text.ToString();
    }

    internal bool MatchesAsc(JsonObject? actual)
    {
        if (actual==null) return !Amnezia;
        var fields = DecodeAsc(actual);
        return Asc.All(p=>fields.GetValueOrDefault(p.Key)==p.Value)
            && fields.All(p=>Asc.ContainsKey(p.Key) || p.Value is "0" or "0-0");
    }

    internal static Dictionary<string,string> DecodeAsc(JsonObject actual)
    {
        var result = new Dictionary<string,string>();
        foreach(var (key,field) in AscFields)
        {
            var value = actual[field]?.ToString();
            if (actual[field+"-start"] is { } start && actual[field+"-end"] is { } end)
                value = start.ToString()==end.ToString() ? start.ToString() : $"{start}-{end}";
            if (!string.IsNullOrEmpty(value)) result[key]=value;
        }
        return result;
    }

    internal static bool CanRestore(string name,string? value) =>
        string.IsNullOrEmpty(value) || value is "0" or "false" ||
        AscFields.Values.Any(field=>name==field || name==field+"-start" || name==field+"-end");
}
