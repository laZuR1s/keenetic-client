using System.IO;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KeeneticClients;

internal sealed record Readiness(List<string> Results, Change? Plan);

internal sealed partial class RouterApi
{
    static string Field(JsonNode? item, string name) => (item as JsonObject)?[name]?.ToString() ?? "";
    static bool Online(JsonNode? item) => Field(item,"connected").Equals("true",StringComparison.OrdinalIgnoreCase)
        && Field(item,"link") == "up";
    static bool Identifier(string value) => Regex.IsMatch(value, @"\A[A-Za-z][a-zA-Z0-9./_-]{0,62}\z");
    static bool ContainsValue(JsonNode? node,string expected) => node switch
    {
        JsonObject obj => obj.Any(p => p.Key == expected || ContainsValue(p.Value,expected)),
        JsonArray list => list.Any(n => ContainsValue(n,expected)),
        JsonValue scalar => scalar.ToString() == expected,
        _ => false
    };

    // Этап чтения. Если хотя бы одно обязательное условие не подтверждено, Plan остаётся пустым.
    internal async Task<Readiness> InspectTunnel(TunnelFile? file, Routes routes,
        TunnelProfile? previous, string name)
    {
        BeginAction();
        var notes = new List<string>();
        bool ready = true;
        void Check(bool ok,string text)
        {
            notes.Add((ok ? "✓  " : "×  ") + text);
            ready &= ok;
        }
        async Task<JsonObject?> Read(string path)
        {
            try { return await AuthorizedRead(() => Request("/rci/"+path)) as JsonObject; }
            catch { return null; }
        }
        var info = await Read("show/version");
        if (info == null) return new([Ui.T("Нет ответа на запрос версии. Проверьте сеть и вход в Keenetic.", "No version response. Check your network and Keenetic sign-in.")],null);
        string os = Field(info,"release"), model = Field(info,"model");
        Check(model.Length > 0, model.Length > 0 ? model : Ui.T("Не удалось определить модель", "Could not identify router model"));
        var match = Regex.Match(os,@"^(\d+\.\d+)(?:\.|\s|$)");
        bool identified = Version.TryParse(match.Groups[1].Value,out var version) &&
            !Regex.IsMatch(os,"alpha|beta|draft|preview",RegexOptions.IgnoreCase);
        var min = new Version(5,0);
        Check(identified && version >= min,(Ui.English ? $"KeeneticOS {os} · requires stable version {min} or later" : $"KeeneticOS {os} · мастер поддерживает стабильные версии от {min}"));
        Check(Regex.IsMatch(Field(info,"components"),@"\bwireguard\b",RegexOptions.IgnoreCase),
            Ui.T("Компонент WireGuard · при отсутствии проверьте состав системы", "WireGuard component · check installed components if missing"));
        var users = await Read("user");
        var login = SavedLogin()?.Login;
        string tags = login == null ? "" : Field(users?[login],"tag");
        Check(Regex.IsMatch(tags,@"\bcli\b") && Regex.IsMatch(tags,@"\bhttp\b"),Ui.T("Права текущего пользователя · CLI и HTTP", "Current account permissions · CLI and HTTP"));
        var interfaces = await Read("show/interface");
        var policy = await Read("show/ip/policy");
        var config = await Read("interface");
        Check(interfaces != null && config != null,Ui.T("Состояние и настройки интерфейсов", "Interface status and settings"));
        Check(policy != null,Ui.T("Список политик для проверки наследования", "Policy list for checking inheritance"));
        if (routes.Domains)
        {
            var groups = await Read("object-group/fqdn");
            Check(groups != null && !groups.ContainsKey(name),Ui.T("Доступность новой группы доменов", "New domain group availability"));
            Check(await Read("show/dns-proxy") != null,Ui.T("DNS-прокси роутера", "Router DNS proxy"));
        }
        if (interfaces == null || config == null || policy == null) return new(notes,null);
        string iface = previous?.Interface ?? "";
        if (file != null)
        {
            iface = Enumerable.Range(0,256).Select(n => "Wireguard"+n)
                .FirstOrDefault(id => !interfaces.ContainsKey(id) && !config.ContainsKey(id)) ?? "";
            Check(iface != "", Ui.T("Свободный интерфейс WireGuard", "Free WireGuard interface"));
            Check(!interfaces.Any(x => Field(x.Value,"address") == file.Address) &&
                  !ContainsValue(config,file.Address),Ui.T("Нет совпадающего адреса", "No duplicate address"));
            bool distinct = true;
            foreach (var id in interfaces.Select(p => p.Key).Concat(config.Select(p => p.Key)).Distinct()
                         .Where(k => k.StartsWith("Wireguard",StringComparison.OrdinalIgnoreCase)))
            {
                var wg = (config[id] as JsonObject)?["wireguard"] as JsonObject;
                var key = Field(wg,"private-key");
                if (!Regex.IsMatch(key,@"\A[A-Za-z0-9+/]{43}=\z") || key == file.Private ||
                    wg?["peer"] == null || ContainsValue(wg["peer"],file.Peer))
                    distinct = false;
            }
            Check(distinct,Ui.T("Ключи отличаются от существующих · при скрытых ключах замена заблокирована", "Keys differ from existing ones · hidden keys block replacement"));
        }
        else Check(previous != null && Online(interfaces[iface]) && Field(interfaces[iface],"address") == previous.Address,
            Ui.T("Подключение из сохранённого профиля активно", "Saved connection is active"));
        if (!ready) return new(notes,null);
        var next = new TunnelProfile(iface,"",file?.Address ?? previous!.Address,file?.Endpoint ?? previous!.Endpoint,
            file?.Allowed ?? previous!.Allowed,routes,[],"") { Group = name };
        var plan = new Change(DateTimeOffset.Now,previous,next,new(),TunnelHistory.Pending,true);
        try { await CheckDefault(plan); }
        catch (InvalidDataException ex) { return new([..notes,ex.Message],null); }
        catch { return new([..notes,Ui.T("Не удалось прочитать действующие правила. Проверьте доступ к конфигурации.", "Unable to read active rules. Check configuration access.")],null); }
        return new(notes,plan);
    }

    private Task<JsonNode> Command(string line) => Request("/rci/",new { parse = line });
    // Создание подключения отделено от маршрутов. При обновлении списка сюда не заходим.
    private async Task CreateTunnel(TunnelProfile plan,TunnelFile file)
    {
            string id = plan.Interface;
            string iface = "interface "+id;
            string peer = $"{iface} wireguard peer {file.Peer}";
            await Command($"{iface} security-level public");
            await Command($"{iface} ip address {file.Address} 255.255.255.255");
            if (file.Mtu > 0) await Command($"{iface} ip mtu {file.Mtu}");
            await Command($"{iface} wireguard private-key {file.Private}");
            await Command($"{peer} endpoint {file.Endpoint}");
            if (file.Shared != null) await Command($"{peer} preshared-key {file.Shared}");
            foreach (string network in file.Allowed) await Command($"{peer} allow-ips {network}");
            if (file.KeepAlive > 0) await Command($"{peer} keepalive-interval {file.KeepAlive}");
            await Command($"{iface} up");
    }

    // Только для возврата старых записей, созданных с индивидуальными назначениями.
    // Сверяем таблицу маршрутов и настройки DNS по ответам RCI. Реальный трафик клиента здесь не проверяется.
    private async Task<bool> ConfirmRoute(TunnelProfile plan)
    {
        var connections = await Request("/rci/show/interface");
        if (!Online(connections[plan.Interface]) || Field(connections[plan.Interface],"address") != plan.Address) return false;
        var policy = (await Request("/rci/show/ip/policy"))[plan.Policy] as JsonObject;
        var table = policy?["route4"] as JsonArray ?? (policy?["route4"] as JsonObject)?["route"] as JsonArray;
        if (table==null) return false;
        bool Has(string net,string iface) => table.Any(r => Field(r,"interface") == iface &&
            (Field(r,"destination") == net || Field(r,"network") == net || (net == "0.0.0.0/0" && Field(r,"destination") == "default")));
        if (plan.Provider != "" && !Has("0.0.0.0/0",plan.Provider)) return false;
        if (plan.List.Rules.Where(r => r.Contains('/')).Any(net => !Has(net,plan.Interface))) return false;
        if (plan.List.Domains)
        {
            var configured = (await Request("/rci/ip/policy"))[plan.Policy]?["dns-proxy"]?["route"];
            var group = (await Request("/rci/object-group/fqdn"))[plan.Policy];
            if (!ContainsValue(configured,plan.Interface) || !ContainsValue(configured,plan.Policy) ||
                plan.List.Rules.Where(r => !r.Contains('/')).Any(r=>!ContainsValue(group,r))) return false;
        }
        return true;
    }

    private async Task RestoreLegacy(Change change)
    {
        foreach (var (mac,original) in change.Before)
        {
            var state = await ReadState();
            var device = state.Devices.Single(x=>x.Mac == mac && x.Registered);
            string target = original;
            if (device.PolicyId == target) continue;
            if (device.PolicyId != change.Next.Policy || !state.Policies.Any(x => x.Id == target))
                throw new InvalidOperationException();
            if (target == "") await Request("/rci/ip/hotspot/host/policy", new { mac,no=true });
            else await Request("/rci/ip/hotspot/host",new {mac,policy=target});
        }
        var after = await ReadState();
        if (!change.Before.All(p=>after.Devices.Any(x=>x.Mac == p.Key && x.PolicyId == p.Value)))
            throw new InvalidOperationException();

        await Request("/rci/system/configuration/save",new {});
    }

    // Откат возвращает прежние политики по MAC. Интерфейсы и группы правил остаются на роутере.
    internal async Task RestoreBindings(TunnelHistory history,Change change)
    {
        BeginAction();
        if (change.DefaultScope)
        {
            await RestoreDefault(history,change);
            return;
        }
        if (change.Previous != null && !await ConfirmRoute(change.Previous)) throw new InvalidOperationException();
        history.Store(change with { Result = TunnelHistory.Pending });
        await RestoreLegacy(change);
        history.Store(change with { Result = TunnelHistory.Restored });
    }


}
