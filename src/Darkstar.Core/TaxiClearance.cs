using System.Collections.Concurrent;
using System.Globalization;

namespace Darkstar;

/// <summary>
/// The tower's taxi instructions, as words: to the holding point of the runway in use, or to a free
/// stand after landing. Pure - everything it needs is passed in - so the wording is tested with
/// numbers rather than a running mission. The route comes from <see cref="TaxiPlanner"/>; this only
/// says it.
///
/// ALMOST WITHOUT NAMES: DCS's networks carry no taxiway letters, so a route is told the way it can
/// be - the holding point by its letter where the airfield charts settle it (<see cref="TaxiSigns"/>),
/// the distance, the first turn, and every runway on the way with where to hold short of it. A
/// route that runs along a runway (an island field without a parallel taxiway) is a backtrack and
/// is said as one, rather than as two hold shorts on the same strip.
///
/// WITHOUT A NETWORK the instruction is still given, just shorter: "taxi to holding point runway two
/// seven" is what a pilot needs most, and the runway in use comes from the wind, not the network.
/// </summary>
public static class TaxiClearance
{
    /// <summary>What was said, and why - the diagnostics go to the log and the GUI's test button.</summary>
    public sealed record Result(string Text, string Diagnostics, TaxiPlanner.Plan? Plan = null, TaxiStand? Stand = null);

    /// <summary>
    /// To the holding point of the runway in use.
    /// </summary>
    /// <param name="field">The airfield with its network, or null when none was found.</param>
    /// <param name="aircraft">The aircraft in map coordinates, or null when it could not be placed.</param>
    /// <param name="designator">The runway in use as the ATIS names it ("27", "13L").</param>
    /// <param name="departureHeading">Its direction, degrees true.</param>
    public static Result ToRunway(TaxiAirfield? field, MapPoint? aircraft, string designator, double departureHeading,
        double declination, AppConfig config, string? pilot = null)
    {
        var spokenRunway = $"runway {DcsAirfieldService.SpeakDesignator(designator, config)}";
        var opening = $"{Address(pilot)}taxi to holding point {spokenRunway}";

        if (field?.Network == null || aircraft is not { } position)
            return new Result(opening + ".", Why(field, aircraft));

        var runway = RunwayFor(field, designator, departureHeading, declination);
        if (runway == null)
            return new Result(opening + ".", $"no runway of {field.Name} runs {departureHeading:0}° true");

        var plan = TaxiPlanner.ToHoldingPoint(field, position, runway, departureHeading);
        if (!plan.Ok)
            return new Result(opening + ".", $"no route: {plan.Problem}", plan);

        var (taxiway, why) = config.DcsTaxiSayHoldingPoint
            ? TaxiSigns.HoldingPoint(field, runway, plan.Destination, declination)
            : (null, "holding points are not named (DcsTaxiSayHoldingPoint)");
        if (taxiway != null)
            opening = $"{Address(pilot)}taxi to holding point {TaxiSigns.Speak(taxiway, config.DcsIntelSlowSpeech)}, {spokenRunway}";

        return new Result(opening + Route(plan, runway, departureHeading, declination, config) + ".",
            $"route {plan.Length:0} m, {plan.Turns.Count} turn(s), {plan.Crossings.Count} runway(s) on the way; {why}", plan);
    }

    /// <summary>
    /// To the nearest free stand, by taxi distance. <paramref name="inUse"/> is the runway in use,
    /// when known: a run along it is a backtrack in its terms.
    /// </summary>
    public static Result ToParking(TaxiAirfield? field, MapPoint? aircraft, string? designator, double? inUseHeading,
        double declination, AppConfig config, string? pilot = null)
    {
        var opening = $"{Address(pilot)}taxi to parking";

        if (field?.Network == null || aircraft is not { } position)
            return new Result(opening + ".", Why(field, aircraft));

        var (plan, stand) = TaxiPlanner.ToParking(field, position);
        if (!plan.Ok || stand == null)
            return new Result(opening + ".", $"no route: {plan.Problem}", plan);

        var inUse = designator != null && inUseHeading is { } heading ? RunwayFor(field, designator, heading, declination) : null;
        var spokenStand = config.DcsIntelSlowSpeech
            ? DcsAirfieldService.SpeakDigits(stand.Index)
            : stand.Index.ToString(CultureInfo.InvariantCulture);

        return new Result($"{opening}, stand {spokenStand}" + Route(plan, inUse, inUseHeading, declination, config) + ".",
            $"stand {stand.Index}, route {plan.Length:0} m, {plan.Turns.Count} turn(s), {plan.Crossings.Count} runway(s) on the way",
            plan, stand);
    }

    /// <summary>
    /// The route after the opening: ", 1200 meters, first turn left in 150 meters, hold short
    /// runway 09 in 600 meters". Runways in the order they come.
    /// </summary>
    public static string Route(TaxiPlanner.Plan plan, TaxiRunway? inUse, double? inUseHeading, double declination, AppConfig config)
    {
        var parts = new List<string> { $"{Meters(plan.Length)} meters" };
        if (plan.Turns.Count > 0)
        {
            var first = plan.Turns[0];
            parts.Add($"first turn {(first.Left ? "left" : "right")} in {Meters(first.At)} meters");
        }
        foreach (var crossing in plan.Crossings)
            parts.Add(Say(crossing, inUse, inUseHeading, declination, config));
        return ", " + string.Join(", ", parts);
    }

    /// <summary>
    /// One runway on the way. Across it: hold short. Along it: a backtrack when that is against the
    /// direction in use ("backtrack runway 27" - taxi on 27 towards its threshold), otherwise "taxi
    /// along" in the direction travelled. Both still begin at a hold line, which is where the
    /// distance points: nobody is told to roll onto a runway without knowing where it starts.
    /// </summary>
    public static string Say(TaxiPlanner.Crossing crossing, TaxiRunway? inUse, double? inUseHeading, double declination, AppConfig config)
    {
        string Name(double heading) => DcsAirfieldService.SpeakDesignator(TaxiCheck.Designator(crossing.Runway, heading, declination), config);
        var at = Meters(crossing.HoldAt);

        if (!crossing.AlongRunway)
            return $"hold short runway {Name(crossing.Runway.TrueHeading)} in {at} meters";

        var travel = crossing.TravelHeading;
        var length = Meters(Math.Abs(crossing.Travel));

        if (inUseHeading is { } heading && inUse != null && SameStrip(crossing.Runway, inUse))
        {
            var against = Math.Abs(TaxiPlanner.SignedDifference(travel, heading)) > 90;
            return against
                ? $"backtrack runway {Name(heading)} in {at} meters for {length} meters"
                : $"taxi along runway {Name(heading)} in {at} meters for {length} meters";
        }

        return $"taxi along runway {Name(travel)} in {at} meters for {length} meters";
    }

    /// <summary>The runway strip of the field that the designator and heading describe.</summary>
    internal static TaxiRunway? RunwayFor(TaxiAirfield field, string designator, double heading, double declination)
    {
        var parallel = field.Runways
            .Where(r => Math.Abs(TaxiPlanner.SignedDifference(r.TrueHeading, heading)) < 15 ||
                        Math.Abs(TaxiPlanner.SignedDifference(r.TrueHeading + 180, heading)) < 15)
            .ToList();
        return parallel.FirstOrDefault(r => TaxiCheck.Designator(r, heading, declination) == designator) ?? parallel.FirstOrDefault();
    }

    private static bool SameStrip(TaxiRunway a, TaxiRunway b) =>
        ReferenceEquals(a, b) ||
        (Math.Abs(((b.TrueHeading - a.TrueHeading) % 180 + 270) % 180 - 90) < 5 && a.Across(b.Center) < Math.Max(a.Width, b.Width) / 2);

    /// <summary>Distances as spoken: to 50 m, at least 50.</summary>
    public static int Meters(double meters) => Math.Max(50, (int)(Math.Round(meters / 50.0) * 50));

    private static string Address(string? pilot) => string.IsNullOrWhiteSpace(pilot) ? "" : pilot.Trim() + ", ";

    private static string Why(TaxiAirfield? field, MapPoint? aircraft) =>
        field == null ? "no taxi data for this airfield (no DCS installation found, or no Eval)"
        : field.Network == null ? $"no taxi network matched {field.Name}"
        : "the aircraft has no map position (DCS-gRPC older than 0.7?)";
}

/// <summary>
/// The last taxi instruction each pilot was given, for "say again taxi". Kept under every name the
/// pilot can be recognised by - their SRS name and, from the F10 menu, their DCS group - so a
/// clearance asked for by voice can be repeated from the menu and the other way round. Old ones
/// expire: a clearance from twenty minutes ago describes a route from somewhere the aircraft no
/// longer is.
/// </summary>
public sealed class TaxiClearanceMemory
{
    public static readonly TimeSpan KeepFor = TimeSpan.FromMinutes(20);

    private readonly ConcurrentDictionary<string, (string Text, DateTime At)> _last = new();

    public void Remember(string text, DateTime now, params string?[] names)
    {
        foreach (var key in Keys(names))
            _last[key] = (text, now);
    }

    public string? Recall(DateTime now, params string?[] names)
    {
        foreach (var key in Keys(names))
            if (_last.TryGetValue(key, out var entry) && now - entry.At <= KeepFor)
                return entry.Text;
        return null;
    }

    private static IEnumerable<string> Keys(string?[] names) =>
        names.Select(PilotNames.CanonicalKey).Where(k => k.Length > 0).Distinct();
}
