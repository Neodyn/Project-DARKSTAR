using System.Globalization;
using System.Text.RegularExpressions;

namespace Darkstar;

/// <summary>
/// Between DCS's map coordinates and latitude and longitude, without a running mission. Every DCS map
/// is a transverse Mercator projection (WGS84, scale 0.9996) with its own meridian and origin.
/// <paramref name="East"/> and <paramref name="North"/> are what is added to the projected metres.
/// </summary>
public sealed record MapProjection(double Meridian, double East, double North)
{
    /// <summary>
    /// The maps known today, for a terrain whose Beacons.lua cannot be read. The numbers are DCS's
    /// own, as pydcs and dcs-terrain list them.
    /// </summary>
    private static readonly Dictionary<string, MapProjection> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Afghanistan"] = new(63, -300150, -3759657),
        ["Caucasus"] = new(33, -99517, -4998115),
        ["Falklands"] = new(-57, 147640, 5815417),
        ["GermanyCW"] = new(21, 35427.62, -6061633.128),
        ["Kola"] = new(21, -62702, -7543625),
        ["MarianaIslands"] = new(147, 238418, -1491840),
        ["MarianaIslandsWWII"] = new(147, 238418, -1491840),
        ["Nevada"] = new(-117, -193996.81, -4410028.064),
        ["Normandy"] = new(-3, -195526, -5484813),
        ["PersianGulf"] = new(57, 75756, -2894933),
        ["SinaiMap"] = new(33, 169222, -3325313),
        ["Syria"] = new(39, 282801, -3879866),
        ["TheChannel"] = new(3, 99376, -5636889),
    };

    // The Krueger series to the third order: millimetres over the width of a DCS map.
    private const double N1 = 0.0016792203863837; // third flattening of WGS84
    private const double Scale = 0.9996 * 6378137 / (1 + N1) * (1 + N1 * N1 / 4 + N1 * N1 * N1 * N1 / 64);
    private static readonly double[] Series =
    {
        N1 / 2 - 2.0 / 3 * N1 * N1 + 5.0 / 16 * N1 * N1 * N1,
        13.0 / 48 * N1 * N1 - 3.0 / 5 * N1 * N1 * N1,
        61.0 / 240 * N1 * N1 * N1,
    };

    public MapPoint ToMap(double lat, double lon)
    {
        double p = lat * Math.PI / 180, l = (lon - Meridian) * Math.PI / 180, c = 2 * Math.Sqrt(N1) / (1 + N1);
        var t = Math.Sinh(Math.Atanh(Math.Sin(p)) - c * Math.Atanh(c * Math.Sin(p)));
        double x = Math.Atan2(t, Math.Cos(l)), y = Math.Atanh(Math.Sin(l) / Math.Sqrt(1 + t * t));
        double north = x, east = y;
        for (var j = 0; j < 3; j++)
        {
            north += Series[j] * Math.Sin(2 * (j + 1) * x) * Math.Cosh(2 * (j + 1) * y);
            east += Series[j] * Math.Cos(2 * (j + 1) * x) * Math.Sinh(2 * (j + 1) * y);
        }
        return new MapPoint(North + Scale * north, East + Scale * east);
    }

    /// <summary>The way back, by correcting a guess until it lands on the point.</summary>
    public (double Lat, double Lon) ToGeo(MapPoint point)
    {
        double lat = Math.Clamp((point.X - North) / 111_000, -85, 85), lon = Meridian;
        for (var i = 0; i < 40; i++)
        {
            var at = ToMap(lat, lon);
            double north = point.X - at.X, east = point.Z - at.Z;
            if (Math.Abs(north) + Math.Abs(east) < 0.001) break;
            // Map north is turned against true north by the convergence; without it, far from the
            // meridian and close to the pole, the steps would circle the point.
            var turn = (lon - Meridian) * Math.PI / 180 * Math.Sin(lat * Math.PI / 180);
            lat = Math.Clamp(lat + (north * Math.Cos(turn) - east * Math.Sin(turn)) / 111_000, -85, 85);
            lon += (north * Math.Sin(turn) + east * Math.Cos(turn)) / (111_300 * Math.Cos(lat * Math.PI / 180));
        }
        return (Math.Round(lat, 7), Math.Round(lon, 7));
    }

    /// <summary>
    /// The projection of an installed map: from its Beacons.lua, where every beacon stands in both
    /// kinds of coordinates - so a map that comes out next year works too - else from the list.
    /// </summary>
    public static MapProjection? Of(string terrainFolder, string theatre)
    {
        try
        {
            var beacons = Path.Combine(terrainFolder, "Beacons.lua");
            if (File.Exists(beacons) && FromBeacons(File.ReadAllText(beacons)) is { } fitted) return fitted;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Known.GetValueOrDefault(AirfieldChartBook.TheatreKey(theatre));
    }

    private static readonly Regex BeaconPlace = new(
        @"\bposition\s*=\s*\{\s*(?<x>-?[\d.]+)\s*,\s*-?[\d.]+\s*,\s*(?<z>-?[\d.]+)\s*,?\s*\}(?:(?!\bposition\s*=)[\s\S])*?" +
        @"\bpositionGeo\s*=\s*\{\s*latitude\s*=\s*(?<lat>-?[\d.]+)\s*[,;]\s*longitude\s*=\s*(?<lon>-?[\d.]+)",
        RegexOptions.CultureInvariant);

    internal static MapProjection? FromBeacons(string lua)
    {
        static double D(Match m, string name) => double.TryParse(m.Groups[name].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;

        var pairs = BeaconPlace.Matches(lua).Select(m => (X: D(m, "x"), Z: D(m, "z"), Lat: D(m, "lat"), Lon: D(m, "lon")))
            .Where(p => !double.IsNaN(p.X + p.Z + p.Lat + p.Lon) && Math.Abs(p.Lat) < 85 && Math.Abs(p.Lon) <= 180).Distinct().ToList();
        if (pairs.Count < 4) return null;

        MapProjection? best = null;
        var least = double.MaxValue;
        var middle = Math.Round(pairs.Average(p => p.Lon));
        for (var meridian = middle - 25; meridian <= middle + 25; meridian++)
        {
            var bare = new MapProjection(meridian, 0, 0);
            var off = pairs.Select(p => { var q = bare.ToMap(p.Lat, p.Lon); return (North: p.X - q.X, East: p.Z - q.Z); }).ToList();
            double north = Middle(off.Select(o => o.North)), east = Middle(off.Select(o => o.East));
            var miss = Middle(off.Select(o => Math.Abs(o.North - north) + Math.Abs(o.East - east)));
            if (miss < least) (least, best) = (miss, new MapProjection(meridian, east, north));
        }
        return least < 2 ? best : null; // the wrong meridian misses by hundreds of metres

        static double Middle(IEnumerable<double> values)
        {
            var sorted = values.OrderBy(v => v).ToList();
            return sorted[sorted.Count / 2];
        }
    }
}
