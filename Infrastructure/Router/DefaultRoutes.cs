using System.IO;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KeeneticClients;

internal sealed partial class RouterApi
{
    // История хранит параметры собственных правил. Команды из текста конфигурации не выполняем.
    private sealed record Rule(string Destination, string Device, bool Dns)
    {
        internal string Command => Dns ? $"dns-proxy route object-group {Destination} {Device}"
            : $"ip route {Destination} {Device}";
    }

    private static Rule[] RulesFor(TunnelProfile? profile)
    {
        if (profile == null) return [];
        if (!Regex.IsMatch(profile.Interface,@"\AWireguard\d{1,3}\z") ||
            !Regex.IsMatch(profile.Group,@"\AKC[A-F0-9]{10}\z") || profile.Policy.Length != 0)
            throw new InvalidDataException("Не удалось проверить сохранённый профиль.");
        var result = new List<Rule>();
        foreach (var item in profile.List.Rules)
        {
            if (item.Contains('/'))
            {
                var network = IPNetwork.Parse(item);
                // Две половины IPv4 сохраняют существующий маршрут провайдера для возврата.
                if (network.PrefixLength == 0)
                {
                    result.Add(new("0.0.0.0/1",profile.Interface,false));
                    result.Add(new("128.0.0.0/1",profile.Interface,false));
                }
                else result.Add(new(network.ToString(),profile.Interface,false));
            }
            else if (!Routes.Host(item)) throw new InvalidDataException("Ошибка в домене.");
        }
        if (profile.List.Domains) result.Add(new(profile.Group,profile.Interface,true));
        return result.ToArray();
    }

    private static void Require(bool ok,string message)
    {
        if (!ok) throw new InvalidDataException(message);
    }

    // Снимок существует только в памяти. В историю не попадают running-config и ключи.
    private async Task<HashSet<string>> Snapshot()
    {
        string config = await AuthorizedRead(()=>http.GetStringAsync("/ci/running-config.txt"));
        var lines = new HashSet<string>(StringComparer.Ordinal);
        string section = "";
        foreach (var raw in config.Split('\n'))
        {
            string line = raw.Trim();
            // Keenetic может выводить маршрут хоста без /32, а подсеть с отдельной маской.
            if (line.StartsWith("ip route "))
            {
                var parts = line.Split(' ',StringSplitOptions.RemoveEmptyEntries).ToList();
                if (parts.Count>=4 && Routes.V4(parts[2]))
                {
                    int prefix = 32;
                    if (Routes.V4(parts[3]) && (parts[3].StartsWith("255.") || parts[3]=="0.0.0.0"))
                    {
                        var mask = IPAddress.Parse(parts[3]).GetAddressBytes();
                        uint bits = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(mask);
                        prefix=System.Numerics.BitOperations.LeadingZeroCount(~bits);
                        Require(bits==(prefix==0 ? 0u : uint.MaxValue<<(32-prefix)),"Неизвестная маска маршрута.");
                        parts.RemoveAt(3);
                    }
                    parts[2]+="/"+prefix;
                    line=string.Join(" ",parts);
                }
            }
            if (line.Length == 0) continue;
            if (!char.IsWhiteSpace(raw[0])) section = line;
            if (section.StartsWith("ip policy ") || section.StartsWith("object-group fqdn ") ||
                section == "dns-proxy" || section.StartsWith("ip route ") || section.StartsWith("dns-proxy route "))
                lines.Add(section == line ? line : section+" "+line);
        }
        Require(config.Contains("\ninterface ") && !config.Contains("<html",StringComparison.OrdinalIgnoreCase),
            "Не удалось подтвердить формат текущей конфигурации.");
        return lines;
    }

    private static bool Has(HashSet<string> lines, Rule r) => lines.Contains(r.Command+" auto reject");

    private static bool SameGroup(HashSet<string> lines,TunnelProfile p)
    {
        string prefix = $"object-group fqdn {p.Group} include ";
        return lines.Where(s=>s.StartsWith(prefix)).ToHashSet().SetEquals(
            p.List.Rules.Where(s=>!s.Contains('/')).Select(s=>prefix+s));
    }

    private async Task CheckDefault(Change change,bool recovering=false)
    {
        var old = RulesFor(change.Previous);
        var next = RulesFor(change.Next);
        var lines = await Snapshot();
        if (recovering && change.Next.List.Domains && RulesFor(change.Next).Any(r=>r.Dns && Has(lines,r)))
            Require(SameGroup(lines,change.Next),"Группу доменов изменили после импорта. Возврат остановлен.");
        var policies = (await Request("/rci/show/ip/policy")).AsObject();
        var scopes = lines.Where(s=>Regex.IsMatch(s,@"^ip policy \S+$")).Select(s=>s.Split(' ')[2]).ToHashSet();
        Require(scopes.SetEquals(policies.Select(p=>p.Key)) && scopes.All(id=>
            lines.Contains($"ip policy {id} standalone") && !old.Concat(next).Any(r=>
                lines.Any(l=>l.StartsWith($"ip policy {id} permit global {r.Device}") || l==$"ip policy {id} permit global auto"))),
            "Другие политики могут наследовать маршруты. Изолировать изменения только для политики «По умолчанию» не удалось.");
        Require(!lines.Contains($"object-group fqdn {change.Next.Group}") || recovering,
            "Имя группы доменов уже занято.");
        if (change.Previous is { } prior)
        {
            Require(old.All(r=>recovering || Has(lines,r)) && SameGroup(lines,prior),
                "Предыдущие правила изменены вне приложения. Автоматическая замена небезопасна.");
            var interfaces = await Request("/rci/show/interface");
            Require(Online(interfaces[prior.Interface]) && Field(interfaces[prior.Interface],"address")==prior.Address,
                "Прежний туннель недоступен для возврата.");
        }
        var owned = recovering ? old.Union(next).ToArray() : old;
        var networks = old.Concat(next).Where(r=>!r.Dns).Select(r=>IPNetwork.Parse(r.Destination)).ToArray();
        var domains = (change.Previous?.List.Rules ?? []).Concat(change.Next.List.Rules).Where(x=>!x.Contains('/')).ToArray();
        var endpoint = change.Next.Endpoint.Split(':')[0];
        var full = change.Next.List.Rules.Contains("0.0.0.0/0");
        var fullBefore = change.Previous?.List.Rules.Contains("0.0.0.0/0")==true;
        var pins = new HashSet<string>();
        if (networks.Length>0)
        {
            var state = await Request("/rci/show/ip/route");
            var rows = (state as JsonObject)?["route"] as JsonArray ?? state as JsonArray;
            Require(rows!=null && rows.Any(row=>Field(row,"destination")=="0.0.0.0/0" &&
                Field(row,"interface")!="" && Field(row,"rejecting")=="false"),
                "Не удалось подтвердить основной маршрут IPv4. Изменения заблокированы.");
        }
        foreach (string line in lines)
        {
            if (owned.Any(r=>line==r.Command+" auto reject")) continue;
            if (line.StartsWith("ip route "))
            {
                string[] parts = line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                if (parts[2]=="default") continue;
                Require(IPNetwork.TryParse(parts[2],out var net) && parts[2].Contains('/'),
                    "Не удалось разобрать сторонний маршрут безопасно.");
                if (net.PrefixLength==0) continue;
                if (net.PrefixLength==32 && parts.Length>3 && Regex.IsMatch(parts[3],@"^(GigabitEthernet|PPPoE|Ethernet)\d+(/Vlan\d+)?$") &&
                    (net.BaseAddress.ToString()==endpoint || net.BaseAddress.ToString()==change.Previous?.Endpoint.Split(':')[0]))
                { pins.Add(net.BaseAddress.ToString()); continue; }
                Require(!networks.Any(n=>n.Contains(net.BaseAddress) || net.Contains(n.BaseAddress)) &&
                    !(Routes.V4(endpoint) && net.Contains(IPAddress.Parse(endpoint))),
                    $"Сторонний маршрут {net} пересекается с выбранной областью.");
            }
            if (line.StartsWith("dns-proxy route "))
            {
                Require(!full && !fullBefore && line.StartsWith("dns-proxy route object-group "),"Сторонняя DNS-маршрутизация не позволяет подтвердить область изменений.");
                string group = line.Split(' ')[3];
                Require(!owned.Any(r=>r.Dns && r.Destination==group),"Привязка группы уже изменена.");
                var other = lines.Where(l=>l.StartsWith($"object-group fqdn {group} include ")).Select(l=>l.Split(' ')[^1]).ToList();
                Require(other.Count>0 && other.All(host=>Routes.Host(host) && !domains.Any(d=>
                    d==host || d.EndsWith("."+host) || host.EndsWith("."+d))),"Обнаружен конфликт с другой группой доменов.");
            }
        }
        bool pinned = pins.Contains(endpoint);
        if (change.Previous is { } oldProfile && oldProfile.List.Rules.Contains("0.0.0.0/0"))
            Require(pins.Contains(oldProfile.Endpoint.Split(':')[0]),"Не подтверждён маршрут к серверу предыдущего туннеля.");
        Require(!full || pinned,"Для всего IPv4 нужен отдельный маршрут /32 к IP сервера через провайдера, иначе туннель может потерять связь.");
        Require(Routes.V4(endpoint) || !change.Next.List.Rules.Any(r=>r.Contains('/')),
            "Для проверки пересечений с IP-маршрутами укажите IPv4 сервера вместо доменного имени.");
        Require(!Routes.V4(endpoint) || pinned || !networks.Any(n=>n.Contains(IPAddress.Parse(endpoint))),
            "Выбранная сеть включает сервер туннеля. Нужен отдельный маршрут к серверу.");
        Require(!domains.Any(d=>endpoint==d || endpoint.EndsWith("."+d)),"Список включает домен сервера.");
    }

    private async Task SwitchRoutes(TunnelProfile? source,TunnelProfile? target)
    {
        var remove = RulesFor(source).Except(RulesFor(target)).ToArray();
        var add = RulesFor(target).Except(RulesFor(source)).ToArray();
        var lines = await Snapshot();
        Require(target==null || SameGroup(lines,target),"Состав доменов не подтверждён.");
        foreach (var rule in remove.Where(r=>Has(lines,r))) await Command("no "+rule.Command);
        foreach (var rule in add.Where(r=>!Has(lines,r))) await Command(rule.Command+" auto reject");
        var after = await Snapshot();
        Require(remove.All(r=>!Has(after,r)) && RulesFor(target).All(r=>Has(after,r)) &&
            (target==null || SameGroup(after,target)),"Изменение маршрутов не подтверждено.");
        if (target != null)
        {
            var state = await Request("/rci/show/ip/route");
            var rows = (state as JsonObject)?["route"] as JsonArray ?? state as JsonArray;
            Require(RulesFor(target).Where(r=>!r.Dns).All(r=>rows?.Any(row=>
                Field(row,"destination")==r.Destination && Field(row,"interface")==r.Device &&
                Field(row,"rejecting")=="false")==true),"Таблица маршрутизации не подтвердила изменения.");
        }
        await Request("/rci/system/configuration/save",new {});
    }

    private async Task RestoreDefault(TunnelHistory history,Change change)
    {
        await CheckDefault(change,true);
        history.Store(change with {Result=TunnelHistory.Pending});
        await SwitchRoutes(change.Next,change.Previous);
        history.Store(change with {Result="Маршруты восстановлены"});
    }

    internal async Task<string> ApplyTunnel(TunnelHistory history,Change change,TunnelFile? file)
    {
        Require(change.DefaultScope,"Неподдерживаемый профиль.");
        await CheckDefault(change);
        history.Store(change,true);
        bool switching = false;
        try
        {
            var plan = change.Next;
            if (file!=null)
            {
                var config=await Request("/rci/interface");
                Require(config is JsonObject map && !map.ContainsKey(plan.Interface),"Интерфейс уже занят.");
                await CreateTunnel(plan,file);
            }
            for (int n=0; ; n++)
            {
                var iface=(await Request("/rci/show/interface"))[plan.Interface];
                if (Online(iface) && Field(iface,"address")==plan.Address) break;
                Require(n<6,"Туннель не поднялся.");
                await Task.Delay(2000);
            }
            await CheckDefault(change);
            foreach (string domain in plan.List.Rules.Where(s=>!s.Contains('/')))
                await Command($"object-group fqdn {plan.Group} include {domain}");
            switching = true;
            await SwitchRoutes(change.Previous,plan);
            history.Store(change with {Result=TunnelHistory.Applied});
            return "Маршруты политики «По умолчанию» сохранены.";
        }
        catch
        {
            try
            {
                if (switching) await RestoreDefault(history,change);
                else { await Snapshot(); history.Store(change with {Result="Подготовка прервана"}); }
                return $"Операция прервана. Прежние маршруты сохранены. Проверьте {change.Next.Interface} и группу {change.Next.Group} в панели.";
            }
            catch { return TunnelHistory.Pending+". Проверьте состояние в истории."; }
        }
    }
}
