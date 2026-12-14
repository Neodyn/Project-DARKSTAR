namespace Darkstar;

/// <summary>
/// Working out a taxi route on DCS's network without names: from where the aircraft is to the
/// holding point of the runway in use, or to a free stand - with the turns on the way and every
/// runway it crosses. What a controller says with names ("via Alpha, Bravo") becomes what can be
/// said without them: the distance, the turns in order, where to hold short.
///
/// THE HOLDING POINT IS DRAWN, NOT READ: DCS's networks have no marking for it. It is where a
/// taxiway leading onto the runway comes within <see cref="TaxiRunway.HoldDistance"/> of the
/// centreline - and for a departure the one nearest the start of the runway, so the whole length is
/// available, like a full-length departure would be cleared.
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

    /// <summary>Whether an edge lies along a runway - every point on the strip - and so is no taxiway.</summary>
    public static bool IsRunwayEdge(TaxiNetwork.Edge edge, IReadOnlyList<TaxiRunway> runways) =>
        runways.Any(r => edge.Line.All(p => r.Covers(p, 10)));

    /// <summary>
    /// Every place a taxiway reaches the hold line of a runway, coming from outside. Taxiways that
    /// only pass alongside (never reaching the strip) are not entries.
    /// </summary>
    public static List<Entry> Entries(TaxiNetwork network, TaxiRunway runway, IReadOnlyList<TaxiRunway> allRunways)
    {
        var entries = new List<Entry>();
        var hold = runway.HoldDistance;

        for (var e = 0; e < network.Edges.Count; e++)
        {
            var edge = network.Edges[e];
            if (IsRunwayEdge(edge, allRunways)) continue;
            if (!edge.Line.Any(p => runway.Covers(p, 10))) continue;   // never gets onto this runway

            double along = 0;
            for (var k = 1; k < edge.Line.Length; k++)
            {
                MapPoint a = edge.Line[k - 1], b = edge.Line[k];
                var piece = a.DistanceTo(b);
                double da = runway.Across(a) - hold, db = runway.Across(b) - hold;

                // Crossing the hold line, within the runway's length (plus a little for a taxiway
                // meeting the very end).
                if (Math.Sign(da) != Math.Sign(db) && piece > 0.01)
                {
                    var t = da / (da - db);
                    var point = new MapPoint(a.X + t * (b.X - a.X), a.Z + t * (b.Z - a.Z));
                    if (Math.Abs(runway.Along(point)) <= runway.Length / 2 + 60 &&
                        !entries.Any(x => x.Point.DistanceTo(point) < 30))
                        entries.Add(new Entry(runway, e, along + t * piece, point));
                }
                along += piece;
            }
        }
        return entries;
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

        (Plan Plan, TaxiStand? Stand) best = (Plan.Failed("no free stand can be reached on the taxiways"), null);
        foreach (var stand in free)
        {
            var snap = network.SnapTo(stand.Position, 60, e => !IsRunwayEdge(e, field.Runways));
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

        bool Usable(TaxiNetwork.Edge e) => !IsRunwayEdge(e, field.Runways);

        var start = network.SnapTo(aircraft, SnapRadius, Usable);
        if (start == null) return Plan.Failed($"the aircraft is more than {SnapRadius:0} m from any taxiway");

        var way = network.Route(start, goal, Usable);
        if (way == null) return Plan.Failed("no connection on the taxiways");

        var line = way.Line;
        return new Plan(line, way.Length, Turns(network, line, way.Nodes), Crossings(line, field.Runways), destination);
    }

    /// <summary>
    /// The turns along a route: at every junction passed, the change of direction between the
    /// line 25 m before and 25 m after it. Bends on a taxiway without a junction are just following
    /// it and are not called.
    /// </summary>
    public static List<Turn> Turns(TaxiNetwork network, List<MapPoint> line, List<int> nodes)
    {
        var turns = new List<Turn>();
        if (line.Count < 3) return turns;

        var cumulative = Cumulative(line);
        foreach (var node in nodes)
        {
            if (network.Degree(node) < 3) continue;

            var position = network.Nodes[node];
            var index = Enumerable.Range(0, line.Count).OrderBy(i => line[i].DistanceTo(position)).First();
            if (line[index].DistanceTo(position) > 5) continue;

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

    /// <summary>Every runway the route gets onto, with where to hold short (the hold line, before it).</summary>
    public static List<Crossing> Crossings(List<MapPoint> line, IReadOnlyList<TaxiRunway> runways)
    {
        var crossings = new List<Crossing>();
        if (line.Count < 2) return crossings;

        var cumulative = Cumulative(line);
        foreach (var runway in runways)
        {
            var onIt = false;
            for (var i = 0; i < line.Count; i++)
            {
                var covered = runway.Covers(line[i]);
                if (covered && !onIt)
                    crossings.Add(new Crossing(runway, HoldLineBefore(line, cumulative, i, runway)));
                onIt = covered;
            }
        }
        return crossings.OrderBy(c => c.HoldAt).ToList();
    }

    /// <summary>
    /// Where the route, coming up to point <paramref name="onRunway"/>, crosses the runway's hold
    /// line - interpolated within the segment, not rounded to a vertex: a taxiway line can be one
    /// straight segment from a ramp 300 m away right onto the runway.
    /// </summary>
    internal static double HoldLineBefore(List<MapPoint> line, double[] cumulative, int onRunway, TaxiRunway runway)
    {
        var hold = runway.HoldDistance;
        for (var j = onRunway - 1; j >= 0; j--)
        {
            double outer = runway.Across(line[j]), inner = runway.Across(line[j + 1]);
            if (outer < hold) continue;   // still inside the hold line: further back

            // Across is piecewise linear; between these two points it falls from outer to inner.
            var t = outer - inner < 1e-9 ? 0 : (outer - hold) / (outer - inner);
            return cumulative[j] + Math.Clamp(t, 0, 1) * (cumulative[j + 1] - cumulative[j]);
        }
        return 0;   // started inside the hold line: hold where it is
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
