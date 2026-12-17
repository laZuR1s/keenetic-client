using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KeeneticClients;

internal sealed record Traffic(double?[] Received, double?[] Sent, double? Down, double? Up, int Step)
{
    // Each byte value represents one completed bucket. Speed values are bits per second.
    internal static Traffic Parse(JsonNode response, int detail)
    {
        int step = detail switch { 0 => 3, 1 => 60, 2 => 180, 3 => 1440, _ => throw new ArgumentOutOfRangeException(nameof(detail)) };
        if (response is not JsonArray { Count: 4 } rows) throw new JsonException();
        var sets = rows.Select(row =>
        {
            var data = row?["show"]?["ip"]?["hotspot"]?["rrd"]?["data"] as JsonArray ?? throw new JsonException();
            var points = new SortedDictionary<double,double?>();
            foreach (var sample in data.OfType<JsonObject>())
            {
                if (!double.TryParse(sample["t"]?.ToString(), CultureInfo.InvariantCulture, out var time) || !double.IsFinite(time)) continue;
                points[time] = double.TryParse(sample["v"]?.ToString(), CultureInfo.InvariantCulture, out var v) &&
                    double.IsFinite(v) && v >= 0 && time >= 0 ? v : null;
            }
            return points;
        }).ToArray();
        var now = sets.SelectMany(s => s.Keys).DefaultIfEmpty(-1).Max();
        if (now < 0) throw new JsonException();
        double?[] Series(int index)
        {
            var result = new double?[60];
            foreach (var (time, value) in sets[index])
            {
                int age = (int)Math.Floor((now - time + 0.3) / step);
                if (age is >= 0 and < 60) result[59 - age] = value;
            }
            return result;
        }
        double? Current(int index) => sets[index].Count > 0 && now - sets[index].Last().Key < 4
            ? sets[index].Last().Value / 1e6 : null;
        return new(Series(0), Series(1), Current(2), Current(3), step);
    }
}
