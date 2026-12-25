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
    internal async Task<Readiness> InspectTunnel(TunnelFile? file, Routes routes, Device[] targets,
        TunnelProfile? previous, string name, bool routerDns)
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
        if (info == null) return new(["Нет ответа на запрос версии. Проверьте сеть и вход в Keenetic."],null);
        string os = Field(info,"release"), model = Field(info,"model");
        Check(model.Length > 0, model.Length > 0 ? model : "Не удалось определить модель");
        var match = Regex.Match(os,@"^(\d+\.\d+)(?:\.|\s|$)");
        bool identified = Version.TryParse(match.Groups[1].Value,out var version) &&
            !Regex.IsMatch(os,"alpha|beta|draft|preview",RegexOptions.IgnoreCase);
        var min = routes.Domains ? new Version(5,2) : new Version(5,0);
        Check(identified && version >= min,$"KeeneticOS {os} · мастер поддерживает стабильные версии от {min}");
        Check(Regex.IsMatch(Field(info,"components"),@"\bwireguard\b",RegexOptions.IgnoreCase),
            "Компонент WireGuard · при отсутствии проверьте состав системы");
        var users = await Read("user");
        var login = SavedLogin()?.Login;
        string tags = login == null ? "" : Field(users?[login],"tag");
        Check(Regex.IsMatch(tags,@"\bcli\b") && Regex.IsMatch(tags,@"\bhttp\b"),"Права текущего пользователя · CLI и HTTP");
        var interfaces = await Read("show/interface");
        var policy = await Read("show/ip/policy");
        var config = await Read("interface");
        var configuredPolicies = await Read("ip/policy");
        Check(interfaces != null && config != null,"Состояние и настройки интерфейсов");
        Check(policy != null && configuredPolicies != null && !policy.ContainsKey(name) && !configuredPolicies.ContainsKey(name),
            $"Доступ к отдельной политике {name}");
        if (routes.Domains)
        {
            var groups = await Read("object-group/fqdn");
            Check(groups != null && !groups.ContainsKey(name),"Группы доменов");
            Check(await Read("show/dns-proxy") != null && routerDns,"DNS через роутер · подтвердите настройки клиентов");
            Check(configuredPolicies != null && configuredPolicies.Any(x =>
                (x.Value as JsonObject)?["dns-proxy"] is JsonObject proxy && proxy["route"] != null),
                "Доменные маршруты в пользовательской политике · требуется подтверждение поддержки через RCI");
        }
        if (interfaces == null || config == null || policy == null) return new(notes,null);
        string iface = previous?.Interface ?? "";
        if (file != null)
        {
            iface = Enumerable.Range(0,256).Select(n => "Wireguard"+n)
                .FirstOrDefault(id => !interfaces.ContainsKey(id) && !config.ContainsKey(id)) ?? "";
            Check(iface != "", "Свободный интерфейс WireGuard");
            Check(!interfaces.Any(x => Field(x.Value,"address") == file.Address) &&
                  !ContainsValue(config,file.Address),"Нет совпадающего адреса");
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
            Check(distinct,"Ключи отличаются от существующих · при скрытых ключах замена заблокирована");
        }
        else Check(previous != null && Online(interfaces[iface]) && Field(interfaces[iface],"address") == previous.Address,
            "Подключение из сохранённого профиля активно");
        string provider = "";
        if (!routes.Rules.Contains("0.0.0.0/0"))
        {
            var choices = interfaces.Where(i => Identifier(i.Key) && Online(i.Value) &&
                Field(i.Value,"defaultgw").Equals("true",StringComparison.OrdinalIgnoreCase) &&
                Field(i.Value,"type") is "GigabitEthernet" or "Ethernet" or "PPPoE" or "Vlan" or "FastEthernet").ToList();
            if (choices.Count == 1) provider = choices[0].Key;
            Check(provider != "", $"Единственный прямой выход провайдера · {provider}");
        }
        try
        {
            var state = await ReadState();
            Check(targets.Length > 0 && targets.All(d => state.Devices.Any(x => x.Mac == d.Mac && x.Registered &&
                x.PolicyId == d.PolicyId) && state.Policies.Any(p => p.Id == d.PolicyId)), "Привязки устройств доступны для возврата");
            if (previous != null)
                Check(previous.Clients.Order().SequenceEqual(targets.Select(t=>t.Mac).Order()) &&
                    targets.All(t => t.PolicyId == previous.Policy) && Online(interfaces[previous.Interface]) &&
                    policy.ContainsKey(previous.Policy),"Прежний профиль активен, состав устройств и назначения сохранены");
        }
        catch { Check(false,"Не удалось перечитать устройства и политики"); }
        if (!ready) return new(notes,null);
        var next = new TunnelProfile(iface,name,file?.Address ?? previous!.Address,file?.Endpoint ?? previous!.Endpoint,
            file?.Allowed ?? previous!.Allowed,routes,targets.Select(x=>x.Mac).ToArray(),provider);
        return new(notes,new(DateTimeOffset.Now, previous,next,targets.ToDictionary(x=>x.Mac,x=>x.PolicyId),TunnelHistory.Pending));
    }

    private Task<JsonNode> Command(string line) => Request("/rci/",new { parse = line });
    // Здесь начинаются команды записи. При обновлении только маршрутов file == null,
    // поэтому сохраняем интерфейс и ключи, а правила собираем в отдельной политике.
    private async Task Prepare(TunnelProfile plan,TunnelFile? file)
    {
        string id = plan.Interface, group = plan.Policy;
        if (!Regex.IsMatch(id,@"\AWireguard[0-9]{1,3}\z") || !Regex.IsMatch(group,@"\AKC[0-9A-F]{10}\z"))
            throw new InvalidDataException();
        if (file != null)
        {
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
        string scope = "ip policy "+group;
        await Command(scope+" standalone");
        if (plan.Provider != "") await Command(scope+" permit global "+plan.Provider);
        foreach (string rule in plan.List.Rules)
        {
            if (!rule.Contains('/'))
            {
                if (!Routes.Host(rule)) throw new InvalidDataException();
                await Command($"object-group fqdn {group} include {rule}");
                continue;
            }
            var net = IPNetwork.Parse(rule);
            uint bits = net.PrefixLength == 0 ? 0 : uint.MaxValue << (32-net.PrefixLength);
            var mask = new IPAddress((long)System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(bits));
            await Command($"{scope} route {net.BaseAddress} {mask} {id} auto reject");
        }
        if (plan.List.Domains) await Command($"{scope} dns-proxy route object-group {group} {id} auto reject");
    }

    // Сверяем таблицу маршрутов и настройки DNS по ответам RCI. Реальный трафик клиента здесь не проверяется.
    private async Task<bool> ConfirmRoute(TunnelProfile plan)
    {
        var connections = await Request("/rci/show/interface");
        if (!Online(connections[plan.Interface]) || Field(connections[plan.Interface],"address") != plan.Address) return false;
        var policy = (await Request("/rci/show/ip/policy"))[plan.Policy] as JsonObject;
        if (policy?["route4"] is not JsonArray table) return false;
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

    private async Task Assign(Change change, bool undo)
    {
        foreach (var (mac,original) in change.Before)
        {
            var state = await ReadState();
            var device = state.Devices.Single(x=>x.Mac == mac && x.Registered);
            string target = undo ? original : change.Next.Policy;
            if (device.PolicyId == target) continue;
            if (device.PolicyId != (undo ? change.Next.Policy : original) || !state.Policies.Any(x => x.Id == target))
                throw new InvalidOperationException();
            if (target == "") await Request("/rci/ip/hotspot/host/policy", new { mac,no=true });
            else await Request("/rci/ip/hotspot/host",new {mac,policy=target});
        }
        var after = await ReadState();
        if (!change.Before.All(p=>after.Devices.Any(x=>x.Mac == p.Key && x.PolicyId == (undo ? p.Value : change.Next.Policy))))
            throw new InvalidOperationException();
        if (!undo && !await ConfirmRoute(change.Next)) throw new InvalidOperationException();
        await Request("/rci/system/configuration/save",new {});
    }

    // Откат возвращает прежние политики по MAC. Интерфейсы и группы правил остаются на роутере.
    internal async Task RestoreBindings(TunnelHistory history,Change change)
    {
        BeginAction();
        if (change.Previous != null && !await ConfirmRoute(change.Previous)) throw new InvalidOperationException();
        history.Store(change with { Result = TunnelHistory.Pending });
        await Assign(change,true);
        history.Store(change with { Result = TunnelHistory.Restored });
    }

    internal async Task<string> ApplyTunnel(TunnelHistory history, Change change,TunnelFile? file)
    {
        // Сначала сохраняем прежние привязки со статусом Pending на случай обрыва связи.
        // Затем Prepare → ConfirmRoute → Assign → сохранение результата в истории.
        history.Store(change,true);
        bool switching = false;
        try
        {
            await Prepare(change.Next,file);
            for (int n=0; !await ConfirmRoute(change.Next); n++)
            {
                if (n >= 6) throw new InvalidOperationException();
                await Task.Delay(2000);
            }
            // С первой попытки назначения часть клиентов уже могла переключиться. При сбое понадобится откат.
            switching = true;
            await Assign(change,false);
            history.Store(change with { Result = TunnelHistory.Applied });
            return "Политика сохранена. Прежние объекты оставлены для возврата.";
        }
        catch
        {
            try
            {
                if (!switching)
                {
                    var state = await ReadState();
                    if (!change.Before.All(p => state.Devices.Any(d=>d.Mac==p.Key && d.PolicyId==p.Value)))
                        throw new InvalidOperationException();
                    history.Store(change with { Result = "Подготовка прервана" });
                    return $"Подключение или маршрут не подтверждены. Клиенты не переключались. Проверьте {change.Next.Interface} и {change.Next.Policy} в панели Keenetic.";
                }
                await RestoreBindings(history,change);
                return "Сбой переключения. Привязки восстановлены. Проверьте новые объекты в панели Keenetic.";
            }
            catch { return "Результат не подтверждён. В истории доступна повторная сверка и возврат привязок."; }
        }
    }
}
