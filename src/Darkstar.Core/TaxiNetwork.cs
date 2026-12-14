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
    /// <summary>One taxiway line between two nodes.</summary>
    public sealed record Edge(int A, int B, MapPoint[] Line, double Length);

    public IReadOnlyList<MapPoint> Nodes { get; }
    public IReadOnlyList<Edge> Edges { get; }

    /// <summary>The file it came from, for the check report. Empty for one built by hand.</summary>
    public string Source { get; init; } = "";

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
        return network == null ? null : new TaxiNetwork(network.Nodes, network.Edges) { Source = path };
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

        var edges = new List<Edge>();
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

            double length = 0;
            for (var k = 1; k < n; k++) length += line[k - 1].DistanceTo(line[k]);

            // A line cannot be shorter than the straight distance between its end nodes. When it
            // is, the header was misread, and the edge would act as a shortcut across the field.
            var straight = nodes[(int)a].DistanceTo(nodes[(int)bb]);
            if (length < 0.5 * straight && straight > 20) { p += 24 * n - 1; continue; }

            edges.Add(new Edge((int)a, (int)bb, line, length));
            p += 24 * n - 1;
        }

        return edges.Count == 0 ? null : new TaxiNetwork(nodes, edges);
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

    /// <summary>A way through the network: the line to follow and the nodes passed, in order.</summary>
    public sealed record Way(List<MapPoint> Line, List<int> Nodes, double Length);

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
            return new Way(line, new List<int>(), Math.Abs(to.Along - from.Along));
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
        var first = chain[0];
        path.AddRange(Slice(startEdge, from.Along, first == startHead ? 0 : startEdge.Length));
        for (var i = 1; i < chain.Count; i++) Append(path, Oriented(Edges[viaEdge[chain[i]]], chain[i - 1]));
        Append(path, Slice(goal, entry == goalHead ? 0 : goal.Length, to.Along));

        return new Way(path, chain, Math.Min(viaHead, viaTail));
    }

    /// <summary>The node at the first point of an edge's line.</summary>
    internal int HeadNode(Edge edge) =>
        edge.Line[0].DistanceTo(Nodes[edge.A]) <= edge.Line[0].DistanceTo(Nodes[edge.B]) ? edge.A : edge.B;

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

    /// <summary>An edge's line starting at the given node - stored lines run either way.</summary>
    private MapPoint[] Oriented(Edge edge, int fromNode)
    {
        var start = Nodes[fromNode];
        var forward = edge.Line[0].DistanceTo(start) <= edge.Line[^1].DistanceTo(start);
        return forward ? edge.Line : edge.Line.Reverse().ToArray();
    }

    private static void Append(List<MapPoint> path, IEnumerable<MapPoint> points)
    {
        foreach (var p in points)
            if (path.Count == 0 || path[^1].DistanceTo(p) > 0.01) path.Add(p);
    }
}
