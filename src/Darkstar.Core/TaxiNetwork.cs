namespace Darkstar;

/// <summary>A point on the DCS map: x north, z east, in metres - the frame DCS, its .rn4 files and Eval all use.</summary>
public readonly record struct MapPoint(double X, double Z)
{
    public double DistanceTo(MapPoint other) => Math.Sqrt((X - other.X) * (X - other.X) + (Z - other.Z) * (Z - other.Z));

    /// <summary>True heading from here to <paramref name="other"/>, 0-360 (x is north, z is east).</summary>
    public double BearingTo(MapPoint other)
    {
        var degrees = Math.Atan2(other.Z - Z, other.X - X) * 180.0 / Math.PI;
        return degrees < 0 ? degrees + 360 : degrees;
    }

    /// <summary>Distance from this point to the segment a-b.</summary>
    public double DistanceToSegment(MapPoint a, MapPoint b) => DistanceTo(ClosestOnSegment(a, b, out _));

    /// <summary>The point of segment a-b nearest to this one; <paramref name="t"/> is how far along (0-1).</summary>
    public MapPoint ClosestOnSegment(MapPoint a, MapPoint b, out double t)
    {
        double dx = b.X - a.X, dz = b.Z - a.Z, lengthSquared = dx * dx + dz * dz;
        t = lengthSquared < 1e-9 ? 0 : Math.Clamp(((X - a.X) * dx + (Z - a.Z) * dz) / lengthSquared, 0, 1);
        return new MapPoint(a.X + t * dx, a.Z + t * dz);
    }
}

/// <summary>
/// One airfield's taxi network, as DCS itself has it: nodes and the taxiway lines between them.
///
/// WHERE IT COMES FROM: every terrain ships one file per airfield,
/// <c>Mods\terrains\&lt;map&gt;\AirfieldsTaxiways\*.rn4</c>, which DCS uses to taxi AI aircraft. It is
/// read here at runtime from the server's own DCS installation and never copied anywhere - the data
/// belongs to Eagle Dynamics and stays on the machine it came with.
///
/// THE FORMAT IS NOT DOCUMENTED. What this reader knows of it comes from DCS-ATC
/// (github.com/Iceman1991/DCS-ATC-Release, GPL-3.0, Rollnetz.cs), whose author worked it out; the
/// layout and the guards against its quirks below follow that work. Nodes are stored as 4x4
/// matrices whose last row is the position, the edges before them as polylines with a small header.
/// The reader looks for those patterns rather than walking a known structure, so a file it cannot
/// make sense of comes out as "no network" - never as an exception, and never as a wrong network
/// as far as the guards can tell. A DCS update that changes the format shows up in
/// <c>Darkstar.exe --taxi-check</c> first.
///
/// What it does NOT contain: taxiway names. "Via Alpha, Bravo" needs data somebody types in; this
/// network gives the way, not the words.
/// </summary>
public sealed class TaxiNetwork
{
    /// <summary>
    /// One taxiway line between two nodes: <see cref="A"/> is the node at the line's first point,
    /// <see cref="B"/> the one at its last - both always exactly on it.
    /// </summary>
    public sealed record Edge(int A, int B, MapPoint[] Line, double Length);

    /// <summary>A line as the file stores it: the two node numbers of its header and its points.</summary>
    public sealed record RawEdge(int A, int B, MapPoint[] Line)
    {
        /// <summary>Where its point array starts in the file, for the check report.</summary>
        public int Offset { get; init; }
    }

    /// <summary>A line that was dropped, with what was wrong - for the check report.</summary>
    public sealed record DroppedLine(int Offset, int HeaderA, int HeaderB, MapPoint[] Line, double HeaderDistance,
        double Length, double StartToNearestNode, double EndToNearestNode);

    /// <summary>
    /// What the reader passed over: stretches of the file between two lines (or two nodes) other than
    /// the usual padding, and point arrays too long for the reader. Where a connection is missing,
    /// these say whether a line was never read.
    /// </summary>
    public sealed record ReadDiagnostics(IReadOnlyList<(int Offset, int Bytes)> LineGaps, IReadOnlyList<(int Offset, int Bytes)> NodeGaps,
        int UsualLineGap, int UsualNodeGap, IReadOnlyList<(int Offset, int Points)> LongLines)
    {
        /// <summary>Nodes whose orientation is tilted (on a slope) - the reader used to miss them.</summary>
        public int TiltedNodes { get; init; }

        /// <summary>Nodes whose frame is no clean rotation (rows not unit length or not at right angles).</summary>
        public int ShearedNodes { get; init; }

        /// <summary>
        /// Inside node gaps much larger than usual: places that look like a node's position row (w = 1,
        /// near the airfield) but were not taken, with why - so a node the reader misses can be
        /// found in the next report (Sas Al Nakheel, Persian Gulf: one node right after node 291).
        /// </summary>
        public IReadOnlyList<string> MissedNodes { get; init; } = Array.Empty<string>();

        /// <summary>The node number read at a node's file offset.</summary>
        public IReadOnlyDictionary<int, int> NodeIndexAt { get; init; } = new Dictionary<int, int>();
    }

    /// <summary>A line whose inner points start or end farther than this from its nodes is counted in the report.</summary>
    public const double FarFromNode = 15;

    /// <summary>A line whose header cannot be right is attached to the nodes within this of its inner ends.</summary>
    public const double ReattachDistance = 10;

    /// <summary>
    /// Nodes this close are joined by their line whatever its points look like: a link of a few
    /// metres is no jump across the airfield.
    /// </summary>
    public const double ShortLink = 15;

    /// <summary>How far past the last node a header's node number may point and still be read.</summary>
    public const int HeaderSlack = 32;

    /// <summary>Every real line in DCS's files has at least this many points; the reader's odd junk record has 2 or 4.</summary>
    public const int RealLinePoints = 6;

    public IReadOnlyList<MapPoint> Nodes { get; }
    public IReadOnlyList<Edge> Edges { get; }

    /// <summary>The file it came from, for the check report. Empty for one built by hand.</summary>
    public string Source { get; init; } = "";

    /// <summary>How the lines were read - for the check report, where a change in a new DCS version would show first.</summary>
    public sealed record BuildStats(int Lines, int Misread, int FarFromNodes, int Reattached = 0, int ShortLinks = 0)
    {
        public IReadOnlyList<DroppedLine> Dropped { get; init; } = Array.Empty<DroppedLine>();

        /// <summary>Every line attached by its geometry: the nodes its header named, the nodes it lies at.</summary>
        public IReadOnlyList<(int HeaderA, int HeaderB, int A, int B)> Reattachments { get; init; } = Array.Empty<(int, int, int, int)>();
        public ReadDiagnostics? Read { get; init; }
    }

    /// <summary>What <see cref="Build"/> found; null for a network made directly from edges.</summary>
    public BuildStats? Stats { get; init; }

    private readonly List<int>[] _adjacent;

    public TaxiNetwork(IReadOnlyList<MapPoint> nodes, IReadOnlyList<Edge> edges)
    {
        Nodes = nodes;
        Edges = edges;
        _adjacent = Enumerable.Range(0, nodes.Count).Select(_ => new List<int>()).ToArray();
        for (var i = 0; i < edges.Count; i++)
        {
            _adjacent[edges[i].A].Add(i);
            if (edges[i].B != edges[i].A) _adjacent[edges[i].B].Add(i);
        }
    }

    /// <summary>How many taxiway lines meet at a node - 3 or more is a junction.</summary>
    public int Degree(int node) => _adjacent[node].Count;

    /// <summary>The edges at a node.</summary>
    public IReadOnlyList<int> EdgesAt(int node) => _adjacent[node];

    // ---------------------------------------------------------------------------------------
    // Reading a .rn4 file
    // ---------------------------------------------------------------------------------------

    /// <summary>Reads a file; null when it cannot be read or holds no network this reader recognises.</summary>
    public static TaxiNetwork? ReadFile(string path)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }

        var network = Read(bytes);
        return network == null ? null : new TaxiNetwork(network.Nodes, network.Edges) { Source = path, Stats = network.Stats };
    }

    /// <summary>
    /// Reads the bytes of a .rn4 file. Null when fewer than two nodes or no edge are found - an
    /// unknown version of the format, or not a taxi network at all.
    /// </summary>
    public static TaxiNetwork? Read(byte[] b)
    {
        double D(int offset) => BitConverter.ToDouble(b, offset);
        uint U(int offset) => BitConverter.ToUInt32(b, offset);

        // Nodes: a 4x4 matrix each, rows of four doubles. Row 3 is the position (x, y, z, 1.0); rows
        // 0-2 are its orientation, a rotation - on flat ground about the vertical only, row 1 being
        // (0, 1, 0), but on a slope tilted. Only flat nodes were accepted at first, and one tilted
        // node at Sas Al Nakheel (Persian Gulf) went missing - shifting the number of every node
        // after it, so that 131 lines named the wrong nodes. See NodeFrame for what is taken now.
        // Node data follows the matrix.
        var nodes = new List<MapPoint>();
        var nodeOffsets = new List<int>();
        var tilted = 0;
        var sheared = 0;
        var firstNode = b.Length;
        // A node's frame: three rows near unit length, the up row (1) mostly up, the w of all three
        // exactly 0. Not necessarily a clean rotation: at Sas Al Nakheel one node's forward row
        // follows the slope (0.895, -0.343, -0.284) while its up row stays (0, 1, 0) and its third
        // row is 0.939 long - with the right angles demanded, that node was skipped and every node
        // after it got the next one's number. Returns whether it is one, and whether it is a clean
        // rotation.
        (bool Frame, bool Clean) NodeFrame(int row0)
        {
            var clean = true;
            for (var i = 0; i < 3; i++)
            {
                if (D(row0 + 32 * i + 24) != 0.0) return (false, false);
                double ax = D(row0 + 32 * i), ay = D(row0 + 32 * i + 8), az = D(row0 + 32 * i + 16);
                var length = Math.Sqrt(ax * ax + ay * ay + az * az);
                if (length < 0.8 || length > 1.2) return (false, false);
                if (Math.Abs(length - 1) > 1e-3) clean = false;
                for (var j = i + 1; j < 3; j++)
                    if (Math.Abs(ax * D(row0 + 32 * j) + ay * D(row0 + 32 * j + 8) + az * D(row0 + 32 * j + 16)) > 1e-3) clean = false;
            }
            return (D(row0 + 40) > 0.8, clean);
        }
        for (var p = 96; p + 32 <= b.Length; p++)
        {
            if (D(p + 24) != 1.0 || D(p - 8) != 0.0) continue;

            double x = D(p), y = D(p + 8), z = D(p + 16);
            if (!(Math.Abs(x) + Math.Abs(z) > 1 && Math.Abs(y) < 1e5)) continue;
            var (frame, cleanFrame) = NodeFrame(p - 96);
            if (!frame) continue;

            // One airfield spans a few kilometres; a "node" 50 km from the first is a misread.
            if (nodes.Count > 0 && (Math.Abs(x - nodes[0].X) > 50_000 || Math.Abs(z - nodes[0].Z) > 50_000)) continue;

            if (nodes.Count == 0) firstNode = p;
            nodes.Add(new MapPoint(x, z));
            nodeOffsets.Add(p);
            if (Math.Abs(D(p - 56) - 1.0) > 1e-9) tilted++;
            if (!cleanFrame) sheared++;
            p += 100;
        }
        if (nodes.Count < 2) return null;

        // Edges lie before the first node. Header right before the point array: u16 class,
        // u32 node a, u32 node b, u32 0, u32 count, then count * (x, y, z) as doubles.
        bool Near(int o) =>
            o + 24 <= b.Length
            && Math.Abs(D(o) - nodes[0].X) < 20_000 && Math.Abs(D(o + 16) - nodes[0].Z) < 20_000
            && Math.Abs(D(o + 8)) < 1e5
            // Zero-filled blocks read as (0, 0) points and would count as "near" for an airfield
            // close to the map origin (Andersen on the Marianas): a point at the origin is none.
            && Math.Abs(D(o)) + Math.Abs(D(o + 16)) > 1;

        var raw = new List<RawEdge>();
        var longLines = new List<(int, int)>();
        for (var p = 24; p < firstNode - 24; p++)
        {
            var count = U(p - 4);
            if (count > 200 && count < 100_000 && p + 24 * (long)count <= firstNode && Near(p) && Near(p + 24) &&
                U(p - 16) < (uint)nodes.Count && U(p - 12) < (uint)nodes.Count)
                longLines.Add((p, (int)count));
            if (count < 2 || count > 200 || p + 24 * (long)count > firstNode || !Near(p)) continue;

            // Unsigned: an index at or above 0x80000000 read as int is negative and would pass a range check.
            uint a = U(p - 16), bb = U(p - 12);
            // A little past the last node is let through: where the file's node numbers are shifted
            // against the nodes read (Sas Al Nakheel), the last ones point just past the end. Build
            // attaches such a line by its geometry or drops it.
            if (a >= (uint)nodes.Count + HeaderSlack || bb >= (uint)nodes.Count + HeaderSlack) continue;

            var n = (int)count;
            var ok = true;
            for (var k = 1; k < n && ok; k++) ok = Near(p + 24 * k);
            if (!ok) continue;

            var line = new MapPoint[n];
            for (var k = 0; k < n; k++) line[k] = new MapPoint(D(p + 24 * k), D(p + 24 * k + 16));

            raw.Add(new RawEdge((int)a, (int)bb, line) { Offset = p });
            p += 24 * n - 1;
        }
        if (raw.Count == 0) return null;

        // The usual distance between the end of one line's points and the start of the next one's,
        // and between two nodes; everything else is listed.
        var lineGaps = raw.Zip(raw.Skip(1), (x, y) => (Offset: x.Offset + 24 * x.Line.Length, Bytes: y.Offset - (x.Offset + 24 * x.Line.Length))).ToList();
        var nodeGaps = nodeOffsets.Zip(nodeOffsets.Skip(1), (x, y) => (Offset: x, Bytes: y - x)).ToList();
        // The node number at each gap: where a node is missed or one too many is read, the numbers shift from there.
        var nodeIndexAt = nodeOffsets.Select((o, i) => (o, i)).ToDictionary(x => x.o, x => x.i);
        int Usual(List<(int Offset, int Bytes)> gaps) => gaps.Count == 0 ? 0 : gaps.GroupBy(g => g.Bytes).OrderByDescending(g => g.Count()).First().Key;
        int usualLine = Usual(lineGaps), usualNode = Usual(nodeGaps);
        var diagnostics = new ReadDiagnostics(lineGaps.Where(g => g.Bytes != usualLine).ToList(), nodeGaps.Where(g => g.Bytes != usualNode).ToList(),
            usualLine, usualNode, longLines) { TiltedNodes = tilted, ShearedNodes = sheared, NodeIndexAt = nodeIndexAt };

        diagnostics = diagnostics with { MissedNodes = LookForMissedNodes(b, nodes, nodeOffsets, usualNode) };

        var network = Build(nodes, raw);
        return network.Stats is { } stats ? new TaxiNetwork(network.Nodes, network.Edges) { Stats = stats with { Read = diagnostics } } : network;
    }

    private static List<string> LookForMissedNodes(byte[] b, List<MapPoint> nodes, List<int> offsets, int usualGap)
    {
        double D(int offset) => BitConverter.ToDouble(b, offset);
        string F(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        var found = new List<string>();
        for (var i = 0; i + 1 < offsets.Count && found.Count < 6; i++)
        {
            if (offsets[i + 1] - offsets[i] < usualGap + 150) continue;
            for (var p = offsets[i] + 101; p + 32 <= offsets[i + 1] - 96 && found.Count < 6; p++)
            {
                if (D(p + 24) != 1.0) continue;
                if (Math.Abs(D(p) - nodes[0].X) > 50_000 || Math.Abs(D(p + 16) - nodes[0].Z) > 50_000 || Math.Abs(D(p) + D(p + 16)) < 1) continue;

                var rows = Enumerable.Range(0, 3).Select(r => Enumerable.Range(0, 4).Select(c => D(p - 96 + 32 * r + 8 * c)).ToArray()).ToArray();
                var lengths = rows.Select(r => Math.Sqrt(r[0] * r[0] + r[1] * r[1] + r[2] * r[2])).ToArray();
                double Dot(int x, int y) => rows[x][0] * rows[y][0] + rows[x][1] * rows[y][1] + rows[x][2] * rows[y][2];
                found.Add($"after node {i}, byte {p}: position {F(D(p))}, {F(D(p + 8))}, {F(D(p + 16))}; " +
                          $"row lengths {string.Join("/", lengths.Select(F))}, dots {F(Dot(0, 1))}/{F(Dot(0, 2))}/{F(Dot(1, 2))}, " +
                          $"row w {string.Join("/", rows.Select(r => F(r[3])))}; " +
                          $"rows {string.Join(" | ", rows.Select(r => string.Join(" ", r.Take(3).Select(F))))}");
                p += 100;
            }
        }
        return found;
    }

    // ---------------------------------------------------------------------------------------
    // From the file's lines to the network's
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// The network: the header's two node numbers say what a line connects - they are right, every
    /// route of the first real report was found with them - and the line runs from node A over its
    /// INNER points to node B.
    /// <para>
    /// The first and last point stored for a line are not on it: they lie beyond its nodes, like
    /// the outer control points of a spline (every line has at least six points; with those two
    /// removed, every stand of Caucasus sits on a line's end, with them none does). At
    /// Krasnodar-Center one lies 100 m out, and a route drawn through it jumped there and back.
    /// </para>
    /// <para>
    /// A line much shorter than the straight distance between its header's nodes cannot connect
    /// them (DCS-ATC issue #62): taken as it is, it would let a route jump across the airfield. Its
    /// geometry is usually right, though - at Vaziani such a line is the 11 m that joins the runway
    /// end to the rest, and without it the end could not be reached. So it is attached to the nodes
    /// its inner points really start and end at, within <see cref="ReattachDistance"/>; only a line
    /// that fits no nodes either is dropped as misread.
    /// </para>
    /// <para>
    /// Except between two nodes at most <see cref="ShortLink"/> apart: there DCS's points bunch up
    /// within a metre or two, the line is "shorter than half the distance", and dropping it cut
    /// Senaki, Sochi, Lochini and Vaziani into pieces (format 5 report: every one of their dropped
    /// lines but one joined nodes 1-9 m apart). Such a line is kept if it has the
    /// <see cref="RealLinePoints"/> every real line has.
    /// </para>
    /// </summary>
    public static TaxiNetwork Build(IReadOnlyList<MapPoint> nodes, IReadOnlyList<RawEdge> rawEdges)
    {
        var edges = new List<Edge>();
        int misread = 0, far = 0, reattached = 0, shortLinks = 0;
        var dropped = new List<DroppedLine>();
        var fixes = new List<(int HeaderA, int HeaderB, int A, int B)>();
        foreach (var original in rawEdges)
        {
            var raw = original;
            var inRange = raw.A < nodes.Count && raw.B < nodes.Count;
            var shortLink = inRange && raw.Line.Length >= RealLinePoints && nodes[raw.A].DistanceTo(nodes[raw.B]) <= ShortLink;
            if (shortLink && LineLength(raw.Line) < 0.5 * nodes[raw.A].DistanceTo(nodes[raw.B])) shortLinks++;
            else if (!inRange || LineLength(raw.Line) < 0.5 * nodes[raw.A].DistanceTo(nodes[raw.B]))
            {
                if (Reattach(nodes, raw) is not { } fixedRaw)
                {
                    misread++;
                    dropped.Add(Describe(nodes, raw));
                    continue;
                }
                fixes.Add((raw.A, raw.B, fixedRaw.A, fixedRaw.B));
                raw = fixedRaw;
                reattached++;
            }
            if (raw.A == raw.B) continue;   // a loop back to its own node is never part of a shortest way

            // A header whose nodes are possible but not where the line is: both of a node's
            // distances to the line's inner ends over FarFromNode. Sas Al Nakheel has 60 of them,
            // every other airfield of two maps none. Attached by its geometry like the impossible ones.
            if (raw.Line.Length > 3 && (FarFrom(nodes[raw.A], raw.Line) || FarFrom(nodes[raw.B], raw.Line)) &&
                Reattach(nodes, raw) is { } moved && !(moved.A == raw.A && moved.B == raw.B) && !(moved.A == raw.B && moved.B == raw.A))
            {
                fixes.Add((raw.A, raw.B, moved.A, moved.B));
                raw = moved;
                reattached++;
            }
            MapPoint a = nodes[raw.A], b = nodes[raw.B];

            var inner = raw.Line.Length > 2 ? raw.Line[1..^1] : Array.Empty<MapPoint>();
            if (inner.Length > 0 && a.DistanceTo(inner[0]) + b.DistanceTo(inner[^1]) > a.DistanceTo(inner[^1]) + b.DistanceTo(inner[0]))
                Array.Reverse(inner);
            if (inner.Length > 0 && (a.DistanceTo(inner[0]) > FarFromNode || b.DistanceTo(inner[^1]) > FarFromNode)) far++;

            var line = new List<MapPoint> { a };
            foreach (var p in inner)
                if (line[^1].DistanceTo(p) > 0.01) line.Add(p);
            if (line[^1].DistanceTo(b) > 0.01) line.Add(b);
            else line[^1] = b;
            if (line.Count < 2) { misread++; continue; }

            edges.Add(new Edge(raw.A, raw.B, line.ToArray(), LineLength(line)));
        }

        return new TaxiNetwork(nodes, edges) { Stats = new BuildStats(rawEdges.Count, misread, far, reattached, shortLinks) { Dropped = dropped, Reattachments = fixes } };
    }

    private static DroppedLine Describe(IReadOnlyList<MapPoint> nodes, RawEdge raw)
    {
        double ToNearest(MapPoint p) => nodes.Count == 0 ? double.NaN : nodes.Min(n => n.DistanceTo(p));
        var inHeader = raw.A < nodes.Count && raw.B < nodes.Count;
        var start = raw.Line.Length > 2 ? raw.Line[1] : raw.Line[0];
        var end = raw.Line.Length > 2 ? raw.Line[^2] : raw.Line[^1];
        return new DroppedLine(raw.Offset, raw.A, raw.B, raw.Line,
            inHeader ? nodes[raw.A].DistanceTo(nodes[raw.B]) : double.NaN, LineLength(raw.Line), ToNearest(start), ToNearest(end));
    }

    private static bool FarFrom(MapPoint node, MapPoint[] line) =>
        node.DistanceTo(line[1]) > FarFromNode && node.DistanceTo(line[^2]) > FarFromNode;

    /// <summary>The line with the nodes at its inner ends as its header, or null when no node is near enough.</summary>
    private static RawEdge? Reattach(IReadOnlyList<MapPoint> nodes, RawEdge raw)
    {
        if (raw.Line.Length < 4) return null;
        int Nearest(MapPoint p)
        {
            int best = -1;
            var bestDistance = ReattachDistance;
            for (var i = 0; i < nodes.Count; i++)
            {
                var d = nodes[i].DistanceTo(p);
                if (d <= bestDistance) { best = i; bestDistance = d; }
            }
            return best;
        }

        int a = Nearest(raw.Line[1]), b = Nearest(raw.Line[^2]);
        return a < 0 || b < 0 || a == b ? null : raw with { A = a, B = b };
    }

    internal static double LineLength(IReadOnlyList<MapPoint> line)
    {
        double length = 0;
        for (var k = 1; k < line.Count; k++) length += line[k - 1].DistanceTo(line[k]);
        return length;
    }

    // ---------------------------------------------------------------------------------------
    // Finding the way
    // ---------------------------------------------------------------------------------------

    /// <summary>Where a point meets the network: the nearest point on an edge.</summary>
    /// <remarks><paramref name="Along"/> counts from the first point of the edge's line, whichever node that is.</remarks>
    public sealed record Snap(int Edge, MapPoint Point, double Distance, double Along);

    /// <summary>The nearest point on any usable edge, or null when none is within <paramref name="within"/> metres.</summary>
    public Snap? SnapTo(MapPoint point, double within, Func<Edge, bool>? usable = null)
    {
        Snap? best = null;
        for (var i = 0; i < Edges.Count; i++)
        {
            var edge = Edges[i];
            if (usable != null && !usable(edge)) continue;

            double along = 0;
            for (var k = 1; k < edge.Line.Length; k++)
            {
                var on = point.ClosestOnSegment(edge.Line[k - 1], edge.Line[k], out var t);
                var distance = point.DistanceTo(on);
                if (distance <= within && (best == null || distance < best.Distance))
                    best = new Snap(i, on, distance, along + t * edge.Line[k - 1].DistanceTo(edge.Line[k]));
                along += edge.Line[k - 1].DistanceTo(edge.Line[k]);
            }
        }
        return best;
    }

    /// <summary>
    /// A way through the network: the line to follow, the nodes passed in order and, for each, the
    /// index in <see cref="Line"/> where it is passed.
    /// </summary>
    public sealed record Way(List<MapPoint> Line, List<int> Nodes, List<int> NodeIndices, double Length);

    /// <summary>
    /// The shortest way from one point on the network to another, along usable edges only. An edge
    /// can cost more than its length (<paramref name="surcharge"/>, in metres): the planner puts a
    /// price on the runways, so a route only uses one where there is no other way. Null when the
    /// two points are not connected.
    /// </summary>
    public Way? Route(Snap from, Snap to, Func<Edge, bool>? usable = null, Func<Edge, double>? surcharge = null)
    {
        bool Usable(int e) => usable == null || usable(Edges[e]);

        // Same edge: straight along it.
        if (from.Edge == to.Edge)
        {
            var line = Slice(Edges[from.Edge], from.Along, to.Along);
            return new Way(line, new List<int>(), new List<int>(), LineLength(line));
        }

        // Dijkstra from both ends of the start edge, with what it costs to reach them.
        var startEdge = Edges[from.Edge];
        var distance = Enumerable.Repeat(double.MaxValue, Nodes.Count).ToArray();
        var previous = Enumerable.Repeat(-1, Nodes.Count).ToArray();
        var viaEdge = Enumerable.Repeat(-1, Nodes.Count).ToArray();
        var queue = new PriorityQueue<int, double>();

        void Seed(int node, double cost)
        {
            if (cost >= distance[node]) return;
            distance[node] = cost;
            queue.Enqueue(node, cost);
        }
        // Stored lines run either way: "along" counts from the node at the line's first point.
        var startHead = HeadNode(startEdge);
        Seed(startHead, from.Along);
        Seed(Other(startEdge, startHead), startEdge.Length - from.Along);

        while (queue.TryDequeue(out var node, out var cost))
        {
            if (cost > distance[node]) continue;
            foreach (var e in _adjacent[node])
            {
                if (e == from.Edge || !Usable(e)) continue;
                var edge = Edges[e];
                var other = edge.A == node ? edge.B : edge.A;
                var next = cost + edge.Length + (surcharge?.Invoke(edge) ?? 0);
                if (next < distance[other])
                {
                    distance[other] = next;
                    previous[other] = node;
                    viaEdge[other] = e;
                    queue.Enqueue(other, next);
                }
            }
        }

        // Into the goal edge from whichever end is cheaper.
        var goal = Edges[to.Edge];
        var goalHead = HeadNode(goal);
        var goalTail = Other(goal, goalHead);
        var viaHead = distance[goalHead] >= double.MaxValue / 2 ? double.MaxValue : distance[goalHead] + to.Along;
        var viaTail = distance[goalTail] >= double.MaxValue / 2 ? double.MaxValue : distance[goalTail] + (goal.Length - to.Along);
        if (Math.Min(viaHead, viaTail) >= double.MaxValue / 2) return null;
        var entry = viaHead <= viaTail ? goalHead : goalTail;

        // Walk back from the entry node to a node of the start edge.
        var chain = new List<int>();
        for (var n = entry; n >= 0; n = previous[n]) chain.Add(n);
        chain.Reverse();

        var path = new List<MapPoint>();
        var indices = new List<int>();
        var first = chain[0];
        path.AddRange(Slice(startEdge, from.Along, first == startHead ? 0 : startEdge.Length));
        indices.Add(path.Count - 1);
        for (var i = 1; i < chain.Count; i++)
        {
            Append(path, Oriented(Edges[viaEdge[chain[i]]], chain[i - 1]));
            indices.Add(path.Count - 1);
        }
        Append(path, Slice(goal, entry == goalHead ? 0 : goal.Length, to.Along));

        // The length of the line itself: what is said and what is drawn can never disagree.
        return new Way(path, chain, indices, LineLength(path));
    }

    /// <summary>The node at the first point of an edge's line - <see cref="Edge.A"/> by construction.</summary>
    internal static int HeadNode(Edge edge) => edge.A;

    private static int Other(Edge edge, int node) => edge.A == node ? edge.B : edge.A;

    /// <summary>The part of an edge's line between two distances from its first point, in travel order.</summary>
    internal static List<MapPoint> Slice(Edge edge, double fromAlong, double toAlong)
    {
        var forward = toAlong >= fromAlong;
        double lo = Math.Min(fromAlong, toAlong), hi = Math.Max(fromAlong, toAlong);

        var points = new List<MapPoint> { PointAt(edge, lo) };
        double along = 0;
        for (var k = 1; k < edge.Line.Length; k++)
        {
            along += edge.Line[k - 1].DistanceTo(edge.Line[k]);
            if (along > lo && along < hi) points.Add(edge.Line[k]);
        }
        points.Add(PointAt(edge, hi));

        if (!forward) points.Reverse();
        return points;
    }

    internal static MapPoint PointAt(Edge edge, double along)
    {
        if (along <= 0) return edge.Line[0];
        double walked = 0;
        for (var k = 1; k < edge.Line.Length; k++)
        {
            var piece = edge.Line[k - 1].DistanceTo(edge.Line[k]);
            if (walked + piece >= along)
            {
                var t = piece < 1e-9 ? 0 : (along - walked) / piece;
                return new MapPoint(edge.Line[k - 1].X + t * (edge.Line[k].X - edge.Line[k - 1].X),
                                    edge.Line[k - 1].Z + t * (edge.Line[k].Z - edge.Line[k - 1].Z));
            }
            walked += piece;
        }
        return edge.Line[^1];
    }

    /// <summary>An edge's line starting at the given node.</summary>
    private static MapPoint[] Oriented(Edge edge, int fromNode) =>
        edge.A == fromNode ? edge.Line : edge.Line.Reverse().ToArray();

    private static void Append(List<MapPoint> path, IEnumerable<MapPoint> points)
    {
        foreach (var p in points)
            if (path.Count == 0 || path[^1].DistanceTo(p) > 0.01) path.Add(p);
    }
}
