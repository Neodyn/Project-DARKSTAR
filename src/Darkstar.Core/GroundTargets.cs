using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Darkstar;

/// <summary>A SAM system as the bot knows it: its NATO name and how far it reaches, which ranks it.</summary>
public sealed record SamSystem(string Name, double ReachNm);

/// <summary>
/// One ground target that may be reported: a marked group or static object, or a SAM site.
/// <paramref name="Lat"/>/<paramref name="Lon"/>/<paramref name="AltitudeMeters"/> are the unit the
/// coordinates are given for - for a SAM site its longest-reaching launcher, since that is what
/// gets struck. <paramref name="ThreatNm"/> ranks targets: a SAM's reach, 0 for anything else.
/// </summary>
public sealed record GroundTarget(string GroupName, string Label, double Lat, double Lon, double AltitudeMeters,
    double ThreatNm, bool Marked);

/// <summary>One unit of a ground group, as DCS-gRPC lists it.</summary>
public sealed record GroundUnit(string Type, double Lat, double Lon, double AltitudeMeters);

/// <summary>A waypoint of a flight plan, numbered as the mission editor and the F10 map number them (the start is 0).</summary>
public sealed record RoutePoint(int Number, double Lat, double Lon);

/// <summary>The target reported, how far it is from the point asked about, and - for a route - which waypoint that is.</summary>
public sealed record GroundTargetPick(GroundTarget Target, double DistanceNm, RoutePoint? Waypoint);

/// <summary>Where a pilot asked to look.</summary>
public enum TargetSearch
{
    /// <summary>Around the pilot's own aircraft.</summary>
    NearMe,

    /// <summary>Around one waypoint of their flight plan: "near waypoint three".</summary>
    NearWaypoint,

    /// <summary>Around every waypoint of their flight plan after the start.</summary>
    Route,
}

/// <summary>
/// "High value target near waypoint three": which ground target to name, and the words for it.
/// Pure - the units, the flight plan and the aircraft type are passed in - so every rule is
/// tested without a mission.
///
/// WHAT COUNTS. DCS-gRPC sees every unit, scouted or not, so the mission maker decides: a ground
/// group or static object whose name starts with one of <c>DcsTargetNamePrefixes</c> ("HVT-"), and
/// - with <c>DcsTargetIncludeSamSites</c> - any ground group with a launcher of a known SAM system
/// (<see cref="SamSystems"/>). Aircraft and ships never: aircraft are the threat circle's and the
/// picture's, ships are not asked for yet.
///
/// WHICH ONE. One target per answer, the most dangerous: the longest SAM reach wins, then the
/// nearest. A marked target that is no SAM ranks below every SAM site in the area - the threat
/// first, then the rest.
///
/// WAYPOINTS are the flight plan as the mission maker drew it, numbered as on the F10 map and in
/// the mission editor (the start is waypoint 0). Some cockpits count from 1 instead (the F-16's
/// steerpoint 1 is waypoint 0), and a route changed in the cockpit is not seen - documented, not
/// guessed at.
/// </summary>
public static class GroundTargets
{
    /// <summary>
    /// Known SAM launchers by DCS type name. A group counts as a SAM site when one of its units is
    /// in here; radars alone do not make one (a radar without launchers shoots nothing). The reach
    /// is the system's rough maximum engagement range, which ranks sites against each other - not a
    /// promise about any particular shot.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, SamSystem> SamSystems =
        new Dictionary<string, SamSystem>(StringComparer.OrdinalIgnoreCase)
        {
            ["S-200_Launcher"] = new("SA-5", 130),
            ["S-300PS 5P85C ln"] = new("SA-10", 40),
            ["S-300PS 5P85D ln"] = new("SA-10", 40),
            ["Patriot ln"] = new("Patriot", 50),
            ["S_75M_Volhov"] = new("SA-2", 24),
            ["Hawk ln"] = new("Hawk", 24),
            ["SA-11 Buk LN 9A310M1"] = new("SA-11", 19),
            ["Kub 2P25 ln"] = new("SA-6", 13),
            ["5p73 s-125 ln"] = new("SA-3", 13),
            ["NASAMS_LN_B"] = new("NASAMS", 8),
            ["NASAMS_LN_C"] = new("NASAMS", 8),
            ["Tor 9A331"] = new("SA-15", 6.5),
            ["HQ-7_LN_SP"] = new("HQ-7", 6.5),
            ["HQ-7_LN_P"] = new("HQ-7", 6.5),
            ["Osa 9A33 ln"] = new("SA-8", 5.5),
            ["2S6 Tunguska"] = new("SA-19", 4.3),
            ["Roland ADS"] = new("Roland", 4.3),
            ["rapier_fsa_launcher"] = new("Rapier", 3.6),
            ["M48 Chaparral"] = new("Chaparral", 3.5),
            ["Strela-10M3"] = new("SA-13", 2.7),
            ["M1097 Avenger"] = new("Avenger", 2.5),
            ["M6 Linebacker"] = new("Linebacker", 2.5),
            ["Strela-1 9P31"] = new("SA-9", 2.3),
        };

    /// <summary>The built-in launchers plus the server's own (<c>DcsTargetExtraSamTypes</c>), which win on a clash.</summary>
    public static Dictionary<string, SamSystem> SamTable(AppConfig config)
    {
        var table = new Dictionary<string, SamSystem>(SamSystems, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in config.DcsTargetExtraSamTypes)
            if (ParseSamEntry(entry) is { } parsed)
                table[parsed.Type] = parsed.System;
        return table;
    }

    /// <summary>"CHAP_TorM2=SA-15C=8" - or null when it is not that shape.</summary>
    public static (string Type, SamSystem System)? ParseSamEntry(string? entry)
    {
        var parts = (entry ?? "").Split('=');
        if (parts.Length != 3) return null;
        var type = parts[0].Trim();
        var name = parts[1].Trim();
        if (type.Length == 0 || name.Length == 0) return null;
        if (!double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var reach) || reach <= 0)
            return null;
        return (type, new SamSystem(name, reach));
    }

    /// <summary>"A-10C_2=MGRS" - or null when it is not that shape.</summary>
    public static (string Type, CoordinateFormat Format)? ParseFormatEntry(string? entry)
    {
        var parts = (entry ?? "").Split('=');
        if (parts.Length != 2 || parts[0].Trim().Length == 0) return null;
        return Coordinates.ParseFormat(parts[1]) is { } format ? (parts[0].Trim(), format) : null;
    }

    /// <summary>The format the asking aircraft's navigation system takes; the default for types not listed.</summary>
    public static CoordinateFormat FormatFor(string? aircraftType, AppConfig config)
    {
        if (!string.IsNullOrWhiteSpace(aircraftType))
            foreach (var entry in config.DcsTargetCoordinateFormats)
                if (ParseFormatEntry(entry) is { } parsed &&
                    string.Equals(parsed.Type, aircraftType.Trim(), StringComparison.OrdinalIgnoreCase))
                    return parsed.Format;
        return Coordinates.ParseFormat(config.DcsTargetDefaultCoordinateFormat) ?? CoordinateFormat.Ddm;
    }

    /// <summary>The prefix the name is marked with, or null.</summary>
    public static string? MarkedWith(string name, IEnumerable<string> prefixes) =>
        prefixes.Where(p => !string.IsNullOrWhiteSpace(p))
            .OrderByDescending(p => p.Length)
            .FirstOrDefault(p => name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A ground group as a target, or null when it is none: neither marked nor (with
    /// <paramref name="includeSams"/>) a SAM site, or no unit left alive.
    /// </summary>
    public static GroundTarget? FromGroup(string groupName, IReadOnlyList<GroundUnit> units, IReadOnlyList<string> prefixes,
        bool includeSams, IReadOnlyDictionary<string, SamSystem> sams)
    {
        if (units.Count == 0) return null;

        var prefix = MarkedWith(groupName, prefixes);
        var launcher = units
            .Select(u => (Unit: u, System: sams.TryGetValue(u.Type ?? "", out var system) ? system : null))
            .Where(x => x.System != null)
            .OrderByDescending(x => x.System!.ReachNm)
            .FirstOrDefault();

        if (launcher.System != null && (includeSams || prefix != null))
        {
            var unit = launcher.Unit;
            return new GroundTarget(groupName, $"{launcher.System.Name} site", unit.Lat, unit.Lon, unit.AltitudeMeters,
                launcher.System.ReachNm, prefix != null);
        }

        if (prefix == null) return null;
        var first = units[0];
        return new GroundTarget(groupName, LabelFrom(groupName, prefix), first.Lat, first.Lon, first.AltitudeMeters, 0, true);
    }

    /// <summary>A static object as a target - only when marked; a static cannot be a SAM site.</summary>
    public static GroundTarget? FromStatic(string name, double lat, double lon, double altitudeMeters, IReadOnlyList<string> prefixes)
    {
        var prefix = MarkedWith(name, prefixes);
        return prefix == null ? null : new GroundTarget(name, LabelFrom(name, prefix), lat, lon, altitudeMeters, 0, true);
    }

    /// <summary>"HVT-Command_Post-2" -> "Command Post": the name without the mark, the separators and a trailing count.</summary>
    internal static string LabelFrom(string name, string prefix)
    {
        var rest = name[prefix.Length..].Replace('_', ' ').Replace('-', ' ');
        rest = Regex.Replace(rest, @"\s+\d+$", "");
        rest = Regex.Replace(rest, @"\s+", " ").Trim();
        return rest.Length > 0 ? rest : "target";
    }

    /// <summary>The most dangerous target within <paramref name="radiusNm"/> of a point: the longest reach, then the nearest.</summary>
    public static GroundTargetPick? Best(IEnumerable<GroundTarget> targets, double lat, double lon, double radiusNm) =>
        targets
            .Select(t => new GroundTargetPick(t, DcsIntelService.DistanceNm(lat, lon, t.Lat, t.Lon), null))
            .Where(p => p.DistanceNm <= radiusNm)
            .OrderByDescending(p => p.Target.ThreatNm)
            .ThenBy(p => p.DistanceNm)
            .FirstOrDefault();

    /// <summary>
    /// The most dangerous target within <paramref name="radiusNm"/> of any waypoint after the start,
    /// with the waypoint it is nearest to. The start is left out: it is the home field.
    /// </summary>
    public static GroundTargetPick? BestAlongRoute(IEnumerable<GroundTarget> targets, IReadOnlyList<RoutePoint> route, double radiusNm)
    {
        var points = route.Where(p => p.Number > 0).ToList();
        if (points.Count == 0) return null;

        return targets
            .Select(t =>
            {
                var nearest = points.MinBy(p => DcsIntelService.DistanceNm(p.Lat, p.Lon, t.Lat, t.Lon))!;
                return new GroundTargetPick(t, DcsIntelService.DistanceNm(nearest.Lat, nearest.Lon, t.Lat, t.Lon), nearest);
            })
            .Where(p => p.DistanceNm <= radiusNm)
            .OrderByDescending(p => p.Target.ThreatNm)
            .ThenBy(p => p.DistanceNm)
            .FirstOrDefault();
    }

    private static readonly Dictionary<string, int> NumberWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["zero"] = 0, ["one"] = 1, ["two"] = 2, ["to"] = 2, ["too"] = 2, ["three"] = 3, ["tree"] = 3, ["four"] = 4,
        ["for"] = 4, ["five"] = 5, ["fife"] = 5, ["six"] = 6, ["seven"] = 7, ["eight"] = 8, ["nine"] = 9,
        ["niner"] = 9, ["ten"] = 10, ["eleven"] = 11, ["twelve"] = 12, ["thirteen"] = 13, ["fourteen"] = 14,
        ["fifteen"] = 15, ["sixteen"] = 16, ["seventeen"] = 17, ["eighteen"] = 18, ["nineteen"] = 19, ["twenty"] = 20,
    };

    /// <summary>
    /// The waypoint number in "near waypoint three", "steerpoint 12", "way point one two" - or null
    /// when no waypoint is named. Figures spoken one by one count as one number.
    /// </summary>
    public static int? ParseWaypoint(string transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript)) return null;
        var match = Regex.Match(transcript.ToLowerInvariant(), @"\b(?:way\s*point|steer\s*point|wp|stpt)\s*(?:number\s+)?([a-z0-9\s]+)");
        if (!match.Success) return null;

        var tokens = Regex.Split(match.Groups[1].Value, @"\s+").Where(t => t.Length > 0).ToList();
        if (tokens.Count == 0) return null;
        if (int.TryParse(tokens[0], NumberStyles.None, CultureInfo.InvariantCulture, out var direct)) return direct;

        var digits = new List<int>();
        foreach (var token in tokens)
        {
            if (!NumberWords.TryGetValue(token, out var value)) break;

            // "to", "too", "for" are what speech recognition writes for two and four - but only
            // straight after "waypoint"; after a figure they are words again ("waypoint three for
            // the strike").
            if (digits.Count > 0 && token is "to" or "too" or "for") break;
            if (value >= 10) return digits.Count == 0 ? value : null;
            digits.Add(value);
            if (digits.Count == 2) break;
        }

        return digits.Count switch
        {
            0 => null,
            1 => digits[0],
            _ => digits[0] * 10 + digits[1],
        };
    }

    /// <summary>
    /// The flight plans of every group with a player slot, from the mission itself. Read-only, no
    /// interpolation: the group asked about is picked in C# afterwards, so not even a group name is
    /// ever put into Lua. Waypoints are converted to latitude/longitude in DCS, which knows its own
    /// map projection.
    /// </summary>
    public const string RouteQueryLua = """
        local out = {}
        local mission = env and env.mission
        if not (mission and mission.coalition and coord and coord.LOtoLL) then return out end
        for _, side in pairs(mission.coalition) do
          for _, country in pairs(side.country or {}) do
            for _, category in pairs({ "plane", "helicopter" }) do
              local holder = country[category]
              for _, group in pairs((holder and holder.group) or {}) do
                local player = false
                for _, unit in pairs(group.units or {}) do
                  if unit.skill == "Client" or unit.skill == "Player" then player = true end
                end
                local points = group.route and group.route.points
                if player and points then
                  local route = {}
                  for i, p in ipairs(points) do
                    local ok, lat, lon = pcall(coord.LOtoLL, { x = p.x or 0, y = 0, z = p.y or 0 })
                    if ok and lat then route[#route + 1] = { n = i - 1, lat = lat, lon = lon } end
                  end
                  out[#out + 1] = { name = tostring(group.name or ""), points = route }
                end
              end
            end
          end
        end
        return out
        """;

    /// <summary>The answer to <see cref="RouteQueryLua"/>, by group name (any case). Anything unreadable is left out.</summary>
    public static Dictionary<string, List<RoutePoint>> ParseRoutes(string? json)
    {
        var routes = new Dictionary<string, List<RoutePoint>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return routes;

        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return routes; }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array) return routes;
            foreach (var group in document.RootElement.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object ||
                    !group.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String ||
                    !group.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array)
                    continue;

                var route = new List<RoutePoint>();
                foreach (var point in points.EnumerateArray())
                {
                    if (point.ValueKind == JsonValueKind.Object &&
                        point.TryGetProperty("n", out var n) && n.TryGetInt32(out var number) &&
                        point.TryGetProperty("lat", out var lat) && lat.ValueKind == JsonValueKind.Number &&
                        point.TryGetProperty("lon", out var lon) && lon.ValueKind == JsonValueKind.Number)
                        route.Add(new RoutePoint(number, lat.GetDouble(), lon.GetDouble()));
                }

                if (route.Count > 0) routes[name.GetString()!] = route;
            }
        }

        return routes;
    }

    /// <summary>"north-east" for a true bearing - where the target lies from a waypoint, to the nearest of eight.</summary>
    internal static string Direction(double bearing) =>
        new[] { "north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west" }
            [(int)Math.Round(DcsIntelService.NormalizeBearing(bearing) / 45.0) % 8];

    /// <summary>
    /// The radio reply: "Enfield 1-1, high value target near waypoint three: SA-11 site, four miles
    /// north-east of waypoint three. Coordinates north four two, one zero decimal five one two, ...
    /// elevation 1240 feet." Near the pilot the position is a bearing and
    /// range from them instead, in the bearing the rest of the bot uses.
    /// </summary>
    public static string Reply(GroundTargetPick pick, TargetSearch search, string? pilot, double fromLat, double fromLon,
        double declination, CoordinateFormat format, AppConfig config)
    {
        var target = pick.Target;
        var address = string.IsNullOrWhiteSpace(pilot) ? "" : pilot.Trim() + ", ";
        var miles = Math.Max(1, (int)Math.Round(pick.DistanceNm));
        var label = DcsIntelService.SpeakType(target.Label);

        string where;
        string heading;
        if (search == TargetSearch.NearMe)
        {
            var bearing = DcsIntelService.MagneticBearing(fromLat, fromLon, target.Lat, target.Lon, declination);
            heading = "high value target";
            where = $"bearing {DcsIntelService.SpeakBearing(bearing)}, {DcsIntelService.SpeakCount(miles)} {(miles == 1 ? "mile" : "miles")}";
        }
        else
        {
            var waypoint = pick.Waypoint!;
            var spokenWaypoint = DcsIntelService.SpeakCount(waypoint.Number);
            heading = $"high value target near waypoint {spokenWaypoint}";
            where = pick.DistanceNm < 0.5
                ? $"at waypoint {spokenWaypoint}"
                : $"{DcsIntelService.SpeakCount(miles)} {(miles == 1 ? "mile" : "miles")} " +
                  $"{Direction(DcsIntelService.TrueBearing(waypoint.Lat, waypoint.Lon, target.Lat, target.Lon))} of waypoint {spokenWaypoint}";
        }

        // Elevation as a number, not figure by figure: "one thousand two hundred forty feet" is how
        // it is said, and the TTS reads it so.
        var feet = (int)Math.Round(target.AltitudeMeters * 3.28084);
        return $"{address}{heading}: {label}, {where}. Coordinates {Coordinates.Speech(target.Lat, target.Lon, format)}, " +
               $"elevation {Math.Max(0, feet).ToString(CultureInfo.InvariantCulture)} feet.";
    }

    /// <summary>The same for the screen and the map mark: short, and every figure exact.</summary>
    public static string Text(GroundTargetPick pick, TargetSearch search, CoordinateFormat format)
    {
        var target = pick.Target;
        var near = search == TargetSearch.NearMe ? "near you" : $"near WP{pick.Waypoint!.Number}";
        var feet = (int)Math.Round(target.AltitudeMeters * 3.28084);
        return $"HVT {near}: {target.Label}\n{Coordinates.Text(target.Lat, target.Lon, format)}\nElevation {feet} ft";
    }
}
