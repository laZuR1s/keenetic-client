using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KeeneticClients;

// Только в памяти мастера. Старый профиль нужен для возврата при сбое.
internal sealed class Replacement(string id, string label, TunnelFile before, HashSet<string> routes, bool disabled)
{
    internal string Id => id;
    internal string Label => label;
    internal TunnelFile Before => before;
    internal HashSet<string> Routes => routes;
    internal bool Disabled => disabled;
}

internal sealed partial class RouterApi
{
    internal static string[] TunnelIds(JsonObject state, JsonObject config)
    {
        var ids = state.Concat(config).Where(p=>p.Key.StartsWith("Wireguard",StringComparison.OrdinalIgnoreCase)
            || Field(p.Value,"type").Equals("Wireguard",StringComparison.OrdinalIgnoreCase)
            || (p.Value as JsonObject)?["wireguard"]!=null).Select(p=>p.Key).Distinct().ToArray();
        Require(ids.All(id=>Regex.IsMatch(id,@"\AWireguard\d{1,3}\z")),
            Ui.T("Неизвестный идентификатор WireGuard.", "Unknown WireGuard identifier."));
        return ids;
    }

    internal async Task<string?> DetectTunnel()
    {
        BeginAction();
        var state = (await AuthorizedRead(()=>Request("/rci/show/interface"))).AsObject();
        var config = (await AuthorizedRead(()=>Request("/rci/interface"))).AsObject();
        Require(state.Count>0 && config.Count>0,Ui.T("Нет данных об интерфейсах.", "Interface data unavailable."));
        var ids = TunnelIds(state,config);
        Require(ids.Length<=1,Ui.T("Найдено несколько туннелей. Автозамена остановлена. ",
            "Multiple tunnels found. Automatic replacement stopped. ")+string.Join(", ",ids));
        return ids.SingleOrDefault();
    }

    // Не восстанавливаем профиль по догадке, если ключи скрыты или конфигурация сложнее одного peer.
    private static TunnelFile ReadProfile(JsonObject config, JsonObject state)
    {
        if (config["wireguard"] is not JsonObject wg || wg["peer"] is not JsonArray {Count:1} peers ||
            peers[0] is not JsonObject peer || peer["allow-ips"] is not JsonArray {Count:1} networks ||
            networks[0] is not JsonObject allowed || Field(state,"mask") is not ("" or "255.255.255.255" or "32"))
            throw new InvalidDataException();
        var mask = Field(allowed,"mask");
        if (Field(allowed,"address")!="0.0.0.0" || mask is not ("0.0.0.0" or "0"))
            throw new InvalidDataException();
        var address = Field(state,"address");
        var text = new StringBuilder("[Interface]\n");
        void Add(string key,string value)
        {
            if (value.Length==0) return;
            if (value.Any(char.IsControl)) throw new InvalidDataException();
            text.Append(key).Append(" = ").Append(value).Append('\n');
        }
        Add("Address",address+"/32");
        Add("PrivateKey",Field(wg,"private-key"));
        Add("MTU",Field(state,"mtu"));
        if (wg["asc"] is JsonObject asc)
        {
            if (asc.Any(p=>!TunnelFile.CanRestore(p.Key,p.Value?.ToString()))) throw new InvalidDataException();
            foreach(var (key,value) in TunnelFile.DecodeAsc(asc)) Add(key,value);
        }
        else if (wg["asc"]!=null) throw new InvalidDataException();
        text.Append("[Peer]\n");
        Add("PublicKey",Field(peer,"key"));
        Add("PresharedKey",Field(peer,"preshared-key"));
        Add("Endpoint",Field(peer["endpoint"],"address"));
        Add("AllowedIPs","0.0.0.0/0");
        var interval = peer["keepalive-interval"];
        var start = Field(interval,"interval");
        var end = Field(interval,"end-interval");
        Add("PersistentKeepalive",end is "" or "0" || start==end ? start : $"{start}-{end}");
        var before = TunnelFile.Parse(text.ToString());
        if (!before.MatchesAsc(wg["asc"] as JsonObject)) throw new InvalidDataException();
        return before;
    }

    internal async Task<Replacement> InspectReplacement(string id, TunnelFile next)
    {
        BeginAction();
        var info = await Request("/rci/show/version");
        var os = Field(info,"release");
        var v = Regex.Match(os,@"^(\d+\.\d+)(?:\.|\s|$)");
        Require(Version.TryParse(v.Groups[1].Value,out var version) && version>=new Version(5,2) &&
            !Regex.IsMatch(os,"alpha|beta|draft|preview",RegexOptions.IgnoreCase),
            Ui.T("Для штатной замены нужна стабильная KeeneticOS 5.2 или новее.", "Native replacement requires stable KeeneticOS 5.2 or later."));
        var users = await Request("/rci/user");
        var tags = Field(users[SavedLogin()?.Login ?? ""],"tag");
        Require(Regex.IsMatch(tags,@"\bcli\b") && Regex.IsMatch(tags,@"\bhttp\b"),
            Ui.T("Нужны права CLI и HTTP.", "CLI and HTTP permissions required."));
        var state = (await Request("/rci/show/interface")).AsObject();
        var config = (await Request("/rci/interface")).AsObject();
        Require(TunnelIds(state,config).SequenceEqual([id]) && state[id] is JsonObject && config[id] is JsonObject,
            Ui.T("Не удалось подтвердить интерфейс.", "Could not confirm the interface."));
        Require(next.Allowed.Contains("0.0.0.0/0") && !state.Any(p=>p.Key!=id && Field(p.Value,"address")==next.Address),
            Ui.T("Для сохранения маршрутов нужен AllowedIPs 0.0.0.0/0 и свободный адрес.", "Use AllowedIPs 0.0.0.0/0 and a non-conflicting address."));
        TunnelFile old;
        try { old = ReadProfile(config[id]!.AsObject(),state[id]!.AsObject()); }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
        {
            throw new InvalidDataException(Ui.T("Не удалось подготовить откат. Проверьте доступность ключей, параметры AmneziaWG, один узел и AllowedIPs 0.0.0.0/0.",
                "Cannot prepare rollback. Readable configuration keys, one peer and AllowedIPs 0.0.0.0/0 are required."));
        }
        Require(old.Amnezia==next.Amnezia,Ui.T("Смена типа WireGuard ↔ AmneziaWG не поддерживается при откате.",
            "Switching between WireGuard and AmneziaWG cannot be safely rolled back."));
        var lines = await Snapshot();
        var server = next.Endpoint.Split(':')[0];
        if (server!=old.Endpoint.Split(':')[0])
        {
            foreach(var line in lines.Where(l=>l.StartsWith("ip route ") && l.Split(' ').Contains(id)))
            {
                var net = line.Split(' ')[2];
                if (net=="default") net="0.0.0.0/0";
                Require(System.Net.IPNetwork.TryParse(net,out var range) && Routes.V4(server) &&
                    (!range.Contains(System.Net.IPAddress.Parse(server)) ||
                    lines.Any(l=>Regex.IsMatch(l,@"^ip route "+Regex.Escape(server)+@"/32 (GigabitEthernet|Ethernet|PPPoE)\d+(/Vlan\d+)?( |$)"))),
                    Ui.T("Проверьте прямой маршрут к новому серверу через провайдера.", "Check the direct ISP route to the new server."));
            }
        }
        return new(id,Field(state[id],"description"),old,lines,Field(state[id],"state")=="down");
    }

    // Штатный импорт .conf, пустое filename сохраняет название NL.
    private async Task ImportNative(string id,TunnelFile file)
    {
        var data = Convert.ToBase64String(Encoding.UTF8.GetBytes(file.NativeConfig()));
        var command = new { wireguard = new { import = new { import = data, filename = "" } } };
        var result = await Request("/rci/",new { @interface = new Dictionary<string,object>{{id,command}} });
        Require(result["interface"]?[id]?["wireguard"]?["import"]?["status"] is JsonArray {Count:>0},
            Ui.T("Keenetic не подтвердил импорт.", "Import not acknowledged."));
        var wg = (await Request("/rci/interface"))[id]?["wireguard"];
        Require(wg?["peer"] is JsonArray {Count:1} peers && Field(peers[0],"key")==file.Peer &&
            Field(peers[0]?["endpoint"],"address")==file.Endpoint && Field(wg,"private-key")==file.Private &&
            Field(peers[0],"preshared-key")== (file.Shared ?? "") && MatchesInterval(peers[0]?["keepalive-interval"],file) &&
            file.MatchesAsc(wg["asc"] as JsonObject),
            Ui.T("Параметры VPN не подтверждены.", "VPN settings not confirmed."));
    }

    private static bool MatchesInterval(JsonNode? node,TunnelFile file)
    {
        string start = Field(node,"interval"), end = Field(node,"end-interval");
        if (start=="") start="0";
        if (end is "" or "0") end=start;
        return start==file.KeepAlive.ToString() && end==file.KeepAliveEnd.ToString();
    }

    private async Task ActivateProfile(Replacement plan,TunnelFile profile)
    {
        await ImportNative(plan.Id,profile);
        if (plan.Disabled && ReferenceEquals(profile,plan.Before))
        {
            await Command($"interface {plan.Id} down");
            Require(Field((await Request("/rci/show/interface"))[plan.Id],"state")=="down" &&
                plan.Routes.SetEquals(await Snapshot()),Ui.T("Возврат не подтверждён.", "Restore unconfirmed."));
            await Request("/rci/system/configuration/save",new {});
            return;
        }
        await Command($"interface {plan.Id} up");
        for (int i=0;i<15;i++)
        {
            await Task.Delay(2000);
            var state = (await Request("/rci/show/interface"))[plan.Id];
            if (!Online(state) || Field(state,"address")!=profile.Address) continue;
            var config = (await Request("/rci/interface"))[plan.Id]!.AsObject();
            var actual = ReadProfile(config,state!.AsObject());
            Require(Field(state,"description")==plan.Label && actual.Peer==profile.Peer &&
                (profile.Mtu==0 || profile.Mtu==actual.Mtu),Ui.T("Профиль изменился.", "Profile changed."));
            Require(plan.Routes.SetEquals(await Snapshot()),Ui.T("Маршруты изменились.", "Routes changed."));
            await Request("/rci/system/configuration/save",new {});
            return;
        }
        throw new TimeoutException();
    }

    internal async Task<string> ReplaceTunnel(Replacement plan,TunnelFile next,TunnelHistory history)
    {
        var current = await InspectReplacement(plan.Id,next);
        Require(current.Before.NativeConfig()==plan.Before.NativeConfig() && current.Label==plan.Label && current.Disabled==plan.Disabled &&
            current.Routes.SetEquals(plan.Routes),Ui.T("Настройки изменились. Откройте мастер заново.", "Configuration changed. Reopen the wizard."));
        try
        {
            await ActivateProfile(plan,next);
            history.UpdateTunnel(plan.Id,next);
            return Ui.T("VPN заменён. Интерфейс активен, маршруты сохранены. Проверьте доступ к сайтам.",
                "VPN replaced. Interface online, routes preserved. Check site access.");
        }
        catch
        {
            try
            {
                // Если интерфейс исчез или его занял третий профиль, не перезаписываем его.
                var wg=(await Request("/rci/interface"))[plan.Id]?["wireguard"];
                var key=Field(wg,"private-key");
                if (key!=plan.Before.Private && key!=next.Private) throw new InvalidDataException();
                await ActivateProfile(plan,plan.Before);
                if (plan.Disabled) return Ui.T("Прежний профиль восстановлен и выключен, как до замены.", "Previous profile restored and disabled as before.");
                return Ui.T("Замену подтвердить не удалось. Прежний профиль восстановлен, интерфейс активен.",
                    "Replacement not confirmed. Previous profile restored and online.");
            }
            catch
            {
                return Ui.T("Откат не подтверждён. Проверьте VPN в Keenetic и восстановите резервную копию при необходимости.",
                    "Rollback unconfirmed. Check Keenetic and restore your backup if necessary.");
            }
        }
    }
}
