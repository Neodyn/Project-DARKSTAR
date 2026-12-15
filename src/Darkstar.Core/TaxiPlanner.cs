namespace Darkstar;

/// <summary>
/// Working out a taxi route on DCS's network without names: from where the aircraft is to the
/// holding point of the runway in use, or to a free stand - with the turns on the way and every
/// runway it crosses. What a controller says with names ("via Alpha, Bravo") becomes what can be
/// said without them: the distance, the turns in order, where to hold short.
///
/// THE HOLDING POINT IS DRAWN, NOT READ: DCS's networks have no marking for it. It is where a
/// taxiway leading onto the runway comes within <see cref="TaxiRunway.HoldDistance"/> of the
/// centreline - beside the runway or at an end, where the network's runway line often runs on past
/// the length DCS reports (<see cref="RunwayZone"/>) - and for a departure the one nearest the
/// start of the runway, so the whole length is available, like a full-length departure.
///
/// RUNWAYS ARE NOT TAXIWAYS: an edge that lies along a runway is never part of a route, so nobody
/// is sent down one. Crossing a runway is allowed, and every crossing is reported with where to
/// hold short of it.
/// </summary>
public static class TaxiPlanner
{
    /// <summary>A junction turn below this is "continue", not a turn.</summary>
    public const double TurnThresholdDegrees = 30;

    /// <summary>An aircraft further than this from any taxi line is not on the network.</summary>
    public const double SnapRadius = 150;

    /// <summary>A place to hold short of a runway: where a taxiway meets the hold line.</summary>
    public sealed record Entry(TaxiRunway Runway, int Edge, double AlongEdge, MapPoint Point);

    /// <summary>A turn on the way, <paramref name="At"/> metres from the start.</summary>
    public sealed record Turn(double At, bool Left, double Degrees);

    /// <summary>A runway on the way: hold short <paramref name="HoldAt"/> metres from the start.</summary>
    public sealed record Crossing(TaxiRunway Runway, double HoldAt);

    /// <summary>A route and everything said about it.</summary>
    public sealed record Plan(List<MapPoint> Line, double Length, List<Turn> Turns, List<Crossing> Crossings,
        MapPoint Destination, string? Problem = null)
    {
        public bool Ok => Problem == null;
        public static Plan Failed(string problem) => new(new List<MapPoint>(), 0, new List<Turn>(), new List<Crossing>(), default, problem);
    }

    /// <summary>How far past its painted ends a runway line in DCS's network may run (overruns, turn pads).</summary>
    public const double Overrun = 600;

    /// <summary>
    /// A runway as the network sees it: the centreline from DCS, stretched to wherever the network's
    /// own runway lines run past its ends. DCS's networks often carry the runway line well beyond
    /// the length DCS reports (Anapa, Krasnodar-Pashkovsky), and taxiways join it out there.
    /// </summary>
    public sealed record RunwayZone(TaxiRunway Runway, double AlongMin, double AlongMax)
    {
        /// <summary>Distance from the stretched centreline.</summary>
        public double DistanceTo(MapPoint p)
        {
            var along = Runway.Along(p);
            var beyond = along - Math.Clamp(along, AlongMin, AlongMax);
            var across = Runway.Across(p);
            return Math.Sqrt(across * across + beyond * beyond);
        }

        /// <summary>How many of the network's lines are this runway.</summary>
        public int Lines { get; init; }

        /// <summary>On the runway (or its overrun).</summary>
        public bool Contains(MapPoint p) => DistanceTo(p) <= Runway.Width / 2 + 5;
    }

    /// <summary>Which lines of a network are runway, and each runway's zone.</summary>
    public sealed class Layout
    {
        public IReadOnlySet<TaxiNetwork.Edge> RunwayEdges { get; init; } = new HashSet<TaxiNetwork.Edge>();
        public IReadOnlyList<RunwayZone> Zones { get; init; } = new List<RunwayZone>();

        public RunwayZone ZoneOf(TaxiRunway runway) =>
            Zones.FirstOrDefault(z => ReferenceEquals(z.Runway, runway)) ?? Zones.FirstOrDefault(z => z.Runway == runway)
            ?? new RunwayZone(runway, -runway.Length / 2, runway.Length / 2);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TaxiNetwork, Tuple<IReadOnlyList<TaxiRunway>, Layout>> LayoutCache = new();

    /// <summary>
    /// The runway lines and zones of a network. A line is runway when all of it lies on the strip
    /// (within 10 m of its edge) and it overlaps the runway's length - or when it lies on the
    /// extended centreline and joins such a line, which is how the overruns come in. Cached per
    /// network and runway list.
    /// </summary>
    public static Layout LayoutOf(TaxiNetwork network, IReadOnlyList<TaxiRunway> runways)
    {
        if (LayoutCache.TryGetValue(network, out var cached) && ReferenceEquals(cached.Item1, runways)) return cached.Item2;

        var runwayEdges = new HashSet<TaxiNetwork.Edge>(ReferenceEqualityComparer.Instance);
        var zones = new List<RunwayZone>();
        foreach (var runway in runways)
        {
            bool OnCentreline(TaxiNetwork.Edge e) => e.Line.All(p =>
                runway.Across(p) <= runway.Width / 2 + 10 && Math.Abs(runway.Along(p)) <= runway.Length / 2 + Overrun);
            bool Overlaps(TaxiNetwork.Edge e)
            {
                double lo = e.Line.Min(p => runway.Along(p)), hi = e.Line.Max(p => runway.Along(p));
                return Math.Min(hi, runway.Length / 2) - Math.Max(lo, -runway.Length / 2) > 1;
            }

            // Typed explicitly: ReferenceEqualityComparer is an IEqualityComparer<object?>, and
            // ToHashSet(comparer) would infer a HashSet<object> from it.
            var owned = new HashSet<TaxiNetwork.Edge>(network.Edges.Where(e => OnCentreline(e) && Overlaps(e)), ReferenceEqualityComparer.Instance);
            for (var grew = true; grew;)
            {
                grew = false;
                var nodes = owned.SelectMany(e => new[] { e.A, e.B }).ToHashSet();
                foreach (var e in network.Edges)
                    if (!owned.Contains(e) && (nodes.Contains(e.A) || nodes.Contains(e.B)) && OnCentreline(e))
                        grew |= owned.Add(e);
            }

            double min = -runway.Length / 2, max = runway.Length / 2;
            foreach (TaxiNetwork.Edge e in owned)
            {
                runwayEdges.Add(e);
                foreach (var p in e.Line) { min = Math.Min(min, runway.Along(p)); max = Math.Max(max, runway.Along(p)); }
            }
            zones.Add(new RunwayZone(runway, min, max) { Lines = owned.Count });
        }

        var layout = new Layout { RunwayEdges = runwayEdges, Zones = zones };
        LayoutCache.AddOrUpdate(network, Tuple.Create(runways, layout));
        return layout;
    }

    /// <summary>
    /// Every holding point of a runway: where a taxiway that gets onto it comes within
    /// <see cref="TaxiRunway.HoldDistance"/> of the (stretched) centreline - beside it or at an end.
    /// A taxiway that only comes near without getting on is no entry. A line that ends inside the
    /// hold distance (a short connector to a taxiway close to the runway) holds at that end.
    /// </summary>
    public static List<Entry> Entries(TaxiNetwork network, TaxiRunway runway, IReadOnlyList<TaxiRunway> allRunways)
    {
        var layout = LayoutOf(network, allRunways);
        var zone = layout.ZoneOf(runway);
        var hold = runway.HoldDistance;
        var touch = runway.Width / 2 + 10;
        var entries = new List<Entry>();

        void Add(int edge, double along, MapPoint point)
        {
            if (!entries.Any(x => x.Point.DistanceTo(point) < 30)) entries.Add(new Entry(runway, edge, along, point));
        }

        for (var e = 0; e < network.Edges.Count; e++)
        {
            var edge = network.Edges[e];
            if (layout.RunwayEdges.Contains(edge)) continue;

            var (points, alongs) = Densify(edge.Line, 5);
            var d = points.Select(p => zone.DistanceTo(p)).ToArray();
            if (d.Min() > touch) continue;   // never gets onto this runway

            // Each stretch within the hold distance that gets onto the runway; its ends are the holding points.
            for (var i = 0; i < d.Length; i++)
            {
                if (d[i] > hold) continue;
                var start = i;
                while (i + 1 < d.Length && d[i + 1] <= hold) i++;
                var end = i;
                if (Enumerable.Range(start, end - start + 1).Min(k => d[k]) > touch) continue;

                if (start > 0) Add(e, Cross(alongs, d, start - 1, start, hold), PointAt(points, alongs, Cross(alongs, d, start - 1, start, hold)));
                else if (d[0] > touch) Add(e, 0, points[0]);

                if (end < d.Length - 1) Add(e, Cross(alongs, d, end + 1, end, hold), PointAt(points, alongs, Cross(alongs, d, end + 1, end, hold)));
                else if (d[^1] > touch) Add(e, alongs[^1], points[^1]);
            }
        }
        return entries;
    }

    /// <summary>Where between two samples the distance passes <paramref name="level"/>, as a distance along.</summary>
    private static double Cross(double[] alongs, double[] d, int outside, int inside, double level)
    {
        var t = Math.Abs(d[outside] - d[inside]) < 1e-9 ? 0 : (d[outside] - level) / (d[outside] - d[inside]);
        return alongs[outside] + Math.Clamp(t, 0, 1) * (alongs[inside] - alongs[outside]);
    }

    /// <summary>A line with extra points so that none is more than <paramref name="step"/> from the next, and each point's distance along.</summary>
    internal static (List<MapPoint> Points, double[] Alongs) Densify(IReadOnlyList<MapPoint> line, double step)
    {
        var points = new List<MapPoint> { line[0] };
        var alongs = new List<double> { 0 };
        for (var k = 1; k < line.Count; k++)
        {
            var piece = line[k - 1].DistanceTo(line[k]);
            var parts = Math.Max(1, (int)Math.Ceiling(piece / step));
            for (var j = 1; j <= parts; j++)
            {
                var t = (double)j / parts;
                points.Add(new MapPoint(line[k - 1].X + t * (line[k].X - line[k - 1].X), line[k - 1].Z + t * (line[k].Z - line[k - 1].Z)));
                alongs.Add(alongs[^1] + piece / parts);
            }
        }
        return (points, alongs.ToArray());
    }

    /// <summary>
    /// The holding point for a departure: among the entries within 150 m of the one nearest the
    /// start of the runway, the one the aircraft reaches first - a taxiway on each side of the
    /// threshold is common, and the near one is the one a controller would give.
    /// </summary>
    public static Plan ToHoldingPoint(TaxiAirfield field, MapPoint aircraft, TaxiRunway runway, double departureHeading)
    {
        if (field.Network is not { } network) return Plan.Failed("no taxi network for this airfield");

        var entries = Entries(network, runway, field.Runways);
        if (entries.Count == 0) return Plan.Failed("no taxiway found that leads onto this runway");

        var nearestStart = entries.Min(x => Math.Max(0, runway.FromStart(x.Point, departureHeading)));
        var candidates = entries.Where(x => Math.Max(0, runway.FromStart(x.Point, departureHeading)) <= nearestStart + 150).ToList();

        Plan? best = null;
        foreach (var entry in candidates)
        {
            var plan = Route(field, aircraft, new TaxiNetwork.Snap(entry.Edge, entry.Point, 0, entry.AlongEdge), entry.Point);
            if (plan.Ok && (best == null || plan.Length < best.Length)) best = plan;
        }
        return best ?? Plan.Failed("the holding point cannot be reached from here on the taxiways");
    }

    /// <summary>
    /// The way to the nearest free stand for airplanes, by taxi distance. Used after landing.
    /// </summary>
    public static (Plan Plan, TaxiStand? Stand) ToParking(TaxiAirfield field, MapPoint aircraft)
    {
        if (field.Network is not { } network) return (Plan.Failed("no taxi network for this airfield"), null);

        var free = field.Stands.Where(s => s.ForAirplanes && !s.Occupied)
            .OrderBy(s => s.Position.DistanceTo(aircraft))
            .Take(12)   // routing to every stand of a big base is wasted work; the nearest dozen by air contain the nearest by road
            .ToList();
        if (free.Count == 0) return (Plan.Failed("no free stand for airplanes"), null);

        var runwayEdges = LayoutOf(network, field.Runways).RunwayEdges;
        (Plan Plan, TaxiStand? Stand) best = (Plan.Failed("no free stand can be reached on the taxiways"), null);
        foreach (var stand in free)
        {
            var snap = network.SnapTo(stand.Position, 60, e => !runwayEdges.Contains(e));
            if (snap == null) continue;
            var plan = Route(field, aircraft, snap, stand.Position);
            if (plan.Ok && (best.Stand == null || plan.Length < best.Plan.Length)) best = (plan, stand);
        }
        return best;
    }

    /// <summary>The route from the aircraft to a point on the network, with its turns and crossings.</summary>
    public static Plan Route(TaxiAirfield field, MapPoint aircraft, TaxiNetwork.Snap goal, MapPoint destination)
    {
        if (field.Network is not { } network) return Plan.Failed("no taxi network for this airfield");

        var layout = LayoutOf(network, field.Runways);
        bool Usable(TaxiNetwork.Edge e) => !layout.RunwayEdges.Contains(e);

        var start = network.SnapTo(aircraft, SnapRadius, Usable);
        if (start == null) return Plan.Failed($"the aircraft is more than {SnapRadius:0} m from any taxiway");

        var way = network.Route(start, goal, Usable);
        if (way == null) return Plan.Failed("no connection on the taxiways");

        var line = way.Line;
        return new Plan(line, way.Length, Turns(network, line, way.Nodes, way.NodeIndices), Crossings(line, layout.Zones), destination);
    }

    /// <summary>
    /// The turns along a route: at every junction passed, the change of direction between the
    /// line 25 m before and 25 m after it. Bends on a taxiway without a junction are just following
    /// it and are not called. <paramref name="indices"/> says where in the line each node is passed.
    /// </summary>
    public static List<Turn> Turns(TaxiNetwork network, List<MapPoint> line, List<int> nodes, List<int> indices)
    {
        var turns = new List<Turn>();
        if (line.Count < 3) return turns;

        var cumulative = Cumulative(line);
        for (var n = 0; n < nodes.Count && n < indices.Count; n++)
        {
            if (network.Degree(nodes[n]) < 3) continue;

            var index = Math.Clamp(indices[n], 0, line.Count - 1);
            var position = line[index];
            var at = cumulative[index];
            var before = PointAt(line, cumulative, at - 25);
            var after = PointAt(line, cumulative, at + 25);
            if (before.DistanceTo(position) < 5 || after.DistanceTo(position) < 5) continue;   // at the very start or end

            var change = SignedDifference(before.BearingTo(position), position.BearingTo(after));
            if (Math.Abs(change) >= TurnThresholdDegrees)
                turns.Add(new Turn(at, change < 0, Math.Abs(change)));
        }
        return turns.OrderBy(t => t.At).ToList();
    }

    /// <summary>
    /// Every runway the route gets onto, with where to hold short (the hold line, before it). One
    /// crossing is one crossing: the route has to get clear of the hold line again before it can
    /// cross the same runway another time. A route that starts on a runway is leaving it - that is
    /// no crossing. The line is sampled every 5 m, so one long straight segment across a runway is
    /// seen too.
    /// </summary>
    public static List<Crossing> Crossings(List<MapPoint> line, IReadOnlyList<RunwayZone> zones)
    {
        var crossings = new List<Crossing>();
        if (line.Count < 2) return crossings;

        var (points, alongs) = Densify(line, 5);
        foreach (var zone in zones)
        {
            var hold = zone.Runway.HoldDistance;
            var d = points.Select(p => zone.DistanceTo(p)).ToArray();
            var inside = zone.Contains(points[0]);
            var armed = !inside;
            for (var i = 1; i < points.Count; i++)
            {
                if (d[i] >= hold) armed = true;
                var nowInside = zone.Contains(points[i]);
                if (nowInside && !inside && armed)
                {
                    crossings.Add(new Crossing(zone.Runway, HoldLineBefore(alongs, d, i, hold)));
                    armed = false;
                }
                inside = nowInside;
            }
        }
        return crossings.OrderBy(c => c.HoldAt).ToList();
    }

    /// <summary>
    /// Where the route, coming up to sample <paramref name="onRunway"/>, passes the hold line -
    /// interpolated between samples. 0 when it started inside the hold line.
    /// </summary>
    internal static double HoldLineBefore(double[] alongs, double[] d, int onRunway, double hold)
    {
        for (var j = onRunway - 1; j >= 0; j--)
        {
            if (d[j] < hold) continue;
            return Cross(alongs, d, j, j + 1, hold);
        }
        return 0;
    }

    internal static double[] Cumulative(List<MapPoint> line)
    {
        var sums = new double[line.Count];
        for (var i = 1; i < line.Count; i++) sums[i] = sums[i - 1] + line[i - 1].DistanceTo(line[i]);
        return sums;
    }

    internal static MapPoint PointAt(List<MapPoint> line, double[] cumulative, double at)
    {
        if (at <= 0) return line[0];
        for (var i = 1; i < line.Count; i++)
        {
            if (cumulative[i] >= at)
            {
                var piece = cumulative[i] - cumulative[i - 1];
                var t = piece < 1e-9 ? 0 : (at - cumulative[i - 1]) / piece;
                return new MapPoint(line[i - 1].X + t * (line[i].X - line[i - 1].X), line[i - 1].Z + t * (line[i].Z - line[i - 1].Z));
            }
        }
        return line[^1];
    }

    /// <summary>From one heading to another, -180 (left) to +180 (right).</summary>
    internal static double SignedDifference(double from, double to) => ((to - from) % 360 + 540) % 360 - 180;
}
