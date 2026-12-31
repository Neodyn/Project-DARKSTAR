using System.Text.RegularExpressions;

namespace Darkstar;

/// <summary>
/// The holding points of a map, read off the taxiway signs that stand in its scenery
/// (<see cref="SceneryFile"/>).
///
/// DCS puts signs together from tiles, one object each, and the object's name says what is on it:
/// <c>course_13_31</c> is the red runway sign at a holding point, <c>a_block</c> or <c>k_new</c> the
/// taxiway's letter (yellow on black), <c>yellow_1</c> a digit after it. Direction signs use tiles of
/// their own (<c>a_left</c>, <c>arrow_w</c>). A holding point usually has a board on either side of the
/// taxiway; the point itself is halfway between.
///
/// The Germany map does it another way: the runway in single figures (<c>course_0</c>,
/// <c>course_9</c>, <c>course_dash</c>, <c>course_l</c>), letters and digits of the taxiway as
/// <c>a_black</c>, <c>1_black</c>, yellow tiles for directions only - and every tile turned round, so
/// that the text runs against its Z axis. Which way a tile is built shows in its name alone, so
/// neither has to be chosen per map.
///
/// Checked on Al Ain, Al Minhad and Havadarya (Persian Gulf), whose holding points are known: all 19
/// found, same letter, same runway, within 2 m, and none besides. On Germany, against 503 published
/// holding points: 480 found within 8 m, 476 of them with the same letter.
/// </summary>
public static class TaxiSignReader
{
    public const string Source = "Holding points from the taxiway signs in your DCS installation";

    private static readonly Regex Letter = new("^(?:(?<black>[a-z0-9]{1,2})_(?:new|block)|yellow_(?<yellow>[a-z0-9]))$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex TurnedLetter = new("^(?<black>[a-z0-9]{1,2})_black$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CoursePart = new("^course_(?<part>[0-9lrc]|dash)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Arrow = new("^arrow_", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Runway = new(@"^\d{2}[LRC]?(?:-\d{2}[LRC]?)?$", RegexOptions.CultureInvariant);
    private static readonly Regex Course = new(@"^course_(?<a>\d{2}[lrc]?)(?:[_-](?<b>\d{2}[lrc]?))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>What a board says when it is a taxiway's name: "A", "K12", "A1B", "M13a" (its last letter is on a yellow tile), "31".</summary>
    private static readonly Regex Name = new(@"^(?:[A-Z]{1,2}(?:\d{1,2}[A-Za-z]?)?|\d{1,2})$", RegexOptions.CultureInvariant);

    /// <summary>The two boards of a holding point are never further apart than this.</summary>
    private const double WidestPair = 130;

    public static bool IsSign(string model) => 
        Course.IsMatch(model) || Letter.IsMatch(model) || TurnedLetter.IsMatch(model) || CoursePart.IsMatch(model) || Arrow.IsMatch(model);

    /// <summary>A tile with a letter or digit; <paramref name="Along"/> is the reading direction.</summary>
    private sealed record Tile(string Text, MapPoint Position, MapPoint Along);

    /// <summary>A runway sign, whole. <paramref name="Reach"/>: how far from its middle the next tile can be.</summary>
    private sealed record RunwaySign(string Runways, MapPoint Position, MapPoint Along, double Reach);

    private sealed record Board(string Taxiway, string Runways, MapPoint At, MapPoint Along);

    /// <summary>Things on the map by 10 m squares, to ask for those around a point.</summary>
    private sealed class Nearby<T>
    {
        private readonly Dictionary<(int, int), List<T>> _cells;

        public Nearby(IEnumerable<T> things, Func<T, MapPoint> at) =>
            _cells = things.GroupBy(t => Cell(at(t))).ToDictionary(g => g.Key, g => g.ToList());

        private static (int, int) Cell(MapPoint p) => ((int)Math.Floor(p.X / 10), (int)Math.Floor(p.Z / 10));

        public IEnumerable<T> Around(MapPoint p)
        {
            var (x, z) = Cell(p);
            for (var i = -1; i <= 1; i++)
                for (var j = -1; j <= 1; j++)
                    if (_cells.TryGetValue((x + i, z + j), out var here))
                        foreach (var thing in here)
                            yield return thing;
        }
    }

    private static MapPoint Back(MapPoint way) => new(-way.X, -way.Z);

    /// <summary>The holding points among these objects. Without a letter where the boards show none.</summary>
    public static List<TaxiSign> HoldingPoints(IReadOnlyList<SceneryObject> objects)
    {
        var letters = new List<Tile>();
        var parts = new List<Tile>();
        var signs = new List<RunwaySign>();
        var arrows = new List<Tile>();
        foreach (var o in Once(objects))
        {
            if (Letter.Match(o.Model) is { Success: true } letter) // a yellow tile's letter stays small
                letters.Add(new Tile(letter.Groups["black"].Success ? letter.Groups["black"].Value.ToUpperInvariant()
                                                                   : letter.Groups["yellow"].Value.ToLowerInvariant(), o.Position, o.Along));
            else if (TurnedLetter.Match(o.Model) is { Success: true } turned)
                letters.Add(new Tile(turned.Groups["black"].Value.ToUpperInvariant(), o.Position, Back(o.Along)));
            else if (Course.Match(o.Model) is { Success: true } course)
                signs.Add(new RunwaySign((course.Groups["a"].Value + (course.Groups["b"].Success ? "-" + course.Groups["b"].Value : "")).ToUpperInvariant(),
                    o.Position, o.Along, 1.9));
            else if (CoursePart.Match(o.Model) is { Success: true } part)
                parts.Add(new Tile(part.Groups["part"].Value.Equals("dash", StringComparison.OrdinalIgnoreCase) ? "-" : part.Groups["part"].Value.ToUpperInvariant(),
                    o.Position, Back(o.Along)));
            else if (Arrow.IsMatch(o.Model))
                arrows.Add(new Tile("", o.Position, o.Along));
        }
        signs.AddRange(Assembled(parts));

        var lettersNear = new Nearby<Tile>(letters, t => t.Position);
        var arrowsNear = new Nearby<Tile>(arrows, t => t.Position);
        var boards = new List<Board>();
        foreach (var sign in signs)
        {
            // An arrow beside the runway: the way there, not the place to hold.
            var toRunway = arrowsNear.Around(sign.Position).Select(a => Place(sign, a)).Any(p => p.Off < 0.6 && Math.Abs(p.Along) <= sign.Reach);
            if (toRunway) continue;
            boards.Add(new Board(TaxiwayBeside(sign, lettersNear.Around(sign.Position)), sign.Runways, sign.Position, sign.Along));
        }

        // The nearest matching boards first, each used once.
        var byRunway = boards.Select((b, i) => (Board: b, Index: i)).GroupBy(b => (b.Board.Taxiway, b.Board.Runways));
        var pairs = new List<(double Apart, int A, int B)>();
        foreach (var group in byRunway.Select(g => g.ToList()))
            for (var i = 0; i < group.Count; i++)
                for (var j = i + 1; j < group.Count; j++)
                    if (Facing(group[i].Board, group[j].Board) is { } apart)
                        pairs.Add((apart, group[i].Index, group[j].Index));

        var points = new List<TaxiSign>();
        var used = new HashSet<int>();
        foreach (var (_, a, b) in pairs.OrderBy(p => p.Apart))
        {
            if (used.Contains(a) || used.Contains(b)) continue;
            used.Add(a);
            used.Add(b);
            points.Add(new TaxiSign(boards[a].Taxiway, boards[a].Runways,
                new MapPoint((boards[a].At.X + boards[b].At.X) / 2, (boards[a].At.Z + boards[b].At.Z) / 2)));
        }
        points.AddRange(boards.Where((_, i) => !used.Contains(i)).Select(b => new TaxiSign(b.Taxiway, b.Runways, b.At)));
        return points;
    }

    /// <summary>Without tiles that stand twice in the same place, as at Templin, which would read "0099--2277".</summary>
    private static List<SceneryObject> Once(IEnumerable<SceneryObject> objects)
    {
        var kept = new List<SceneryObject>();
        foreach (var same in objects.Where(o => IsSign(o.Model)).GroupBy(o => (o.Model, X: (int)Math.Floor(o.Position.X / 100), Z: (int)Math.Floor(o.Position.Z / 100))))
        {
            var here = new List<SceneryObject>();
            foreach (var o in same)
                if (!here.Any(h => h.Position.DistanceTo(o.Position) < 0.12 && Dot(h.Along, o.Along) > 0.9)) here.Add(o);
            kept.AddRange(here);
        }
        return kept;
    }

    /// <summary>Runway signs put together from single figures. What does not read as a runway is left out.</summary>
    private static List<RunwaySign> Assembled(List<Tile> parts)
    {
        var signs = new List<RunwaySign>();
        var near = new Nearby<Tile>(parts, t => t.Position);
        var taken = new HashSet<Tile>(ReferenceEqualityComparer.Instance);
        foreach (var first in parts)
        {
            if (!taken.Add(first)) continue;
            var row = new List<Tile> { first };
            for (var k = 0; k < row.Count; k++)
                foreach (var next in near.Around(row[k].Position))
                    if (next.Position.DistanceTo(row[k].Position) < 0.75 && Dot(next.Along, row[k].Along) > 0.9 && taken.Add(next)) row.Add(next);

            row = row.OrderBy(t => Dot(t.Position, first.Along)).ToList();
            var text = string.Concat(row.Select(t => t.Text));
            if (!Runway.IsMatch(text)) continue;
            MapPoint a = row[0].Position, b = row[^1].Position;
            signs.Add(new RunwaySign(text, new MapPoint((a.X + b.X) / 2, (a.Z + b.Z) / 2), first.Along, a.DistanceTo(b) / 2 + 1));
        }
        return signs;
    }

    private static double Dot(MapPoint a, MapPoint b) => a.X * b.X + a.Z * b.Z;

    /// <summary>The distance between the two boards of one holding point, or null when they are not.</summary>
    private static double? Facing(Board a, Board b)
    {
        var apart = a.At.DistanceTo(b.At);
        if (apart is < 5 or > WidestPair || Dot(a.Along, b.Along) < 0.3) return null; // often splayed towards the pilot
        var way = new MapPoint((b.At.X - a.At.X) / apart, (b.At.Z - a.At.Z) / apart);
        return Math.Abs(Dot(way, a.Along)) > 0.5 && Math.Abs(Dot(way, b.Along)) > 0.5 ? apart : null;
    }

    /// <summary>Where a tile is, seen from a runway sign: along its text, and off that line.</summary>
    private static (double Along, double Off) Place(RunwaySign sign, Tile tile)
    {
        var way = new MapPoint(tile.Position.X - sign.Position.X, tile.Position.Z - sign.Position.Z);
        return (Dot(way, sign.Along), Math.Abs(way.X * sign.Along.Z - way.Z * sign.Along.X));
    }

    /// <summary>What the letter tiles right beside a runway sign spell, facing the same way; empty when nothing clear.</summary>
    private static string TaxiwayBeside(RunwaySign sign, IEnumerable<Tile> tiles)
    {
        var row = tiles.Where(t => Dot(t.Along, sign.Along) > 0.9).Select(t => (Place: Place(sign, t), t.Text))
            .Where(t => t.Place.Off < 0.6 && Math.Abs(t.Place.Along) < 8).Select(t => (t.Place.Along, t.Text)).ToList();
        var torn = false;

        string Side(int side)
        {
            var letters = new List<string>();
            var at = 0.0;
            foreach (var (along, letter) in row.Where(r => r.Along * side > 0).OrderBy(r => r.Along * side))
            {
                var distance = along * side;
                if (distance - at > (letters.Count == 0 ? sign.Reach : 1.2))
                {
                    // The next board - unless a number goes on after a gap: "2 .. 4" at Ramstein is 24, not 2.
                    if (letters.Count > 0 && distance - at < 3.5 && letters.All(l => char.IsDigit(l[0])) && char.IsDigit(letter[0])) torn = true;
                    break;
                }
                letters.Add(letter);
                at = distance;
            }
            if (side < 0) letters.Reverse();
            return Regex.Replace(string.Concat(letters), @"(?<=\d)O", "0"); // Ramstein's taxiway 10 is a 1 and an O
        }

        string left = Side(-1), right = Side(1);
        var text = right.Length == 0 || left == right ? left : left.Length == 0 ? right : "";
        return !torn && Name.IsMatch(text) ? text.ToUpperInvariant() : "";
    }

    // ---------------------------------------------------------------------------------------
    // A whole map
    // ---------------------------------------------------------------------------------------

    /// <summary>A map installed on this machine that has a scenery file.</summary>
    public sealed record InstalledMap(string Theatre, string Title, string Folder, string Scenery);

    public static List<InstalledMap> Installed(string dcsFolder)
    {
        var maps = new List<InstalledMap>();
        var root = Path.Combine(dcsFolder, "Mods", "terrains");
        if (!Directory.Exists(root)) return maps;
        foreach (var folder in Directory.GetDirectories(root))
        {
            try
            {
                var scenes = Path.Combine(folder, "Scenes");
                var scenery = Directory.Exists(scenes)
                    ? Directory.GetFiles(scenes, "*.scn5").Select(f => new FileInfo(f)).OrderByDescending(f => f.Length).FirstOrDefault()
                    : null;
                if (scenery == null) continue;

                // The folder's name or the one entry.lua gives, whichever the charts know: "Sinai" is SinaiMap.
                var entry = Path.Combine(folder, "entry.lua");
                var declared = File.Exists(entry)
                    ? Regex.Match(File.ReadAllText(entry), @"(?:self_ID|\['id'\])\s*=\s*""(?<id>[^""]+)""").Groups["id"].Value
                    : "";
                var name = Path.GetFileName(folder);
                var known = new[] { declared, name, name + "Map" }.Where(n => n.Length > 0).Select(n => AirfieldChartBook.BuiltIn.Map(n)).FirstOrDefault(m => m != null);
                var theatre = known?.Theatre ?? AirfieldChartBook.TheatreKey(name);
                maps.Add(new InstalledMap(theatre, known?.Title ?? Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " "), folder, scenery.FullName));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return maps.OrderBy(m => m.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The airfields of an installed map with the holding points its signs give, for
    /// <see cref="AirfieldChartBook.Import"/>: those that got any, and those that had some and have none
    /// in DCS now. Null with the reason when the map cannot be read or has no signs this reader knows.
    /// </summary>
    public static (ChartMap? Map, string? Problem) ReadMap(InstalledMap map, AirfieldChartBook own,
        IProgress<double>? progress = null, CancellationToken token = default)
    {
        if (MapProjection.Of(map.Folder, map.Theatre) is not { } projection)
            return (null, "its projection is not known and Beacons.lua does not give it");
        List<TaxiSign> points;
        try
        {
            points = HoldingPoints(SceneryFile.Read(map.Scenery, IsSign, progress, token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return (null, $"its scenery file could not be read ({ex.Message})");
        }
        if (points.Count == 0) return (null, "no holding point signs recognised: this map names them differently, or has none");

        var known = own.Merged(map.Theatre);
        return (new ChartMap
        {
            Theatre = map.Theatre,
            Title = map.Title,
            Source = Source,
            Airfields = Assign(points, known, Unknown(map.Folder, known, projection), projection),
        }, null);
    }

    /// <summary>
    /// Gives each holding point to the nearest airfield. What DCS shows now replaces what was known: an
    /// airfield whose signs are gone after a patch loses its holding points.
    /// </summary>
    internal static List<ChartAirfield> Assign(IEnumerable<TaxiSign> points, IReadOnlyList<ChartAirfield> known,
        IReadOnlyList<ChartAirfield> unknown, MapProjection projection)
    {
        const double furthest = 6000;
        var fields = known.Concat(unknown).Select(f => (Field: f, At: projection.ToMap(f.Lat, f.Lon))).ToList();
        var result = new List<ChartAirfield>();
        if (fields.Count == 0) return result;

        foreach (var group in points.GroupBy(p => fields.MinBy(f => f.At.DistanceTo(p.Position))))
        {
            var here = group.Where(p => p.Position.DistanceTo(group.Key.At) < furthest).ToList();
            if (here.Count == 0) continue;

            var field = group.Key.Field.Copy();
            field.Signs = here.Select(p =>
            {
                var (lat, lon) = projection.ToGeo(p.Position);
                return new ChartSign { Taxiway = p.Taxiway, Runways = p.Runways, Lat = lat, Lon = lon };
            }).OrderBy(s => s.Taxiway.Length).ThenBy(s => s.Taxiway, StringComparer.Ordinal).ThenBy(s => s.Lat).ToList();
            result.Add(field);
        }

        foreach (var field in known.Where(k => k.Signs.Count > 0 && result.All(r => r.Name != k.Name)).Select(k => k.Copy()).ToList())
        {
            field.Signs.Clear();
            result.Add(field);
        }
        return result;
    }

    /// <summary>Airfields not known yet, from the map's taxi networks: a name and a place are enough here.</summary>
    private static List<ChartAirfield> Unknown(string terrainFolder, IReadOnlyList<ChartAirfield> known, MapProjection projection)
    {
        var folder = Path.Combine(terrainFolder, "AirfieldsTaxiways");
        if (!Directory.Exists(folder)) return new();
        var found = new List<ChartAirfield>();
        foreach (var network in TaxiData.ReadFolder(folder).Networks.Where(n => n.Nodes.Count > 0))
        {
            var (lat, lon) = projection.ToGeo(new MapPoint(network.Nodes.Average(n => n.X), network.Nodes.Average(n => n.Z)));
            if (known.Any(k => DcsIntelService.DistanceNm(lat, lon, k.Lat, k.Lon) < 2)) continue;
            found.Add(new ChartAirfield { Name = Path.GetFileNameWithoutExtension(network.Source).Replace('_', ' '), Lat = lat, Lon = lon });
        }
        return found;
    }
}
