using System.Globalization;
using System.Text.Json;

namespace Darkstar;

/// <summary>One runway strip in map coordinates, for taxiing: where it is, which way it runs, how wide.</summary>
/// <param name="Name">DCS's own name for it ("13", "04R"); may be empty.</param>
/// <param name="TrueHeading">One of its two directions, degrees true.</param>
public sealed record TaxiRunway(string Name, MapPoint Center, double TrueHeading, double Length, double Width)
{
    private double Rad => TrueHeading * Math.PI / 180.0;

    /// <summary>Signed distance along the centreline from the centre, positive in <see cref="TrueHeading"/>'s direction.</summary>
    public double Along(MapPoint p) => (p.X - Center.X) * Math.Cos(Rad) + (p.Z - Center.Z) * Math.Sin(Rad);

    /// <summary>Distance from the centreline, either side.</summary>
    public double Across(MapPoint p) => Math.Abs(-(p.X - Center.X) * Math.Sin(Rad) + (p.Z - Center.Z) * Math.Cos(Rad));

    /// <summary>The end a departure on <paramref name="departureHeading"/> starts from.</summary>
    public MapPoint StartFor(double departureHeading)
    {
        var sign = SameDirection(departureHeading) ? -1 : 1;
        return new MapPoint(Center.X + sign * Length / 2 * Math.Cos(Rad), Center.Z + sign * Length / 2 * Math.Sin(Rad));
    }

    /// <summary>Distance along the runway from the start of a departure on that heading.</summary>
    public double FromStart(MapPoint p, double departureHeading) =>
        SameDirection(departureHeading) ? Along(p) + Length / 2 : Length / 2 - Along(p);

    /// <summary>Whether a heading is this strip's own direction rather than the reverse.</summary>
    public bool SameDirection(double heading)
    {
        var difference = Math.Abs(((heading - TrueHeading) % 360 + 540) % 360 - 180);
        return difference < 90;
    }

    /// <summary>On the paved strip, with a small margin - where a taxi line is "on the runway".</summary>
    public bool Covers(MapPoint p, double margin = 5) =>
        Across(p) <= Width / 2 + margin && Math.Abs(Along(p)) <= Length / 2 + margin;

    /// <summary>
    /// How far from the centreline an aircraft holds short. Real holding points sit 60-90 m out;
    /// DCS's networks have no marking for them, so this is the line drawn instead - wider runways
    /// further out, never closer than 60 m.
    /// </summary>
    public double HoldDistance => Math.Max(60, Width / 2 + 40);
}

/// <summary>A parking spot, as DCS's <c>Airbase:getParking()</c> reports it.</summary>
/// <param name="Index">The stand number pilots see in the mission editor and the slot list.</param>
/// <param name="Type">DCS's terminal type: 16 runway, 40 helicopters only, 68 hardened shelter, 72 airplanes only (open/shelter), 104 open air.</param>
/// <param name="Occupied">Something is standing on it right now.</param>
public sealed record TaxiStand(int Index, int Type, MapPoint Position, bool Occupied)
{
    /// <summary>Whether a fixed-wing aircraft may be sent here.</summary>
    public bool ForAirplanes => Type is 68 or 72 or 104;
}

/// <summary>Everything taxiing at one airbase needs: its runways, its stands and, if found, its network.</summary>
public sealed class TaxiAirfield
{
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";

    /// <summary>0 airdrome, 1 helipad/FARP, 2 ship - DCS's own airbase categories.</summary>
    public int Category { get; init; }

    public MapPoint Center { get; init; }

    /// <summary>The same centre as latitude/longitude, for the magnetic declination.</summary>
    public double Lat { get; init; }
    public double Lon { get; init; }

    public List<TaxiRunway> Runways { get; init; } = new();
    public List<TaxiStand> Stands { get; init; } = new();

    /// <summary>Set by <see cref="TaxiData.Attach"/>; null when no .rn4 file matched this field.</summary>
    public TaxiNetwork? Network { get; set; }

    /// <summary>The holding point signs from the airfield charts, set by <see cref="TaxiSigns.Attach"/>.</summary>
    public List<TaxiSign> Signs { get; set; } = new();

    /// <summary>How many stands and runway ends of this field the network has nodes at - the match score.</summary>
    public int MatchScore { get; set; }

    public bool IsAirdrome => Category == 0;
}

/// <summary>
/// Getting airfields and networks together: the airfield data DCS reports through Eval, the .rn4
/// files of the map, and which file belongs to which airfield.
/// </summary>
public static class TaxiData
{
    /// <summary>
    /// The Eval query: every airbase with its category, position, runways (with their centre, which
    /// the runway-in-use query does not need and does not ask for) and parking spots. Positions
    /// are DCS map x/z - the frame the .rn4 files use, so nothing needs converting.
    /// </summary>
    /// <remarks>
    /// A constant, like the runway query: nothing a pilot says and nothing from a setting is ever put
    /// into Lua that DCS executes. One field is picked out of the result in C#, not in the query.
    /// </remarks>
    public const string QueryLua = """
            local bases = {}
            if world and world.getAirbases then
              local ok, list = pcall(world.getAirbases)
              if ok and list then for _, b in pairs(list) do bases[#bases + 1] = b end end
            end
            local out = {}
            local seen = {}
            for _, b in pairs(bases) do
              local okName, name = pcall(function() return b:getName() end)
              if okName and name and not seen[name] then
                seen[name] = true
                local entry = { name = name, category = 0, x = 0, z = 0, runways = {}, stands = {} }
                pcall(function() entry.display = b:getDesc().displayName end)
                pcall(function() entry.category = b:getDesc().category end)
                pcall(function() local p = b:getPoint(); entry.x = p.x; entry.z = p.z end)
                pcall(function() local lat, lon = coord.LOtoLL(b:getPoint()); entry.lat = lat; entry.lon = lon end)
                pcall(function()
                  for _, r in pairs(b:getRunways() or {}) do
                    local p = r.position or {}
                    entry.runways[#entry.runways + 1] = { name = tostring(r.Name or ""), course = r.course or 0,
                      length = r.length or 0, width = r.width or 0, x = p.x or 0, z = p.z or 0 }
                  end
                end)
                if entry.category == 0 then
                  pcall(function()
                    for _, s in pairs(b:getParking() or {}) do
                      local p = s.vTerminalPos or {}
                      entry.stands[#entry.stands + 1] = { index = s.Term_Index or 0, type = s.Term_Type or 0,
                        x = p.x or 0, z = p.z or 0, occupied = (s.TO_AC and s.TO_AC ~= false) and true or false }
                    end
                  end)
                end
                out[#out + 1] = entry
              end
            end
            return out
            """;

    /// <summary>The Eval answer as airfields. Anything unreadable is skipped, never thrown.</summary>
    public static List<TaxiAirfield> Parse(string? json)
    {
        var result = new List<TaxiAirfield>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return result; }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array) return result;

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                var name = Text(entry, "name");
                if (name.Length == 0) continue;

                var runways = new List<TaxiRunway>();
                foreach (var r in Items(entry, "runways"))
                {
                    var length = Number(r, "length");
                    if (length <= 0) continue;
                    runways.Add(new TaxiRunway(Text(r, "name"), new MapPoint(Number(r, "x"), Number(r, "z")),
                        DcsAirfieldService.HeadingFromCourse(Number(r, "course")), length, Math.Max(Number(r, "width"), 20)));
                }

                var stands = new List<TaxiStand>();
                foreach (var s in Items(entry, "stands"))
                    stands.Add(new TaxiStand((int)Number(s, "index"), (int)Number(s, "type"),
                        new MapPoint(Number(s, "x"), Number(s, "z")),
                        s.TryGetProperty("occupied", out var o) && o.ValueKind == JsonValueKind.True));

                result.Add(new TaxiAirfield
                {
                    Name = name,
                    DisplayName = Text(entry, "display"),
                    Category = (int)Number(entry, "category"),
                    Center = new MapPoint(Number(entry, "x"), Number(entry, "z")),
                    Lat = Number(entry, "lat"),
                    Lon = Number(entry, "lon"),
                    Runways = MergeOverlapping(runways),
                    Stands = stands,
                });
            }
        }
        return result;
    }

    /// <summary>
    /// Gives every airdrome the network that fits it best: scored by stands sitting on a node (DCS
    /// puts one at every stand) and runway ends near one. By content rather than file name, because
    /// the names do not match the airfields' ("Nalchick", "TbilisiMilitary"). A score below 2 is no
    /// match - a network found only by coincidence is worse than none.
    /// </summary>
    /// <summary>
    /// Runways DCS lists twice on one strip, made one. Abu Dhabi Intl (Persian Gulf) has three
    /// entries for its two runways: the third lies on the southern one, shorter. Two runways on top
    /// of each other gave every crossing twice ("hold short runway 13 ..., hold short runway 31 ...",
    /// same place). Parallel within 3 degrees, centrelines within half a width, lengths overlapping:
    /// the longer one is kept, stretched over both.
    /// </summary>
    public static List<TaxiRunway> MergeOverlapping(List<TaxiRunway> runways)
    {
        var result = new List<TaxiRunway>();
        foreach (var runway in runways.OrderByDescending(r => r.Length))
        {
            var index = result.FindIndex(kept => OnTopOf(kept, runway));
            if (index < 0) { result.Add(runway); continue; }

            var kept = result[index];
            double half = runway.Length / 2, at = kept.Along(runway.Center);
            double from = Math.Min(-kept.Length / 2, at - half), to = Math.Max(kept.Length / 2, at + half);
            var rad = kept.TrueHeading * Math.PI / 180;
            var middle = (from + to) / 2;
            result[index] = kept with
            {
                Center = new MapPoint(kept.Center.X + middle * Math.Cos(rad), kept.Center.Z + middle * Math.Sin(rad)),
                Length = to - from,
                Width = Math.Max(kept.Width, runway.Width),
            };
        }
        // DCS's own order, for the report and for anything that numbers runways.
        return result.OrderBy(r => runways.FindIndex(x => x.Name == r.Name && x.TrueHeading == r.TrueHeading)).ToList();
    }

    private static bool OnTopOf(TaxiRunway a, TaxiRunway b)
    {
        var turn = Math.Abs(((b.TrueHeading - a.TrueHeading) % 180 + 270) % 180 - 90);   // 0 = parallel, either way
        if (turn > 3) return false;
        if (a.Across(b.Center) > Math.Max(a.Width, b.Width) / 2) return false;
        var at = a.Along(b.Center);
        return Math.Min(a.Length / 2, at + b.Length / 2) > Math.Max(-a.Length / 2, at - b.Length / 2);
    }

    public static void Attach(IEnumerable<TaxiAirfield> airfields, IReadOnlyList<TaxiNetwork> networks)
    {
        foreach (var field in airfields.Where(a => a.IsAirdrome))
        {
            var best = networks
                .Select(n => (Network: n, Score: Score(field, n)))
                .Where(x => x.Score >= 2)
                .OrderByDescending(x => x.Score)
                .FirstOrDefault();
            field.Network = best.Network;
            field.MatchScore = best.Network == null ? 0 : best.Score;
        }
    }

    internal static int Score(TaxiAirfield field, TaxiNetwork network)
    {
        // Far away from this field: skip the work.
        if (network.Nodes.Count == 0 || network.Nodes.Min(n => n.DistanceTo(field.Center)) > 10_000) return 0;

        var stands = field.Stands.Count(s => network.Nodes.Any(n => n.DistanceTo(s.Position) < 1));
        var ends = field.Runways
            .SelectMany(r => new[] { r.StartFor(r.TrueHeading), r.StartFor(r.TrueHeading + 180) })
            .Count(e => network.Nodes.Any(n => n.DistanceTo(e) < 5));
        return stands + ends;
    }

    /// <summary>Every .rn4 network in a folder; unreadable files are counted, not thrown.</summary>
    public static (List<TaxiNetwork> Networks, int Unreadable) ReadFolder(string folder)
    {
        var networks = new List<TaxiNetwork>();
        var unreadable = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.rn4").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var network = TaxiNetwork.ReadFile(file);
                if (network == null) unreadable++;
                else networks.Add(network);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return (networks, unreadable);
    }

    private static string Text(JsonElement e, string property) =>
        e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";

    private static double Number(JsonElement e, string property)
    {
        if (!e.TryGetProperty(property, out var v)) return 0;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            JsonValueKind.String when double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => 0,
        };
    }

    private static IEnumerable<JsonElement> Items(JsonElement e, string property) =>
        e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).ToList()
            : Enumerable.Empty<JsonElement>();
}
