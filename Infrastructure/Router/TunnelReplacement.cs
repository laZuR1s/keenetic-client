using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Org.BouncyCastle.Math.EC.Rfc7748;

namespace KeeneticClients;

internal sealed class RollbackKeyRequiredException : Exception;

// Только в памяти мастера. Старый профиль нужен для возврата при сбое.
internal sealed class Replacement(string id, string label, TunnelFile? before, HashSet<string> routes, bool disabled, string revision)
{
    internal string Id => id;
    internal string Label => label;
    internal TunnelFile? Before => before;
    internal bool CanRollback => Before!=null;
    internal string Revision => revision;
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

    // Сверяем ключ исходного файла с публичным ключом самого интерфейса, а не сервера.
    internal static string PublicKeyOf(string privateKey)
    {
        var secret=Convert.FromBase64String(privateKey);
        try
        {
            if (secret.Length!=32) throw new InvalidDataException();
            var result=new byte[32];
            X25519.GeneratePublicKey(secret,0,result,0);
            return Convert.ToBase64String(result);
        }
        finally { CryptographicOperations.ZeroMemory(secret); }
    }

    internal static string[] ReadAllowed(JsonNode? peer)
    {
        if (peer?["allow-ips"] is not JsonArray {Count:>0} networks) throw new InvalidDataException();
        return networks.Select(n=>TunnelFile.RouterNetwork(Field(n,"address"),Field(n,"mask")))
            .Distinct().Order(StringComparer.Ordinal).ToArray();
    }

    private static TunnelFile ReadProfile(JsonObject config, JsonObject state, string fallbackKey)
    {
        if (config["wireguard"] is not JsonObject wg || wg["peer"] is not JsonArray {Count:1} peers ||
            peers[0] is not JsonObject peer || Field(state,"mask") is not ("" or "255.255.255.255" or "32"))
            throw new InvalidDataException();
        var networks=ReadAllowed(peer);
        var publicKey=Field(state["wireguard"],"public-key");
        if (publicKey.Length!=44) throw new InvalidDataException();
        string secret=Field(wg,"private-key");
        if (!Regex.IsMatch(secret,@"\A[A-Za-z0-9+/]{43}=\z")) secret=fallbackKey;
        if (PublicKeyOf(secret)!=publicKey) throw new RollbackKeyRequiredException();
        var address = Field(state,"address");
        var text = new StringBuilder("[Interface]\n");
        void Add(string key,string value)
        {
            if (value.Length==0) return;
            if (value.Any(char.IsControl)) throw new InvalidDataException();
            text.Append(key).Append(" = ").Append(value).Append('\n');
        }
        Add("Address",address+"/32");
        Add("PrivateKey",secret);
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
        Add("AllowedIPs",string.Join(", ",networks));
        var interval = peer["keepalive-interval"];
        var start = Field(interval,"interval");
        var end = Field(interval,"end-interval");
        Add("PersistentKeepalive",end is "" or "0" || start==end ? start : $"{start}-{end}");
        var before = TunnelFile.Parse(text.ToString());
        if (!before.MatchesAsc(wg["asc"] as JsonObject)) throw new InvalidDataException();
        return before;
    }

    // Для проверки маршрутов и повторной сверки интерфейса приватный ключ не требуется.
    internal static (string[] Allowed,string Endpoint,string Revision) InspectTarget(JsonObject config, JsonObject state, TunnelFile next)
    {
        if (config["wireguard"] is not JsonObject wg || wg["peer"] is not JsonArray {Count:1} peers ||
            peers[0] is not JsonObject peer || Field(state,"mask") is not ("" or "255.255.255.255" or "32"))
            throw new InvalidDataException(Ui.T("Нужен один узел WireGuard и адрес /32.", "One WireGuard peer and a /32 address are required."));
        var endpoint=Field(peer["endpoint"],"address");
        var publicKey=Field(state["wireguard"],"public-key");
        Require(endpoint.Length>0 && publicKey.Length==44 && Field(peer,"key").Length==44,
            Ui.T("Не удалось подтвердить текущее подключение.", "Cannot verify current connection."));
        var awg=wg["asc"] is JsonObject asc && TunnelFile.DecodeAsc(asc).Values.Any(v=>v is not ("0" or "0-0"));
        Require(awg==next.Amnezia,Ui.T("Смена типа WireGuard ↔ AmneziaWG не поддерживается.",
            "Switching between WireGuard and AmneziaWG is unsupported."));
        var revision=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
            publicKey,Field(state,"address"),Field(state,"mtu"),wg.ToJsonString()))));
        return (ReadAllowed(peer),endpoint,revision);
    }

    internal async Task<Replacement> InspectReplacement(string id, TunnelFile next, string? rollbackKey=null, bool withoutRollback=false)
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
        var target=InspectTarget(config[id]!.AsObject(),state[id]!.AsObject(),next);
        TunnelFile? old=null;
        try
        {
            if (!withoutRollback)
                old = ReadProfile(config[id]!.AsObject(),state[id]!.AsObject(),rollbackKey ?? next.Private);
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
        {
            throw new InvalidDataException(Ui.T("Не удалось подготовить откат. Проверьте параметры AmneziaWG, ключи, один узел и маски AllowedIPs.",
                "Cannot prepare rollback. Check AmneziaWG settings, keys, single peer and AllowedIPs masks."));
        }
        var ipv6=next.Allowed.Where(n=>n.Contains(':')).Select(System.Net.IPNetwork.Parse).ToArray();
        Require(target.Allowed.Where(n=>n.Contains(':')).Select(System.Net.IPNetwork.Parse).All(n=>
            ipv6.Any(v=>v.PrefixLength<=n.PrefixLength && v.Contains(n.BaseAddress))),
            Ui.T("Новый профиль не покрывает прежние IPv6-сети. Замена остановлена.",
                "The new profile does not cover existing IPv6 networks. Replacement stopped."));
        var lines = await Snapshot();
        var server = next.Endpoint.Split(':')[0];
        if (server!=target.Endpoint.Split(':')[0])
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
        return new(id,Field(state[id],"description"),old,lines,Field(state[id],"state")=="down",target.Revision);
    }

    // Пустое filename сохраняет текущее имя интерфейса при штатном импорте.
    private async Task ImportNative(string id,TunnelFile file)
    {
        var data = Convert.ToBase64String(Encoding.UTF8.GetBytes(file.NativeConfig()));
        var command = new { wireguard = new { import = new { import = data, filename = "" } } };
        var result = await Request("/rci/",new { @interface = new Dictionary<string,object>{{id,command}} });
        Require(result["interface"]?[id]?["wireguard"]?["import"]?["status"] is JsonArray {Count:>0},
            Ui.T("Keenetic не подтвердил импорт.", "Import not acknowledged."));
        var wg = (await Request("/rci/interface"))[id]?["wireguard"];
        Require(wg?["peer"] is JsonArray {Count:1} peers && Field(peers[0],"key")==file.Peer &&
            Field(peers[0]?["endpoint"],"address")==file.Endpoint && ReadAllowed(peers[0]).SequenceEqual(file.Allowed) &&
            Field(peers[0],"preshared-key")== (file.Shared ?? "") && MatchesInterval(peers[0]?["keepalive-interval"],file) &&
            file.MatchesAsc(wg["asc"] as JsonObject),
            Ui.T("Параметры подключения не подтверждены.", "Connection settings not confirmed."));
        var state=(await Request("/rci/show/interface"))[id];
        Require(Field(state?["wireguard"],"public-key")==PublicKeyOf(file.Private),
            Ui.T("Публичный ключ интерфейса не совпал.", "Interface public key mismatch."));
    }

    private static bool MatchesInterval(JsonNode? node,TunnelFile file)
    {
        string start = Field(node,"interval"), end = Field(node,"end-interval");
        if (start=="") start="0";
        if (end is "" or "0") end=start;
        return start==file.KeepAlive.ToString() && end==file.KeepAliveEnd.ToString();
    }

    internal static bool FreshHandshake(JsonNode? state,string peerKey,TimeSpan elapsed)
    {
        if (state?["wireguard"]?["peer"] is not JsonArray {Count:1} peers) return false;
        var peer=peers[0];
        return Field(peer,"public-key")==peerKey && Field(peer,"online")=="true" &&
            int.TryParse(Field(peer,"last-handshake"),out var age) && age>=0 && age<=elapsed.TotalSeconds+1;
    }

    private async Task ActivateProfile(Replacement plan,TunnelFile profile)
    {
        TunnelDiagnostics.Log("profile.import");
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        await ImportNative(plan.Id,profile);
        TunnelDiagnostics.Log("profile.import-verified");
        if (plan.Disabled && ReferenceEquals(profile,plan.Before))
        {
            await Command($"interface {plan.Id} down");
            Require(Field((await Request("/rci/show/interface"))[plan.Id],"state")=="down" &&
                plan.Routes.SetEquals(await Snapshot()),Ui.T("Возврат не подтверждён.", "Restore unconfirmed."));
            await Request("/rci/system/configuration/save",new {});
            return;
        }
        await Command($"interface {plan.Id} up");
        TunnelDiagnostics.Log("profile.wait-handshake");
        for (int i=0;i<25;i++)
        {
            await Task.Delay(2000);
            var state = (await Request("/rci/show/interface"))[plan.Id];
            if (!Online(state) || Field(state,"address")!=profile.Address || !FreshHandshake(state,profile.Peer,elapsed.Elapsed)) continue;
            var config = (await Request("/rci/interface"))[plan.Id]!.AsObject();
            TunnelDiagnostics.Log("profile.handshake-verified");
            var actual = ReadProfile(config,state!.AsObject(),profile.Private);
            Require(Field(state,"description")==plan.Label && actual.Peer==profile.Peer &&
                actual.Allowed.SequenceEqual(profile.Allowed) &&
                (profile.Mtu==0 || profile.Mtu==actual.Mtu),Ui.T("Профиль изменился.", "Profile changed."));
            Require(plan.Routes.SetEquals(await Snapshot()),Ui.T("Маршруты изменились.", "Routes changed."));
            TunnelDiagnostics.Log("profile.routes-verified");
            await Request("/rci/system/configuration/save",new {});
            TunnelDiagnostics.Log("profile.saved");
            return;
        }
        throw new TimeoutException();
    }

    internal async Task<string> ReplaceTunnel(Replacement plan,TunnelFile next,TunnelHistory history,bool confirmedWithoutRollback=false)
    {
        Require(plan.CanRollback || confirmedWithoutRollback,Ui.T("Подтвердите замену без отката.","Confirm replacement without rollback."));
        var current = await InspectReplacement(plan.Id,next,plan.Before?.Private,withoutRollback:!plan.CanRollback);
        Require(current.Revision==plan.Revision && current.Before?.NativeConfig()==plan.Before?.NativeConfig() &&
            current.Label==plan.Label && current.Disabled==plan.Disabled &&
            current.Routes.SetEquals(plan.Routes),Ui.T("Настройки изменились. Откройте мастер заново.", "Configuration changed. Reopen the wizard."));
        try
        {
            await ActivateProfile(plan,next);
        }
        catch (Exception ex)
        {
            TunnelDiagnostics.Log("profile.failed",ex);
            if (plan.Before==null)
            {
                TunnelDiagnostics.Log("rollback.disabled");
                var reason=ex is TimeoutException
                    ? Ui.T("Нет подтверждения от сервера.", "Handshake not confirmed.")
                    : Ui.T("Не удалось подтвердить замену конфигурации.", "Configuration replacement unconfirmed.");
                return reason+Ui.T(" Автоматического отката не было. Настройки могли измениться. Проверьте подключение в Keenetic и при необходимости восстановите его вручную.",
                    " No rollback was attempted. Settings may have changed. Check Keenetic and restore manually if needed.");
            }
            try
            {
                // Если интерфейс исчез или его занял третий профиль, не перезаписываем его.
                var state=(await Request("/rci/show/interface"))[plan.Id];
                var key=Field(state?["wireguard"],"public-key");
                if (key!=PublicKeyOf(plan.Before.Private) && key!=PublicKeyOf(next.Private)) throw new InvalidDataException();
                TunnelDiagnostics.Log("rollback.start");
                await ActivateProfile(plan,plan.Before);
                TunnelDiagnostics.Log("rollback.complete");
                if (plan.Disabled) return Ui.T("Прежний профиль восстановлен и выключен, как до замены.", "Previous profile restored and disabled as before.");
                return Ui.T("Замену подтвердить не удалось. Прежний профиль восстановлен, интерфейс активен.",
                    "Replacement not confirmed. Previous profile restored and online.");
            }
            catch (Exception rollbackError)
            {
                TunnelDiagnostics.Log("rollback.failed",rollbackError);
                return Ui.T("Откат не подтверждён. Проверьте подключение в Keenetic и восстановите резервную копию при необходимости.",
                    "Rollback unconfirmed. Check Keenetic and restore your backup if necessary.");
            }
        }
        try { history.UpdateTunnel(plan.Id,next); }
        catch (Exception ex)
        {
            TunnelDiagnostics.Log("history.failed",ex);
            return Ui.T("Конфигурация заменена и сохранена. Обновить локальную историю не удалось.",
                "Configuration replaced and saved. Local history update failed.");
        }
        return Ui.T("Конфигурация заменена. Интерфейс активен, маршруты сохранены. Проверьте доступ к сайтам.",
            "Configuration replaced. Interface online, routes preserved. Check site access.");
    }
}
