namespace Darkstar;

/// <summary>A holding point sign in DCS map coordinates.</summary>
public sealed record TaxiSign(string Taxiway, string Runways, MapPoint Position);

/// <summary>
/// The letter of the holding point a taxi route ends at: "taxi to holding point Alpha". The signs
/// come from the airfield charts (<see cref="AirfieldChartBook"/>), the route from DCS's network.
///
/// ONLY WHEN IT IS CERTAIN. A wrong letter sends a pilot to the wrong end of a runway, a missing one
/// costs nothing - the instruction is then what it was before. The sign has to be close to where the
/// route ends, measured along the taxiways and not through the air, and no sign with another letter
/// may be nearly as close. Measured on the real networks of the Persian Gulf, signs stand within a
/// few metres of a taxi line and 70 to 120 m from the centreline, while the hold line this bot draws
/// is at 60 to 70 m: so the route usually passes the sign, or ends just past the turn to it.
/// </summary>
public static class TaxiSigns
{
    /// <summary>Further than this along the taxiways, a sign belongs to another holding point.</summary>
    public const double ReachMeters = 120;

    /// <summary>A sign further than this from every taxi line stands somewhere this network does not know.</summary>
    private const double OffLineMeters = 40;

    // ---------------------------------------------------------------------------------------
    // From latitude and longitude to the map
    // ---------------------------------------------------------------------------------------

    private const double Rad = Math.PI / 180;
    private const double E2 = 0.00669437999;

    /// <summary>Metres per radian north-south and east-west at a latitude (WGS84).</summary>
    private static (double North, double East) Radii(double lat)
    {
        var w = Math.Sqrt(1 - E2 * Math.Pow(Math.Sin(lat * Rad), 2));
        return (6378137 * (1 - E2) / (w * w * w), 6378137 / w);
    }

    /// <summary>
    /// The meridian where map north is true north, or null. Every DCS map is a transverse Mercator
    /// projection with its own; rather than keep a table that a new map is missing from, it is worked
    /// out from the airfields, which DCS reports in both kinds of coordinates: between two of them,
    /// the angle between the true and the map bearing gives it away.
    /// </summary>
    internal static double? CentralMeridian(IReadOnlyList<TaxiAirfield> fields)
    {
        var known = fields.Where(f => (f.Lat != 0 || f.Lon != 0) && f.Category != 2).OrderBy(f => f.Category).Take(40).ToList();
        var found = new List<double>();
        for (var i = 0; i < known.Count; i++)
        {
            for (var j = i + 1; j < known.Count; j++)
            {
                var (a, b) = (known[i], known[j]);
                var middle = (a.Lat + b.Lat) / 2;
                if (Math.Abs(middle) < 5 || a.Center.DistanceTo(b.Center) < 30_000) continue;
                var (north, east) = Radii(middle);
                var trueBearing = Math.Atan2((b.Lon - a.Lon) * Rad * east * Math.Cos(middle * Rad), (b.Lat - a.Lat) * Rad * north);
                var mapBearing = Math.Atan2(b.Center.Z - a.Center.Z, b.Center.X - a.Center.X);
                var convergence = Math.IEEERemainder(trueBearing - mapBearing, 2 * Math.PI);
                found.Add((a.Lon + b.Lon) / 2 - convergence / Math.Sin(middle * Rad) / Rad);
            }
        }
        if (found.Count == 0) return null;
        found.Sort();
        return found[found.Count / 2];
    }

    /// <summary>
    /// A position near an airfield in map coordinates, measured from the airfield, whose position is
    /// known in both. Within a few centimetres of the full projection over the size of an airfield.
    /// </summary>
    internal static MapPoint ToMap(double lat, double lon, TaxiAirfield field, double meridian)
    {
        var (radiusNorth, radiusEast) = Radii(field.Lat);
        var sin = Math.Sin(field.Lat * Rad);
        var dLon = (lon - field.Lon) * Rad;
        var scale = 0.9996 * (1 + Math.Pow((field.Lon - meridian) * Rad * Math.Cos(field.Lat * Rad), 2) / 2);
        var north = scale * ((lat - field.Lat) * Rad * radiusNorth + dLon * dLon * radiusEast * sin * Math.Cos(field.Lat * Rad) / 2);
        var east = scale * dLon * radiusEast * Math.Cos(lat * Rad);
        var turn = (field.Lon - meridian) * Rad * sin;
        return new MapPoint(field.Center.X + north * Math.Cos(turn) + east * Math.Sin(turn),
                            field.Center.Z + east * Math.Cos(turn) - north * Math.Sin(turn));
    }

    /// <summary>Gives every airfield the signs of its chart. Returns how many got some.</summary>
    public static int Attach(IReadOnlyList<TaxiAirfield> fields, IReadOnlyList<ChartAirfield> charts)
    {
        if (charts.Count == 0 || CentralMeridian(fields) is not { } meridian) return 0;

        var attached = 0;
        foreach (var field in fields.Where(f => f.IsAirdrome && (f.Lat != 0 || f.Lon != 0)))
        {
            field.Signs = (AirfieldChartBook.Find(charts, field.Name, field.Lat, field.Lon)?.Signs ?? new())
                .Select(s => new TaxiSign(s.Taxiway.Trim(), s.Runways, ToMap(s.Lat, s.Lon, field, meridian))).ToList();
            if (field.Signs.Count > 0) attached++;
        }
        return attached;
    }

    // ---------------------------------------------------------------------------------------
    // Which holding point
    // ---------------------------------------------------------------------------------------

    /// <summary>The letter of the holding point at <paramref name="end"/>, or null - and why, for the log.</summary>
    public static (string? Taxiway, string Why) HoldingPoint(TaxiAirfield field, TaxiRunway runway, MapPoint end, double declination)
    {
        if (field.Signs.Count == 0) return (null, "no chart with holding points for this airfield");
        if (field.Network is not { } network || network.SnapTo(end, OffLineMeters) is not { } from) return (null, "no taxi network at the holding point");

        var near = new List<(double Way, double Direct, string Taxiway)>();
        foreach (var sign in field.Signs)
        {
            var direct = sign.Position.DistanceTo(end);
            if (direct > 2 * ReachMeters + 20 || !StandsAt(sign, runway, field, declination)) continue;
            if (network.SnapTo(sign.Position, OffLineMeters) is not { } at || network.Route(from, at) is not { } way) continue;
            near.Add((way.Length + at.Distance, direct, sign.Taxiway));
        }

        if (near.Count == 0) return (null, "no holding point sign near the end of the route");
        near.Sort();
        var (length, straight, taxiway) = near[0];

        if (length > ReachMeters || length > 1.4 * straight + 20)
            return (null, $"nearest holding point sign {length:0} m away along the taxiways");
        if (taxiway.Length == 0)
            return (null, "the holding point sign shows no letter");

        var rivals = near.Where(s => s.Taxiway != taxiway && s.Way <= Math.Max(2 * length, length + 40)).Select(s => s.Taxiway).ToList();
        if (rivals.Count > 0)
            return (null, $"holding point {taxiway} or {(rivals[0].Length == 0 ? "one without a letter" : rivals[0])}: not certain, so not named");

        return (taxiway, $"holding point {taxiway}, sign {length:0} m from the end of the route");
    }

    /// <summary>
    /// Whether a sign is for this runway: by the designators on it, and where those match no runway
    /// DCS reports (renumbered since, or left empty by hand), by which runway is nearest.
    /// </summary>
    private static bool StandsAt(TaxiSign sign, TaxiRunway runway, TaxiAirfield field, double declination)
    {
        var written = sign.Runways.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool Named(TaxiRunway r) =>
            written.Contains(TaxiCheck.Designator(r, r.TrueHeading, declination)) ||
            written.Contains(TaxiCheck.Designator(r, r.TrueHeading + 180, declination));

        if (Named(runway)) return true;
        return !field.Runways.Any(Named) && ReferenceEquals(field.Runways.MinBy(r => FromStrip(r, sign.Position)), runway);
    }

    private static double FromStrip(TaxiRunway r, MapPoint p)
    {
        var beyond = Math.Max(0, Math.Abs(r.Along(p)) - r.Length / 2);
        return Math.Sqrt(r.Across(p) * r.Across(p) + beyond * beyond);
    }

    // ---------------------------------------------------------------------------------------
    // Saying it
    // ---------------------------------------------------------------------------------------

    private static readonly string[] Alphabet =
    {
        "Alpha", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliett", "Kilo", "Lima", "Mike",
        "November", "Oscar", "Papa", "Quebec", "Romeo", "Sierra", "Tango", "Uniform", "Victor", "Whiskey", "X-ray", "Yankee", "Zulu",
    };

    /// <summary>"A31" as "Alpha three one" - or "Alpha 31" without slow speech, like the runway designators.</summary>
    public static string Speak(string taxiway, bool slowSpeech)
    {
        var words = new List<string>();
        foreach (var c in taxiway.ToUpperInvariant())
        {
            if (c is >= 'A' and <= 'Z') words.Add(Alphabet[c - 'A']);
            else if (!char.IsAsciiDigit(c)) continue;
            else if (slowSpeech) words.Add(DcsIntelService.NumberToWords(c - '0'));
            else if (words.Count > 0 && char.IsAsciiDigit(words[^1][0])) words[^1] += c;
            else words.Add(c.ToString());
        }
        return string.Join(" ", words);
    }
}
