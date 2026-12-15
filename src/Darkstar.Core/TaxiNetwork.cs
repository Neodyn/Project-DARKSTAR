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
    /// <see cref="B"/> the one at its last.
    /// </summary>
    public sealed record Edge(int A, int B, MapPoint[] Line, double Length);

    /// <summary>A line as the file stores it: the two node numbers of its header and its points.</summary>
    public sealed record RawEdge(int A, int B, MapPoint[] Line);

    /// <summary>A line end this close to a node is at that node.</summary>
    public const double JoinDistance = 5;

    /// <summary>A line end this close to the middle of another line joins it there (a T-junction).</summary>
    public const double TeeDistance = 2;

    public IReadOnlyList<MapPoint> Nodes { get; }
    public IReadOnlyList<Edge> Edges { get; }

    /// <summary>The file it came from, for the check report. Empty for one built by hand.</summary>
    public string Source { get; init; } = "";

    /// <summary>How the lines were joined - for the check report, where a new DCS version would show first.</summary>
    public sealed record BuildStats(int Lines, int HeaderMismatches, int AddedNodes, int TeeSplits, int Dropped);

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

        // Nodes: a 4x4 matrix each. Row 3 is (x, y, z, 1.0), row 2 (sin, 0, cos, 0), row 0
        // (cos, 0, -sin, 0); 100 bytes of node data follow the matrix.
        var nodes = new List<MapPoint>();
        var firstNode = b.Length;
        for (var p = 64; p + 32 <= b.Length; p++)
        {
            if (D(p + 24) != 1.0 || D(p - 8) != 0.0 || D(p - 24) != 0.0 || Math.Abs(D(p - 56) - 1.0) > 1e-9) continue;

            double s = D(p - 32), c = D(p - 16), x = D(p), y = D(p + 8), z = D(p + 16);
            if (Math.Abs(s * s + c * c - 1) > 1e-3 || !(Math.Abs(x) + Math.Abs(z) > 1 && Math.Abs(y) < 1e5)) continue;
            if (Math.Abs(D(p - 96) - c) > 1e-6 || Math.Abs(D(p - 80) + s) > 1e-6) continue;

            // One airfield spans a few kilometres; a "node" 50 km from the first is a misread.
            if (nodes.Count > 0 && (Math.Abs(x - nodes[0].X) > 50_000 || Math.Abs(z - nodes[0].Z) > 50_000)) continue;

            if (nodes.Count == 0) firstNode = p;
            nodes.Add(new MapPoint(x, z));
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
        for (var p = 24; p < firstNode - 24; p++)
        {
            var count = U(p - 4);
            if (count < 2 || count > 200 || p + 24 * (long)count > firstNode || !Near(p)) continue;

            // Unsigned: an index at or above 0x80000000 read as int is negative and would pass a range check.
            uint a = U(p - 16), bb = U(p - 12);
            if (a >= (uint)nodes.Count || bb >= (uint)nodes.Count) continue;

            var n = (int)count;
            var ok = true;
            for (var k = 1; k < n && ok; k++) ok = Near(p + 24 * k);
            if (!ok) continue;

            var line = new MapPoint[n];
            for (var k = 0; k < n; k++) line[k] = new MapPoint(D(p + 24 * k), D(p + 24 * k + 16));

            raw.Add(new RawEdge((int)a, (int)bb, line));
            p += 24 * n - 1;
        }

        return raw.Count == 0 ? null : Build(nodes, raw);
    }

    // ---------------------------------------------------------------------------------------
    // Joining the lines
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// The network from its lines' geometry. THE HEADER'S NODE NUMBERS ARE NOT TRUSTED: in DCS's
    /// own files (Krasnodar-Center on Caucasus, found with --taxi-check) a header can name a node
    /// that the line ends 100 m away from, and a route built from the numbers jumps across that gap.
    /// The lines themselves are right - they are what DCS's AI taxis along - so a line is joined
    /// where its ends actually are: at a node within <see cref="JoinDistance"/>, at a new node where
    /// several line ends meet without one, or into the middle of another line (which is split there)
    /// within <see cref="TeeDistance"/>. A line on its own, touching nothing, is dropped: it cannot
    /// be part of a route, and a misread one must not catch an aircraft's position.
    /// </summary>
    public static TaxiNetwork Build(IReadOnlyList<MapPoint> fileNodes, IReadOnlyList<RawEdge> rawEdges)
    {
        var nodes = new List<MapPoint>(fileNodes);
        int NodeAt(MapPoint point)
        {
            int best = -1;
            var bestDistance = JoinDistance;
            for (var i = 0; i < nodes.Count; i++)
            {
                var d = nodes[i].DistanceTo(point);
                if (d <= bestDistance) { best = i; bestDistance = d; }
            }
            if (best >= 0) return best;
            nodes.Add(point);
            return nodes.Count - 1;
        }

        // Each line's two ends.
        var lines = rawEdges.Where(r => r.Line.Length >= 2 && LineLength(r.Line) > 0.5).ToList();
        var ends = lines.Select(r => (A: NodeAt(r.Line[0]), B: NodeAt(r.Line[^1]))).ToList();
        var mismatches = lines.Select((r, i) => (r, i)).Count(x =>
            !((x.r.A == ends[x.i].A && x.r.B == ends[x.i].B) || (x.r.A == ends[x.i].B && x.r.B == ends[x.i].A)));

        // T-junctions: a line end on the middle of another line splits that line there.
        var usedNodes = ends.SelectMany(e => new[] { e.A, e.B }).Distinct().ToList();
        var splits = lines.Select(_ => new List<(double Along, int Node)>()).ToList();
        for (var e = 0; e < lines.Count; e++)
        {
            var line = lines[e].Line;
            foreach (var node in usedNodes)
            {
                if (node == ends[e].A || node == ends[e].B) continue;
                var position = nodes[node];
                double walked = 0, bestAlong = -1, bestDistance = TeeDistance;
                for (var k = 1; k < line.Length; k++)
                {
                    var piece = line[k - 1].DistanceTo(line[k]);
                    var on = position.ClosestOnSegment(line[k - 1], line[k], out var t);
                    var d = position.DistanceTo(on);
                    if (d <= bestDistance) { bestDistance = d; bestAlong = walked + t * piece; }
                    walked += piece;
                }
                // Not within a join distance of the line's own ends: those are joins, not tees.
                if (bestAlong > JoinDistance && bestAlong < walked - JoinDistance)
                    splits[e].Add((bestAlong, node));
            }
        }

        var edges = new List<Edge>();
        for (var e = 0; e < lines.Count; e++)
        {
            var line = lines[e].Line;
            var total = LineLength(line);
            var cuts = splits[e].OrderBy(x => x.Along).ToList();
            double from = 0;
            var fromNode = ends[e].A;
            foreach (var (along, node) in cuts.Append((total, ends[e].B)))
            {
                if (along - from < 0.5 && node != ends[e].B) continue;
                var piece = Piece(line, from, along);
                edges.Add(new Edge(fromNode, node, piece, LineLength(piece)));
                from = along;
                fromNode = node;
            }
        }

        // Lines touching nothing at either end.
        var degree = new int[nodes.Count];
        foreach (var edge in edges) { degree[edge.A]++; degree[edge.B]++; }
        var kept = edges.Where(x => x.A < fileNodes.Count || x.B < fileNodes.Count || degree[x.A] > 1 || degree[x.B] > 1).ToList();

        return new TaxiNetwork(nodes, kept)
        {
            Stats = new BuildStats(lines.Count, mismatches, nodes.Count - fileNodes.Count, splits.Sum(x => x.Count), edges.Count - kept.Count),
        };
    }

    internal static double LineLength(IReadOnlyList<MapPoint> line)
    {
        double length = 0;
        for (var k = 1; k < line.Count; k++) length += line[k - 1].DistanceTo(line[k]);
        return length;
    }

    /// <summary>The part of a line between two distances from its first point, with both ends interpolated.</summary>
    private static MapPoint[] Piece(MapPoint[] line, double from, double to)
    {
        var points = new List<MapPoint> { PointOn(line, from) };
        double walked = 0;
        for (var k = 1; k < line.Length; k++)
        {
            walked += line[k - 1].DistanceTo(line[k]);
            if (walked > from + 0.01 && walked < to - 0.01) points.Add(line[k]);
        }
        points.Add(PointOn(line, to));
        return points.ToArray();
    }

    private static MapPoint PointOn(MapPoint[] line, double along)
    {
        if (along <= 0) return line[0];
        double walked = 0;
        for (var k = 1; k < line.Length; k++)
        {
            var piece = line[k - 1].DistanceTo(line[k]);
            if (walked + piece >= along)
            {
                var t = piece < 1e-9 ? 0 : (along - walked) / piece;
                return new MapPoint(line[k - 1].X + t * (line[k].X - line[k - 1].X), line[k - 1].Z + t * (line[k].Z - line[k - 1].Z));
            }
            walked += piece;
        }
        return line[^1];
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
    /// The shortest way from one point on the network to another, along usable edges only (the
    /// caller leaves out the runways, so nobody is sent down one). Null when they are not connected.
    /// </summary>
    public Way? Route(Snap from, Snap to, Func<Edge, bool>? usable = null)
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
                var next = cost + edge.Length;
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
