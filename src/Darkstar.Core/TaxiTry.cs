namespace Darkstar;

/// <summary>
/// Taxi instructions without an aircraft, for the config editor: from any stand to either end of a
/// runway, or back to parking as if just landed. The sentences come from <see cref="TaxiClearance"/>,
/// so what is tried here is what a pilot gets - apart from the QNH, which needs the weather.
/// </summary>
public static class TaxiTry
{
    /// <summary>One direction of a runway.</summary>
    public sealed record RunwayEnd(string Designator, double Heading, TaxiRunway Runway);

    /// <summary>The airfields there is something to try at.</summary>
    public static List<TaxiAirfield> Fields(IEnumerable<TaxiAirfield> airfields) =>
        airfields.Where(f => f.Network != null && f.Runways.Count > 0 && f.Stands.Count > 0)
                 .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();

    public static List<RunwayEnd> Ends(TaxiAirfield field, double declination) =>
        field.Runways.SelectMany(r => new[] { r.TrueHeading, DcsIntelService.NormalizeBearing(r.TrueHeading + 180) }
                .Select(h => new RunwayEnd(TaxiCheck.Designator(r, h, declination), h, r)))
             .OrderBy(e => e.Designator, StringComparer.Ordinal).ToList();

    public static TaxiClearance.Result FromStand(TaxiAirfield field, TaxiStand stand, RunwayEnd end, double declination, AppConfig config, string? pilot) =>
        TaxiClearance.ToRunway(field, stand.Position, end.Designator, end.Heading, declination, config, pilot);

    /// <summary>
    /// To the nearest free stand after landing on this end, from where a landing leaves the runway:
    /// the holding point furthest down it. No start when the runway has none.
    /// </summary>
    public static (TaxiClearance.Result Result, MapPoint? Start) AfterLanding(TaxiAirfield field, RunwayEnd end, double declination, AppConfig config, string? pilot)
    {
        var entries = field.Network == null ? new List<TaxiPlanner.Entry>() : TaxiPlanner.Entries(field.Network, end.Runway, field.Runways);
        MapPoint? start = entries.Count == 0 ? null : entries.MaxBy(e => end.Runway.FromStart(e.Point, end.Heading))!.Point;
        return start == null
            ? (new TaxiClearance.Result("", $"no taxiway leaves runway {end.Designator}"), null)
            : (TaxiClearance.ToParking(field, start, end.Designator, end.Heading, declination, config, pilot), start);
    }
}
