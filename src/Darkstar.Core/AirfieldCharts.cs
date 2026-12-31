using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Darkstar;

/// <summary>A holding point sign: which taxiway, short of which runway, where.</summary>
public sealed class ChartSign
{
    /// <summary>The letter on the sign: "A", "K1", "31". Empty when the sign in DCS shows none.</summary>
    public string Taxiway { get; set; } = "";

    /// <summary>The runway it stands at, both ends as on the sign: "15-33". Empty when not known.</summary>
    public string Runways { get; set; } = "";

    public double Lat { get; set; }
    public double Lon { get; set; }

    public ChartSign Copy() => (ChartSign)MemberwiseClone();
}

/// <summary>What a chart knows about one airfield and a running mission does not say.</summary>
public sealed class ChartAirfield
{
    /// <summary>As DCS names it.</summary>
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public double Lat { get; set; }
    public double Lon { get; set; }

    /// <summary>The tower's frequencies in DCS, or null.</summary>
    public double? TowerVhfMhz { get; set; }
    public double? TowerUhfMhz { get; set; }

    /// <summary>Changed or added by hand: reading the map again leaves it alone.</summary>
    public bool Edited { get; set; }

    public List<ChartSign> Signs { get; set; } = new();

    public ChartAirfield Copy()
    {
        var copy = (ChartAirfield)MemberwiseClone();
        copy.Signs = Signs.Select(s => s.Copy()).ToList();
        return copy;
    }

    /// <summary>The same content, whoever wrote it.</summary>
    public bool SameAs(ChartAirfield other) =>
        Name == other.Name && Code == other.Code && Near(Lat, other.Lat) && Near(Lon, other.Lon) &&
        TowerVhfMhz == other.TowerVhfMhz && TowerUhfMhz == other.TowerUhfMhz && Signs.Count == other.Signs.Count &&
        Signs.Zip(other.Signs).All(p => p.First.Taxiway == p.Second.Taxiway && p.First.Runways == p.Second.Runways &&
                                        Near(p.First.Lat, p.Second.Lat) && Near(p.First.Lon, p.Second.Lon));

    private static bool Near(double a, double b) => Math.Abs(a - b) < 2e-6; // about 20 cm
}

/// <summary>The airfields of one DCS map.</summary>
public sealed class ChartMap
{
    /// <summary>DCS's own name for the map, as a mission reports it: "PersianGulf", "GermanyCW".</summary>
    public string Theatre { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>Where the data is from - shown in the editor, and what the licence asks for.</summary>
    public string Source { get; set; } = "";

    public List<ChartAirfield> Airfields { get; set; } = new();
}

/// <summary>
/// Holding point letters and tower frequencies, which DCS-gRPC does not report. Two layers:
/// what is built in and
/// <c>airfield-charts.json</c> next to config.json, which holds only what differs from it - maps read
/// from this machine's DCS (<see cref="TaxiSignReader"/>) and airfields changed by hand. An airfield there replaces the built-in one of the same
/// name, so an update of Darkstar brings better data without touching anybody's own work.
/// </summary>
public sealed class AirfieldChartBook
{
    public const string FileName = "airfield-charts.json";
    public const int CurrentFormat = 1;

    public int Format { get; set; } = CurrentFormat;
    public List<ChartMap> Maps { get; set; } = new();

    /// <summary>The folder of config.json; set at startup by the bot and by the config editor.</summary>
    public static string Folder { get; set; } = AppContext.BaseDirectory;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static readonly Lazy<AirfieldChartBook> Shipped = new(() =>
    {
        using var stream = typeof(AirfieldChartBook).Assembly.GetManifestResourceStream("Darkstar.airfield-charts.json");
        return stream == null ? new AirfieldChartBook() : JsonSerializer.Deserialize<AirfieldChartBook>(stream, Json) ?? new AirfieldChartBook();
    });

    /// <summary>What ships with Darkstar. Read only.</summary>
    public static AirfieldChartBook BuiltIn => Shipped.Value;

    /// <summary>The user's own layer. A missing file is an empty one; a broken file is too, with the reason.</summary>
    public static AirfieldChartBook LoadOwn(out string? problem, string? folder = null)
    {
        problem = null;
        var path = Path.Combine(folder ?? Folder, FileName);
        if (!File.Exists(path)) return new AirfieldChartBook();
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            problem = $"{FileName} could not be read ({ex.Message}).";
            return new AirfieldChartBook();
        }
    }

    public static AirfieldChartBook Parse(string text)
    {
        var book = JsonSerializer.Deserialize<AirfieldChartBook>(text, Json) ?? new AirfieldChartBook();
        book.Maps ??= new();
        foreach (var map in book.Maps)
        {
            map.Airfields ??= new();
            foreach (var field in map.Airfields) field.Signs ??= new();
        }
        return book;
    }

    /// <summary>Written beside the old file and moved over it: a crash never leaves half a file.</summary>
    public void Save(string? folder = null)
    {
        Maps.RemoveAll(m => m.Airfields.Count == 0);
        var path = Path.Combine(folder ?? Folder, FileName);
        var part = path + ".part";
        File.WriteAllText(part, JsonSerializer.Serialize(this, Json));
        File.Move(part, path, overwrite: true);
    }

    /// <summary>One spelling per map: its folder says GermanyColdWar, a mission GermanyCW.</summary>
    public static string TheatreKey(string? theatre)
    {
        var key = new string((theatre ?? "").Where(char.IsLetterOrDigit).ToArray());
        return key.Equals("GermanyColdWar", StringComparison.OrdinalIgnoreCase) ? "GermanyCW" : key;
    }

    public ChartMap? Map(string? theatre)
    {
        var key = TheatreKey(theatre);
        return Maps.FirstOrDefault(m => TheatreKey(m.Theatre).Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    public static string NameKey(string? name) =>
        new string((name ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    public ChartAirfield? Airfield(string? theatre, string name) =>
        Map(theatre)?.Airfields.FirstOrDefault(a => NameKey(a.Name) == NameKey(name));

    /// <summary>Both layers of one map, the own one on top, by name.</summary>
    public List<ChartAirfield> Merged(string? theatre)
    {
        var own = Map(theatre)?.Airfields ?? new List<ChartAirfield>();
        var names = own.Select(a => NameKey(a.Name)).ToHashSet();
        return own.Concat((BuiltIn.Map(theatre)?.Airfields ?? new()).Where(a => !names.Contains(NameKey(a.Name))))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Every map either layer knows.</summary>
    public List<ChartMap> AllMaps() =>
        BuiltIn.Maps.Concat(Maps)
            .GroupBy(m => TheatreKey(m.Theatre), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Puts an airfield into this layer, replacing the one of that name.</summary>
    public void Put(ChartMap map, ChartAirfield field)
    {
        var own = Map(map.Theatre);
        if (own == null)
            Maps.Add(own = new ChartMap { Theatre = TheatreKey(map.Theatre), Title = map.Title, Source = map.Source });
        own.Airfields.RemoveAll(a => NameKey(a.Name) == NameKey(field.Name));
        own.Airfields.Add(field);
    }

    public bool Remove(string? theatre, string name) =>
        Map(theatre)?.Airfields.RemoveAll(a => NameKey(a.Name) == NameKey(name)) > 0;

    /// <summary>
    /// Takes over a map that was read from DCS. Airfields changed by hand stay as they are; what says
    /// the same as the built-in data is not stored a second time.
    /// </summary>
    public (int Taken, int Kept, int Unchanged) Import(ChartMap read)
    {
        int taken = 0, kept = 0, unchanged = 0;
        foreach (var field in read.Airfields)
        {
            if (Airfield(read.Theatre, field.Name) is { Edited: true })
            {
                kept++;
            }
            else if (BuiltIn.Airfield(read.Theatre, field.Name) is { } shipped && shipped.SameAs(field))
            {
                Remove(read.Theatre, field.Name);
                unchanged++;
            }
            else
            {
                Put(read, field);
                taken++;
            }
        }
        if (Map(read.Theatre) is { } own && read.Source.Length > 0) (own.Title, own.Source) = (read.Title, read.Source);
        return (taken, kept, unchanged);
    }

    /// <summary>
    /// The chart of an airfield a mission reports: by name when it is also in the right place, else
    /// the nearest within 3 km - names differ between DCS versions, places do not.
    /// </summary>
    public static ChartAirfield? Find(IReadOnlyList<ChartAirfield> charts, string name, double lat, double lon)
    {
        double Km(ChartAirfield c) => DcsIntelService.DistanceNm(lat, lon, c.Lat, c.Lon) * 1.852;
        return charts.FirstOrDefault(c => NameKey(c.Name) == NameKey(name) && Km(c) < 10)
               ?? charts.Where(c => Km(c) < 3).OrderBy(Km).FirstOrDefault();
    }
}

/// <summary>
/// A position as people write it: decimal degrees ("24.4497, 54.5131") or degrees with minutes and
/// seconds and hemisphere letters ("N24°26.981 E054°30.784", "24 26 58 N 54 30 47 E").
/// </summary>
public static class GeoText
{
    public static string Format(double lat, double lon)
    {
        static string One(double value, char plus, char minus, int digits)
        {
            var a = Math.Round(Math.Abs(value) * 60_000) / 60_000;
            var degrees = (int)(a + 1e-9);
            var minutes = Math.Max(0, (a - degrees) * 60);
            return string.Create(CultureInfo.InvariantCulture, $"{(value < 0 ? minus : plus)}{degrees.ToString(new string('0', digits), CultureInfo.InvariantCulture)}°{minutes:00.000}");
        }
        return $"{One(lat, 'N', 'S', 2)} {One(lon, 'E', 'W', 3)}";
    }

    public static bool TryParse(string? text, out double lat, out double lon)
    {
        lat = lon = 0;
        var t = (text ?? "").Trim().ToUpperInvariant();

        var plain = Regex.Match(t, @"^([+-]?\d{1,2}(?:\.\d+)?)\s*[,; ]\s*([+-]?\d{1,3}(?:\.\d+)?)$");
        if (plain.Success)
        {
            lat = double.Parse(plain.Groups[1].Value, CultureInfo.InvariantCulture);
            lon = double.Parse(plain.Groups[2].Value, CultureInfo.InvariantCulture);
            return Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180;
        }

        // The two halves, each with its letter in front or behind.
        const string half = @"(\d{1,3})\D+(\d{1,2}(?:\.\d+)?)(?:\D+(\d{1,2}(?:\.\d+)?))?\D*?";
        var m = Regex.Match(t, $@"^([NS])\s*{half}\s*[,;]?\s*([EW])\s*{half}$");
        if (m.Success)
            return Read(m, 2, m.Groups[1].Value, 6, m.Groups[5].Value, out lat, out lon);

        m = Regex.Match(t, $@"^{half}([NS])\s*[,;]?\s*{half}([EW])$");
        return m.Success && Read(m, 1, m.Groups[4].Value, 5, m.Groups[8].Value, out lat, out lon);
    }

    private static bool Read(Match m, int latAt, string ns, int lonAt, string ew, out double lat, out double lon)
    {
        double Value(int at)
        {
            double Part(int i) => m.Groups[i].Success ? double.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
            return Part(at + 1) >= 60 || Part(at + 2) >= 60 ? double.NaN : Part(at) + Part(at + 1) / 60 + Part(at + 2) / 3600;
        }
        lat = Value(latAt) * (ns == "S" ? -1 : 1);
        lon = Value(lonAt) * (ew == "W" ? -1 : 1);
        return Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180; // false for NaN too
    }
}
