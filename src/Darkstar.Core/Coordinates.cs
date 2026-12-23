using System.Globalization;
using System.Text;

namespace Darkstar;

/// <summary>How coordinates are given: the way the aircraft's navigation system wants them typed in.</summary>
public enum CoordinateFormat
{
    /// <summary>Degrees, minutes, seconds: N 42°10'31" E 041°52'18".</summary>
    Dms,

    /// <summary>Degrees and decimal minutes: N 42°10.512' E 041°52.304' (F-16, F/A-18, most jets).</summary>
    Ddm,

    /// <summary>Military grid: 37T GG 16618 09774 (A-10C, AH-64D, ground forces).</summary>
    Mgrs,
}

/// <summary>
/// Latitude and longitude as a pilot reads and hears them - text for the screen and the map mark,
/// words for the radio - in the three formats DCS's aircraft use. WGS84 throughout, which is what
/// DCS-gRPC's positions are.
///
/// The MGRS conversion is the standard one (transverse Mercator in Krüger's series, the Norway and
/// Svalbard zone exceptions, letters truncated, not rounded); checked against a reference
/// implementation to the metre.
/// </summary>
public static class Coordinates
{
    private const double A = 6378137.0;                // WGS84
    private const double Flattening = 1 / 298.257223563;
    private const double K0 = 0.9996;

    private const string Bands = "CDEFGHJKLMNPQRSTUVWX";
    private static readonly string[] ColumnSets = { "ABCDEFGH", "JKLMNPQR", "STUVWXYZ" };
    private const string Rows = "ABCDEFGHJKLMNPQRSTUV";

    private static readonly string[] Phonetic =
    {
        "alpha", "bravo", "charlie", "delta", "echo", "foxtrot", "golf", "hotel", "india", "juliett", "kilo", "lima",
        "mike", "november", "oscar", "papa", "quebec", "romeo", "sierra", "tango", "uniform", "victor", "whiskey",
        "x-ray", "yankee", "zulu",
    };

    /// <summary>"dms", "ddm", "mgrs" (any case) - or null for anything else.</summary>
    public static CoordinateFormat? ParseFormat(string? text) => text?.Trim().ToUpperInvariant() switch
    {
        "DMS" => CoordinateFormat.Dms,
        "DDM" => CoordinateFormat.Ddm,
        "MGRS" => CoordinateFormat.Mgrs,
        _ => null,
    };

    /// <summary>For the screen and the map mark.</summary>
    public static string Text(double lat, double lon, CoordinateFormat format) => format switch
    {
        CoordinateFormat.Mgrs => Mgrs(lat, lon),
        CoordinateFormat.Dms => $"{Dms(lat, true)} {Dms(lon, false)}",
        _ => $"{Ddm(lat, true)} {Ddm(lon, false)}",
    };

    /// <summary>For the radio: every figure on its own, as a coordinate is read back.</summary>
    public static string Speech(double lat, double lon, CoordinateFormat format)
    {
        if (format == CoordinateFormat.Mgrs)
        {
            var (zone, band, square, easting, northing) = MgrsParts(lat, lon);
            return $"{Figures(zone.ToString("00", CultureInfo.InvariantCulture).TrimStart('0'))} {Letter(band)}, " +
                   $"{Letter(square[0])} {Letter(square[1])}, {Figures(easting)}, {Figures(northing)}";
        }

        string Part(double value, bool latitude)
        {
            var hemisphere = latitude ? (value >= 0 ? "north" : "south") : (value >= 0 ? "east" : "west");
            var (degrees, minutes, rest) = format == CoordinateFormat.Dms ? DmsParts(value) : DdmParts(value);
            var degreeText = degrees.ToString(latitude ? "00" : "000", CultureInfo.InvariantCulture);
            return format == CoordinateFormat.Dms
                ? $"{hemisphere} {Figures(degreeText)}, {Figures(minutes.ToString("00", CultureInfo.InvariantCulture))}, {Figures(rest)}"
                : $"{hemisphere} {Figures(degreeText)}, {Figures(minutes.ToString("00", CultureInfo.InvariantCulture))} decimal {Figures(rest)}";
        }

        return $"{Part(lat, true)}, {Part(lon, false)}";
    }

    /// <summary>37T GG 16618 09774 - five figures each, the one-metre square.</summary>
    public static string Mgrs(double lat, double lon)
    {
        var (zone, band, square, easting, northing) = MgrsParts(lat, lon);
        return $"{zone:00}{band} {square} {easting} {northing}";
    }

    internal static (int Zone, char Band, string Square, string Easting, string Northing) MgrsParts(double lat, double lon)
    {
        lat = Math.Clamp(lat, -80, 84);
        var (zone, easting, northing) = Utm(lat, lon);

        var band = Bands[Math.Min(Bands.Length - 1, (int)Math.Floor((lat + 80) / 8))];
        var column = ColumnSets[(zone - 1) % 3][Math.Clamp((int)Math.Floor(easting / 100_000) - 1, 0, 7)];
        var row = (int)Math.Floor(northing / 100_000) % 20;
        if (zone % 2 == 0) row = (row + 5) % 20;

        var e = (int)Math.Floor(easting % 100_000);
        var n = (int)Math.Floor(northing % 100_000);
        return (zone, band, $"{column}{Rows[row]}", e.ToString("00000", CultureInfo.InvariantCulture),
            n.ToString("00000", CultureInfo.InvariantCulture));
    }

    /// <summary>The UTM zone with the two exceptions MGRS keeps: south-west Norway and Svalbard.</summary>
    internal static int ZoneOf(double lat, double lon)
    {
        var zone = Math.Min(60, (int)Math.Floor((lon + 180) / 6) + 1);
        if (lat is >= 56 and < 64 && lon is >= 3 and < 12) zone = 32;
        if (lat is >= 72 and < 84)
        {
            zone = lon switch
            {
                >= 0 and < 9 => 31,
                >= 9 and < 21 => 33,
                >= 21 and < 33 => 35,
                >= 33 and < 42 => 37,
                _ => zone,
            };
        }
        return zone;
    }

    /// <summary>Easting and northing in metres (northing with the 10 000 km false northing south of the equator).</summary>
    internal static (int Zone, double Easting, double Northing) Utm(double lat, double lon)
    {
        var zone = ZoneOf(lat, lon);
        var centralMeridian = (zone - 1) * 6 - 180 + 3;

        var n = Flattening / (2 - Flattening);
        var a = A / (1 + n) * (1 + n * n / 4 + Math.Pow(n, 4) / 64);
        double[] alpha =
        {
            n / 2 - 2 * n * n / 3 + 5 * Math.Pow(n, 3) / 16,
            13 * n * n / 48 - 3 * Math.Pow(n, 3) / 5,
            61 * Math.Pow(n, 3) / 240,
        };

        var phi = lat * Math.PI / 180;
        var lambda = (lon - centralMeridian) * Math.PI / 180;
        var c = 2 * Math.Sqrt(n) / (1 + n);
        var sin = Math.Sin(phi);
        var t = Math.Sinh(Math.Atanh(sin) - c * Math.Atanh(c * sin));
        var xi = Math.Atan2(t, Math.Cos(lambda));
        var eta = Math.Atanh(Math.Sin(lambda) / Math.Sqrt(1 + t * t));

        double e = eta, nn = xi;
        for (var j = 1; j <= 3; j++)
        {
            e += alpha[j - 1] * Math.Cos(2 * j * xi) * Math.Sinh(2 * j * eta);
            nn += alpha[j - 1] * Math.Sin(2 * j * xi) * Math.Cosh(2 * j * eta);
        }

        var easting = 500_000 + K0 * a * e;
        var northing = K0 * a * nn + (lat < 0 ? 10_000_000 : 0);
        return (zone, easting, northing);
    }

    private static string Ddm(double value, bool latitude)
    {
        var (degrees, minutes, thousandths) = DdmParts(value);
        var hemisphere = latitude ? (value >= 0 ? 'N' : 'S') : (value >= 0 ? 'E' : 'W');
        return string.Create(CultureInfo.InvariantCulture,
            $"{hemisphere} {degrees.ToString(latitude ? "00" : "000", CultureInfo.InvariantCulture)}°{minutes:00}.{thousandths}'");
    }

    private static string Dms(double value, bool latitude)
    {
        var (degrees, minutes, seconds) = DmsParts(value);
        var hemisphere = latitude ? (value >= 0 ? 'N' : 'S') : (value >= 0 ? 'E' : 'W');
        return string.Create(CultureInfo.InvariantCulture,
            $"{hemisphere} {degrees.ToString(latitude ? "00" : "000", CultureInfo.InvariantCulture)}°{minutes:00}'{seconds}\"");
    }

    /// <summary>Degrees, whole minutes, and the thousandths of a minute as three figures - rounded, with the carry.</summary>
    internal static (int Degrees, int Minutes, string Thousandths) DdmParts(double value)
    {
        var totalThousandths = (long)Math.Round(Math.Abs(value) * 60_000, MidpointRounding.AwayFromZero);
        var degrees = (int)(totalThousandths / 60_000);
        var rest = totalThousandths % 60_000;
        return (degrees, (int)(rest / 1000), (rest % 1000).ToString("000", CultureInfo.InvariantCulture));
    }

    /// <summary>Degrees, minutes and whole seconds as two figures - rounded, with the carry.</summary>
    internal static (int Degrees, int Minutes, string Seconds) DmsParts(double value)
    {
        var totalSeconds = (long)Math.Round(Math.Abs(value) * 3600, MidpointRounding.AwayFromZero);
        var degrees = (int)(totalSeconds / 3600);
        var rest = totalSeconds % 3600;
        return (degrees, (int)(rest / 60), (rest % 60).ToString("00", CultureInfo.InvariantCulture));
    }

    /// <summary>"0974" -> "zero niner seven four".</summary>
    internal static string Figures(string digits)
    {
        var words = new StringBuilder();
        foreach (var ch in digits)
        {
            if (!char.IsDigit(ch)) continue;
            if (words.Length > 0) words.Append(' ');
            words.Append(DcsIntelService.SpeakDigit(ch - '0'));
        }
        return words.ToString();
    }

    private static string Letter(char letter) =>
        char.IsLetter(letter) ? Phonetic[char.ToUpperInvariant(letter) - 'A'] : letter.ToString();
}
