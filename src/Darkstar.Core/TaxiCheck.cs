using System.Globalization;
using System.Net;
using System.Text;

namespace Darkstar;

/// <summary>
/// <c>Darkstar.exe --taxi-check</c>: what the bot can make of the taxi networks of the map that is
/// running, before any pilot asks for taxi. For every airfield it says whether a network was found,
/// how well it matches, and works out sample routes - from a few stands to the holding point of
/// each runway direction, and from there back to a free stand - with the sentence a pilot would
/// hear. Everything goes into one HTML page with a drawing per airfield, so the routes can be
/// checked by eye: a route across the grass is a misread file, and that is the point of looking.
/// </summary>
public static class TaxiCheck
{
    /// <summary>One airfield's result, for the summary table and the tests.</summary>
    public sealed record FieldResult(TaxiAirfield Field, int RoutesTried, int RoutesFound, List<string> Lines,
        TaxiPlanner.Plan? Sample, MapPoint? SampleStart)
    {
        /// <summary>Every route found, drawn thin under the sample so a wrong one stands out.</summary>
        public List<TaxiPlanner.Plan> Routes { get; init; } = new();
    }

    /// <summary>The sentence the tower would say for a plan - the wording requests will use.</summary>
    public static string Clearance(string designator, TaxiPlanner.Plan plan, double declination)
    {
        var parts = new List<string> { $"taxi to holding point runway {designator}", $"{Round(plan.Length)} meters" };
        if (plan.Turns.Count > 0)
        {
            var first = plan.Turns[0];
            parts.Add($"first turn {(first.Left ? "left" : "right")} in {Round(first.At)} meters");
        }
        foreach (var crossing in plan.Crossings)
            parts.Add($"hold short runway {Designator(crossing.Runway, crossing.Runway.TrueHeading, declination)} in {Round(crossing.HoldAt)} meters");
        return string.Join(", ", parts) + ".";
    }

    /// <summary>Distances as spoken: to 50 m, at least 50.</summary>
    public static int Round(double meters) => Math.Max(50, (int)(Math.Round(meters / 50.0) * 50));

    /// <summary>The runway end designator for a direction, the way the ATIS names it.</summary>
    public static string Designator(TaxiRunway runway, double heading, double declination) =>
        DcsAirfieldService.DesignatorFor(DcsIntelService.NormalizeBearing(heading - declination), runway.Name);

    /// <summary>Checks one airfield. Pure: everything it needs is in the airfield.</summary>
    public static FieldResult CheckField(TaxiAirfield field, double declination)
    {
        var lines = new List<string>();
        if (field.Network is not { } network)
        {
            lines.Add("No taxi network matched this airfield.");
            return new FieldResult(field, 0, 0, lines, null, null);
        }

        var onNodes = field.Stands.Count(s => network.Nodes.Any(n => n.DistanceTo(s.Position) < 1));
        lines.Add($"Network {Path.GetFileName(network.Source)}: {network.Nodes.Count} nodes, {network.Edges.Count} taxi lines, " +
                  $"match score {field.MatchScore}; {onNodes} of {field.Stands.Count} stands sit on a node.");
        if (network.Stats is { } stats)
            lines.Add($"Joined by geometry: {stats.Lines} lines in the file, {stats.HeaderMismatches} whose header names other nodes than their ends, " +
                      $"{stats.AddedNodes} junctions without a node, {stats.TeeSplits} T-junctions, {stats.Dropped} lines touching nothing.");
        var layout = TaxiPlanner.LayoutOf(network, field.Runways);
        foreach (var zone in layout.Zones)
            lines.Add($"Runway {zone.Runway.Name}: {zone.Lines} runway lines, " +
                      $"running {-(zone.AlongMin + zone.Runway.Length / 2):0} m and {zone.AlongMax - zone.Runway.Length / 2:0} m past the two ends DCS reports, " +
                      $"{TaxiPlanner.Entries(network, zone.Runway, field.Runways).Count} holding points.");

        // A few stands spread over the field, so one dead corner does not pass for the whole.
        var airplaneStands = field.Stands.Where(s => s.ForAirplanes).OrderBy(s => s.Index).ToList();
        var samples = new[] { 0, airplaneStands.Count / 2, airplaneStands.Count - 1 }
            .Where(i => i >= 0 && i < airplaneStands.Count).Distinct().Select(i => airplaneStands[i]).ToList();
        if (samples.Count == 0) lines.Add("No stand for airplanes reported - routes start from the airfield centre instead.");

        int tried = 0, found = 0;
        TaxiPlanner.Plan? sample = null;
        MapPoint? sampleStart = null;
        var routes = new List<TaxiPlanner.Plan>();

        foreach (var runway in field.Runways)
        {
            foreach (var heading in new[] { runway.TrueHeading, DcsIntelService.NormalizeBearing(runway.TrueHeading + 180) })
            {
                var designator = Designator(runway, heading, declination);
                var starts = samples.Count > 0 ? samples.Select(s => (s.Position, $"stand {s.Index}")).ToList()
                                               : new List<(MapPoint, string)> { (field.Center, "centre") };
                foreach (var (start, label) in starts)
                {
                    tried++;
                    var plan = TaxiPlanner.ToHoldingPoint(field, start, runway, heading);
                    if (plan.Ok)
                    {
                        found++;
                        routes.Add(plan);
                        sample ??= plan;
                        sampleStart ??= start;
                        lines.Add($"Runway {designator} from {label}: {Clearance(designator, plan, declination)}");
                    }
                    else
                    {
                        lines.Add($"Runway {designator} from {label}: NO ROUTE - {plan.Problem}.");
                    }
                }

                // After landing on it: from that end's holding point back to a free stand.
                var entries = TaxiPlanner.Entries(network, runway, field.Runways);
                if (entries.Count > 0)
                {
                    var far = entries.OrderByDescending(e => runway.FromStart(e.Point, heading)).First();
                    var (park, stand) = TaxiPlanner.ToParking(field, far.Point);
                    lines.Add(park.Ok && stand != null
                        ? $"Landed on {designator}, vacated at the far end: taxi to parking, stand {stand.Index}, {Round(park.Length)} meters" +
                          (park.Turns.Count > 0 ? $", first turn {(park.Turns[0].Left ? "left" : "right")} in {Round(park.Turns[0].At)} meters." : ".")
                        : $"Landed on {designator}: NO ROUTE TO PARKING - {park.Problem}.");
                }
            }
        }

        if (field.Runways.Count == 0) lines.Add("DCS reported no runways for this airfield.");
        return new FieldResult(field, tried, found, lines, sample, sampleStart) { Routes = routes };
    }

    /// <summary>The whole report as an HTML page, a drawing per airfield with a network.</summary>
    public static string Html(DcsTaxiService.Snapshot snapshot, IReadOnlyList<FieldResult> results, string version)
    {
        string E(string s) => WebUtility.HtmlEncode(s);
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><title>Darkstar taxi check</title><style>")
            .Append("body{font:14px system-ui,sans-serif;margin:24px;background:#14171a;color:#e6e6e6}h1{font-size:20px}")
            .Append("h2{font-size:16px;margin-top:32px}table{border-collapse:collapse}td,th{padding:3px 10px;border-bottom:1px solid #333;text-align:left}")
            .Append(".bad{color:#ff8a65}.ok{color:#9ccc65}.part{color:#ffd54f}svg{background:#1d2226;border:1px solid #333;margin:8px 0}")
            .Append("ul{margin:4px 0}code{color:#b0bec5}</style></head><body>");
        html.Append($"<h1>Darkstar taxi check — {E(snapshot.Theatre)}</h1>");
        html.Append($"<p>Darkstar {E(version)}, {DateTime.Now:yyyy-MM-dd HH:mm}. ");
        html.Append(snapshot.Dcs == null ? "<span class=\"bad\">No DCS installation found.</span>"
                                         : $"DCS: <code>{E(snapshot.Dcs.Folder)}</code> ({E(snapshot.Dcs.How)}).");
        html.Append($" Taxi network files: {snapshot.NetworkFiles}, unreadable: {snapshot.UnreadableFiles}. ");
        html.Append($"Magnetic declination: {snapshot.Declination.ToString("0.0", CultureInfo.InvariantCulture)}°.</p>");
        foreach (var problem in snapshot.Problems) html.Append($"<p class=\"bad\">{E(problem)}</p>");

        html.Append("<table><tr><th>Airfield</th><th>Network</th><th>Routes</th></tr>");
        foreach (var r in results)
        {
            var state = r.Field.Network == null ? ("bad", "none") : r.RoutesFound == r.RoutesTried && r.RoutesTried > 0 ? ("ok", "all") : r.RoutesFound > 0 ? ("part", "some") : ("bad", "none");
            html.Append($"<tr><td><a href=\"#{Anchor(r.Field.Name)}\" style=\"color:inherit\">{E(r.Field.Name)}</a></td>")
                .Append($"<td>{(r.Field.Network == null ? "<span class=\"bad\">not found</span>" : $"score {r.Field.MatchScore}")}</td>")
                .Append($"<td class=\"{state.Item1}\">{r.RoutesFound} of {r.RoutesTried} ({state.Item2})</td></tr>");
        }
        html.Append("</table>");

        foreach (var r in results)
        {
            html.Append($"<h2 id=\"{Anchor(r.Field.Name)}\">{E(r.Field.Name)}</h2><ul>");
            foreach (var line in r.Lines) html.Append($"<li>{E(line)}</li>");
            html.Append("</ul>");
            if (r.Field.Network != null) html.Append(Svg(r.Field, r.Sample, r.SampleStart, r.Routes));
        }

        if (snapshot.DcsLooked.Count > 0)
        {
            html.Append("<h2>Where DCS was looked for</h2><ul>");
            foreach (var place in snapshot.DcsLooked) html.Append($"<li><code>{E(place)}</code></li>");
            html.Append("</ul>");
        }
        return html.Append("</body></html>").ToString();
    }

    /// <summary>
    /// A drawing of one airfield: taxi lines grey, lines along a runway dark red, runways as strips,
    /// stands as dots, holding points orange, the sample route blue from a green start.
    /// North is up.
    /// </summary>
    public static string Svg(TaxiAirfield field, TaxiPlanner.Plan? route, MapPoint? start, IReadOnlyList<TaxiPlanner.Plan>? others = null)
    {
        var network = field.Network!;
        var layout = TaxiPlanner.LayoutOf(network, field.Runways);
        var points = network.Nodes.Concat(network.Edges.SelectMany(e => e.Line)).ToList();
        double minX = points.Min(p => p.X) - 100, maxX = points.Max(p => p.X) + 100;
        double minZ = points.Min(p => p.Z) - 100, maxZ = points.Max(p => p.Z) + 100;
        var scale = 900 / Math.Max(maxX - minX, maxZ - minZ);
        int width = (int)Math.Ceiling((maxZ - minZ) * scale), height = (int)Math.Ceiling((maxX - minX) * scale);

        string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        string Px(MapPoint p) => $"{F((p.Z - minZ) * scale)},{F((maxX - p.X) * scale)}";
        string Line(IEnumerable<MapPoint> line) => string.Join(" ", line.Select(Px));

        var svg = new StringBuilder($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{width}\" height=\"{height}\" viewBox=\"0 0 {width} {height}\">");

        foreach (var runway in field.Runways)
        {
            var rad = runway.TrueHeading * Math.PI / 180;
            double ax = Math.Cos(rad), az = Math.Sin(rad), nx = -az, nz = ax;
            MapPoint Corner(double along, double across) =>
                new(runway.Center.X + along * ax + across * nx, runway.Center.Z + along * az + across * nz);
            var corners = new[] { Corner(-runway.Length / 2, -runway.Width / 2), Corner(runway.Length / 2, -runway.Width / 2),
                                  Corner(runway.Length / 2, runway.Width / 2), Corner(-runway.Length / 2, runway.Width / 2) };
            svg.Append($"<polygon points=\"{Line(corners)}\" fill=\"#3a3f44\" stroke=\"#6d7378\" stroke-width=\"1\"/>");

            // Where the network's runway runs past the ends DCS reports: dashed.
            var zone = layout.ZoneOf(runway);
            var stretched = new[] { Corner(zone.AlongMin, -runway.Width / 2), Corner(zone.AlongMax, -runway.Width / 2),
                                    Corner(zone.AlongMax, runway.Width / 2), Corner(zone.AlongMin, runway.Width / 2) };
            svg.Append($"<polygon points=\"{Line(stretched)}\" fill=\"none\" stroke=\"#6d7378\" stroke-width=\"1\" stroke-dasharray=\"4 3\"/>");
        }

        foreach (var edge in network.Edges)
        {
            var onRunway = layout.RunwayEdges.Contains(edge);
            svg.Append($"<polyline points=\"{Line(edge.Line)}\" fill=\"none\" stroke=\"{(onRunway ? "#8d3b3b" : "#8a939b")}\" stroke-width=\"1.5\"/>");
        }

        foreach (var stand in field.Stands)
            svg.Append($"<circle cx=\"{F((stand.Position.Z - minZ) * scale)}\" cy=\"{F((maxX - stand.Position.X) * scale)}\" r=\"2.5\" " +
                       $"fill=\"{(stand.Occupied ? "#666" : stand.ForAirplanes ? "#e0e0e0" : "#90a4ae")}\"><title>stand {stand.Index}, type {stand.Type}</title></circle>");

        foreach (var runway in field.Runways)
            foreach (var entry in TaxiPlanner.Entries(network, runway, field.Runways))
                svg.Append($"<circle cx=\"{F((entry.Point.Z - minZ) * scale)}\" cy=\"{F((maxX - entry.Point.X) * scale)}\" r=\"4\" fill=\"none\" stroke=\"#ffa726\" stroke-width=\"2\"/>");

        foreach (var other in others ?? Array.Empty<TaxiPlanner.Plan>())
            if (!ReferenceEquals(other, route))
                svg.Append($"<polyline points=\"{Line(other.Line)}\" fill=\"none\" stroke=\"#42a5f5\" stroke-opacity=\"0.35\" stroke-width=\"2\"/>");

        if (route is { Ok: true })
        {
            svg.Append($"<polyline points=\"{Line(route.Line)}\" fill=\"none\" stroke=\"#42a5f5\" stroke-width=\"3.5\" stroke-linejoin=\"round\"/>");
            if (start is { } s)
                svg.Append($"<circle cx=\"{F((s.Z - minZ) * scale)}\" cy=\"{F((maxX - s.X) * scale)}\" r=\"6\" fill=\"#66bb6a\"/>");
            var cumulative = TaxiPlanner.Cumulative(route.Line);
            foreach (var turn in route.Turns)
            {
                var at = TaxiPlanner.PointAt(route.Line, cumulative, turn.At);
                svg.Append($"<text x=\"{F((at.Z - minZ) * scale + 6)}\" y=\"{F((maxX - at.X) * scale - 6)}\" fill=\"#90caf9\" font-size=\"12\">{(turn.Left ? "L" : "R")}</text>");
            }
            foreach (var crossing in route.Crossings)
            {
                var at = TaxiPlanner.PointAt(route.Line, cumulative, crossing.HoldAt);
                svg.Append($"<circle cx=\"{F((at.Z - minZ) * scale)}\" cy=\"{F((maxX - at.X) * scale)}\" r=\"5\" fill=\"#ef5350\"><title>hold short runway {crossing.Runway.Name}</title></circle>");
            }
        }

        return svg.Append("</svg>").ToString();
    }

    private static string Anchor(string name) =>
        "f-" + new string(name.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
}
