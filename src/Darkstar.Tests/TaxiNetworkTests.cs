using System.Text;
using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// The taxi network (TaxiNetwork, TaxiPlanner, TaxiData, DcsInstall, TaxiCheck) on a small
/// airfield built here: one runway 09/27, a parallel taxiway south of it with a connector at each
/// end and one in the middle, a ramp across the runway to the north, two stands. Real .rn4 files
/// belong to Eagle Dynamics and are never in this repository, so the file is written here in the
/// layout the reader expects - which also pins that layout down.
/// </summary>
internal static class TaxiNetworkTests
{
    private const double X0 = -300_000, Z0 = 600_000;
    private static MapPoint P(double north, double east) => new(X0 + north, Z0 + east);

    public static void Run()
    {
        var nodes = new[]
        {
            P(-300, -600), P(-200, -600), P(-200, -1400), P(0, -1400), P(-200, 1400),
            P(0, 1400), P(-200, 0), P(0, 0), P(300, 0), P(-300, -500),
        };
        var edges = new (int A, int B, MapPoint[] Line)[]
        {
            (1, 0, new[] { P(-200, -600), P(-300, -600) }),                 // stand A
            (2, 1, new[] { P(-200, -1400), P(-200, -1000), P(-200, -600) }), // taxiway, west part
            (1, 6, new[] { P(-200, -600), P(-200, 0) }),
            (6, 4, new[] { P(-200, 0), P(-200, 1400) }),
            (2, 3, new[] { P(-200, -1400), P(0, -1400) }),                  // west connector
            (5, 4, new[] { P(0, 1400), P(-200, 1400) }),                    // east connector, stored from the runway side
            (3, 7, new[] { P(0, -1400), P(0, 0) }),                         // along the runway
            (7, 5, new[] { P(0, 0), P(0, 1400) }),                          // along the runway
            (6, 7, new[] { P(-200, 0), P(0, 0) }),                          // middle connector
            (7, 8, new[] { P(0, 0), P(300, 0) }),                           // across to the north ramp
            (9, 1, new[] { P(-300, -500), P(-250, -550), P(-200, -600) }),  // stand B
        };

        Section("Reading a .rn4 file");

        var network = TaxiNetwork.Read(Rn4(nodes, edges));
        Check("every node and taxi line comes back", network is { Nodes.Count: 10, Edges.Count: 11 },
            network == null ? "null" : $"{network.Nodes.Count} nodes, {network.Edges.Count} edges");
        Check("at the right place", network != null && network.Nodes.Zip(nodes).All(x => x.First.DistanceTo(x.Second) < 1e-6));
        Check("garbage is no network, not an exception", TaxiNetwork.Read(Encoding.ASCII.GetBytes(new string('x', 4000))) == null);
        Check("nor is an empty file", TaxiNetwork.Read(new byte[300]) == null);
        if (network == null) return;

        var runway = new TaxiRunway("09", P(0, 0), 90, 3000, 45);
        var field = new TaxiAirfield
        {
            Name = "Testfield",
            Center = P(0, 0),
            Runways = new List<TaxiRunway> { runway },
            Stands = new List<TaxiStand> { new(1, 104, P(-300, -600), false), new(2, 104, P(-300, -500), true) },
            Network = network,
        };

        Section("Runways are not taxiways");

        var layout = TaxiPlanner.LayoutOf(network, field.Runways);
        var runwayEdges = Enumerable.Range(0, network.Edges.Count).Where(i => layout.RunwayEdges.Contains(network.Edges[i])).ToList();
        Eq("the two lines along the runway are recognised", string.Join(",", runwayEdges), "6,7");
        var entries = TaxiPlanner.Entries(network, runway, field.Runways);
        Eq("four taxiways reach it: both ends, the middle from the south, the north ramp", entries.Count.ToString(), "4");
        Check("each holding point on the hold line, 62.5 m from the centreline",
            entries.All(e => Math.Abs(runway.Across(e.Point) - 62.5) < 0.5), string.Join(" ", entries.Select(e => runway.Across(e.Point).ToString("0.0"))));

        Section("To the holding point");

        void Route(string name, TaxiAirfield f, MapPoint from, double heading, double length, string turns, string crossings, double holdAlong)
        {
            var plan = TaxiPlanner.ToHoldingPoint(f, from, runway, heading);
            Check($"{name}: a route", plan.Ok, plan.Problem);
            if (!plan.Ok) return;
            Check($"{name}: {length} m", Math.Abs(plan.Length - length) < 1, plan.Length.ToString("0.0"));
            Eq($"{name}: the turns", string.Join(" ", plan.Turns.Select(t => $"{(t.Left ? "L" : "R")}@{t.At:0}")), turns);
            Eq($"{name}: runways to hold short of", string.Join(" ", plan.Crossings.Select(c => $"{c.Runway.Name}@{c.HoldAt:0}")), crossings);
            Check($"{name}: ends at the hold line at the right end", Math.Abs(runway.Along(plan.Line[^1]) - holdAlong) < 1 && Math.Abs(runway.Across(plan.Line[^1]) - 62.5) < 1,
                $"{runway.Along(plan.Line[^1]):0} / {runway.Across(plan.Line[^1]):0}");
            double drawn = 0;
            for (var i = 1; i < plan.Line.Count; i++) drawn += plan.Line[i - 1].DistanceTo(plan.Line[i]);
            Check($"{name}: the line drawn is as long as the route reported", Math.Abs(drawn - plan.Length) < 1, $"{drawn:0.0}");
        }

        Route("runway 09 from stand 1", field, P(-300, -600), 90, 1037.5, "L@100", "", -1400);
        Route("runway 27 from stand 1", field, P(-300, -600), 270, 2237.5, "R@100", "", 1400);
        Route("runway 09 from the north ramp - across the runway", field, P(300, 0), 90, 2037.5, "R@500", "09@238", -1400);
        Route("runway 09 from stand 2 - a turn of 45 degrees is still a turn", field, P(-300, -500), 90, 1078.9, "L@141", "", -1400);

        // The same airfield with every line stored the other way round: DCS's files do both.
        var swapped = TaxiNetwork.Read(Rn4(nodes, edges.Select(e => (e.B, e.A, e.Line)).ToArray()));
        var swappedField = new TaxiAirfield { Name = "Swapped", Center = P(0, 0), Runways = field.Runways, Stands = field.Stands, Network = swapped };
        Route("stored the other way round: the same route", swappedField, P(300, 0), 90, 2037.5, "R@500", "09@238", -1400);

        // DCS stores one point beyond each end of a line, not on it (spline handles) - at
        // Krasnodar-Center 100 m out. A route through it would jump there and back.
        var farHandle = TaxiNetwork.Read(Rn4(nodes, edges, firstHandle: 100));
        Route("a handle 100 m out is not part of the way", new TaxiAirfield { Name = "Handles", Center = P(0, 0), Runways = field.Runways, Stands = field.Stands, Network = farHandle },
            P(-300, -600), 90, 1037.5, "L@100", "", -1400);
        Check("lines as DCS stores them: none misread, all on their nodes", network.Stats is { Misread: 0, FarFromNodes: 0 }, $"{network.Stats}");

        // Vaziani: the 11 m that join the runway end to the rest came with a header that cannot be
        // right. Attached by its geometry, the route is the same as with the right header.
        var wrongHeader = TaxiNetwork.Read(Rn4(nodes, edges.Select((e, i) => i == 8 ? (2, 4, e.Line) : e).ToArray()));
        Check("a line whose header cannot be right is attached where it really is", wrongHeader?.Stats is { Reattached: 1, Misread: 0 }, $"{wrongHeader?.Stats}");
        Route("and the route through it is the same", new TaxiAirfield { Name = "Reattached", Center = P(0, 0), Runways = field.Runways, Stands = field.Stands, Network = wrongHeader },
            P(300, 0), 90, 2037.5, "R@500", "09@238", -1400);

        // A line much shorter than the straight way between its nodes, fitting no nodes either, is a
        // misread (DCS-ATC issue #62).
        var shortcut = TaxiNetwork.Read(Rn4(nodes, edges.Append((2, 4, new[] { P(-200, -1400), P(-150, -1400) })).ToArray()));
        // Sas Al Nakheel: a node on a slope has a tilted orientation, and the reader used to skip it -
        // every node after it got the number of the next one, and 131 lines named the wrong nodes.
        var sloped = TaxiNetwork.Read(Rn4(nodes, edges, tiltedNodes: new[] { 4, 7 }));
        Check("tilted nodes are read too, and counted", sloped is { Nodes.Count: 10 } && sloped.Stats?.Read?.TiltedNodes == 2 &&
            sloped.Nodes.Zip(nodes).All(x => x.First.DistanceTo(x.Second) < 1e-6), $"{sloped?.Nodes.Count} nodes, {sloped?.Stats?.Read?.TiltedNodes} tilted");
        Check("so no line names the wrong nodes", sloped?.Stats is { Misread: 0, FarFromNodes: 0, Reattached: 0 }, $"{sloped?.Stats}");

        // Sas Al Nakheel: the file's node numbers are off by one from some node on, against the nodes
        // read - here an extra node in the file at number 5. Lines naming nodes from 5 up name the
        // wrong ones; attached where they lie, the routes are the same.
        var extraNode = nodes.Take(5).Append(P(5000, 5000)).Concat(nodes.Skip(5)).ToArray();
        var shiftedField = new TaxiAirfield
        {
            Name = "Shifted", Center = P(0, 0), Runways = field.Runways, Stands = field.Stands,
            Network = TaxiNetwork.Read(Rn4(extraNode, edges)),
        };
        Check("lines naming possible but wrong nodes are attached where they lie",
            shiftedField.Network?.Stats is { Reattached: 8, FarFromNodes: 0, Misread: 0 } st && st.Reattachments.All(f => f.A - f.HeaderA is 0 or 1 && f.B - f.HeaderB is 0 or 1),
            $"{shiftedField.Network?.Stats}");
        Route("and the routes are the same", shiftedField, P(300, 0), 90, 2037.5, "R@500", "09@238", -1400);
        Route("all of them", shiftedField, P(-300, -600), 270, 2237.5, "R@100", "", 1400);

        var shearedFile = TaxiNetwork.Read(Rn4(nodes, edges, shearedNodes: new[] { 4 }));
        Check("a node whose frame is no clean rotation is read too (Sas Al Nakheel)",
            shearedFile is { Nodes.Count: 10 } && shearedFile.Stats?.Read?.ShearedNodes == 1 && shearedFile.Stats.Reattached == 0 &&
            shearedFile.Stats.Read.MissedNodes.Count == 0, $"{shearedFile?.Nodes.Count} nodes, {shearedFile?.Stats}");

        // A node the reader does not take shows as a gap in the node block, and what sits in it is
        // reported - Sas Al Nakheel has one, and this is how to find out why.
        var missing = TaxiNetwork.Read(Rn4(nodes, edges, brokenNodes: new[] { 6 }));
        Check("a node not taken is reported with what it looks like", missing?.Stats?.Read?.MissedNodes is [var only] &&
            only.Contains("after node 5", StringComparison.Ordinal) && only.Contains("row lengths 2/2/2", StringComparison.Ordinal),
            string.Join(" | ", missing?.Stats?.Read?.MissedNodes ?? Array.Empty<string>()));
        Check("and a file without one reports none", network.Stats?.Read?.MissedNodes.Count == 0);

        Check("a misread shortcut across the field is dropped", shortcut?.Stats is { Misread: 1 } && shortcut.Edges.Count == edges.Length, $"{shortcut?.Stats}");
        Check("and listed for the report, with its header and how far its ends are from any node",
            shortcut?.Stats?.Dropped is [{ HeaderA: 2, HeaderB: 4 } d] && Math.Abs(d.HeaderDistance - 2800) < 1 && d.EndToNearestNode > 10);
        Check("a file read without gaps reports none", network.Stats?.Read is { LineGaps.Count: 0, NodeGaps.Count: 0, LongLines.Count: 0 },
            $"{network.Stats?.Read?.LineGaps.Count} {network.Stats?.Read?.NodeGaps.Count} {network.Stats?.Read?.LongLines.Count}");

        // A line of more than 200 points is not read (the limit keeps the scan from taking garbage
        // for a line) - but it is reported, so a missing connection can be traced to it.
        var longLine = Enumerable.Range(0, 250).Select(i => P(-200, -1400 + i * 3.2)).ToArray();
        var withLong = TaxiNetwork.Read(Rn4(nodes, edges.Append((2, 1, longLine)).ToArray()));
        Check("a line over 200 points is reported, and nothing else is read from its points",
            withLong?.Stats?.Read is { LongLines: [{ Points: 252 }] } && withLong.Edges.Count == edges.Length,
            $"{withLong?.Stats?.Read?.LongLines.Count} long, {withLong?.Edges.Count} edges");

        Check("an aircraft far from any taxiway gets a reason, not a route",
            TaxiPlanner.ToHoldingPoint(field, P(2000, 2000), runway, 90).Problem?.Contains("from any taxiway", StringComparison.Ordinal) == true);
        Check("no network, no route", !TaxiPlanner.ToHoldingPoint(new TaxiAirfield { Runways = field.Runways }, P(0, 0), runway, 90).Ok);

        Section("Networks as DCS draws them");

        // Anapa: the network's runway line runs 300 m past both ends DCS reports, and the taxiways
        // join it only out there. It is still runway, and those joins are the holding points.
        var anapa = Field("Overrun",
            new[] { P(-300, 0), P(-200, 0), P(-200, -1800), P(0, -1800), P(0, 1800), P(-200, 1800) },
            new[]
            {
                (0, 1, new[] { P(-300, 0), P(-200, 0) }),
                (1, 2, new[] { P(-200, 0), P(-200, -1800) }),
                (1, 5, new[] { P(-200, 0), P(-200, 1800) }),
                (2, 3, new[] { P(-200, -1800), P(-100, -1800), P(0, -1800) }),
                (5, 4, new[] { P(-200, 1800), P(-100, 1800), P(0, 1800) }),
                (3, 4, new[] { P(0, -1800), P(0, -900), P(0, 0), P(0, 900), P(0, 1800) }),
            }, runway);
        var anapaLayout = TaxiPlanner.LayoutOf(anapa.Network!, anapa.Runways);
        Check("a runway line running past the ends is still runway", anapaLayout.RunwayEdges.Count == 1 &&
            Math.Abs(anapaLayout.ZoneOf(runway).AlongMin + 1800) < 1 && Math.Abs(anapaLayout.ZoneOf(runway).AlongMax - 1800) < 1);
        Route("taxiways joining beyond the ends: runway 09", anapa, P(-300, 0), 90, 2037.5, "L@100", "", -1800);
        Route("taxiways joining beyond the ends: runway 27", anapa, P(-300, 0), 270, 2037.5, "R@100", "", 1800);

        // Kobuleti: two aprons on either side, and the only way between them is over the runway's
        // overrun past its east end. That is runway, so it costs - but it is not forbidden: the
        // route goes there, holding short first.
        var aprons = Field("Aprons",
            new[] { P(300, 0), P(200, 0), P(200, 1560), P(0, 1560), P(0, 1620), P(-200, 1620), P(-200, -1500), P(0, -1500), P(0, 1500) },
            new[]
            {
                (0, 1, new[] { P(300, 0), P(200, 0) }),
                (1, 2, new[] { P(200, 0), P(200, 1560) }),
                (2, 3, new[] { P(200, 1560), P(0, 1560) }),
                (7, 8, new[] { P(0, -1500), P(0, 0), P(0, 1500) }),
                (8, 3, new[] { P(0, 1500), P(0, 1560) }),
                (3, 4, new[] { P(0, 1560), P(0, 1620) }),
                (4, 5, new[] { P(0, 1620), P(-200, 1620) }),
                (5, 6, new[] { P(-200, 1620), P(-200, -1500) }),
                (6, 7, new[] { P(-200, -1500), P(-100, -1500), P(0, -1500) }),
            }, runway);
        Check("the overrun past the end is runway", TaxiPlanner.LayoutOf(aprons.Network!, aprons.Runways).RunwayEdges.Count == 3);
        Route("from one apron to the other over the overrun, holding short", aprons, P(300, 0), 90, 5377.5, "L@1860", "09@1798", -1500);

        // Senaki: the apron reaches the taxiway only over a link between two nodes 7 m apart whose
        // points bunch up within 2 m - "shorter than half the distance", and it used to be dropped.
        var linkNodes = new[] { P(-300, 0), P(-200, 0), P(-193, 0), P(-193, -1400), P(-62.5, -1400), P(0, -1400), P(0, 1400) };
        var linkEdges = new[]
        {
            (0, 1, new[] { P(-300, 0), P(-200, 0) }),
            (2, 3, new[] { P(-193, 0), P(-193, -1400) }),
            (3, 4, new[] { P(-193, -1400), P(-62.5, -1400) }),
            (4, 5, new[] { P(-62.5, -1400), P(0, -1400) }),
            (5, 6, new[] { P(0, -1400), P(0, 0), P(0, 1400) }),
        };
        var linkField = Field("Link", linkNodes, linkEdges, runway);
        // The link as DCS stores it - six points within two metres, its handles among them - so Rn4
        // writes it as given instead of adding handles.
        var bunched = new[] { P(-200, 0), P(-199.6, 0), P(-199.2, 0), P(-198.8, 0), P(-198.4, 0), P(-198, 0) };
        linkField.Network = TaxiNetwork.Read(Rn4(linkNodes, linkEdges, extraRaw: new[] { (1, 2, bunched) }));
        Check("a link between nodes 7 m apart is kept, however its points bunch", linkField.Network?.Stats is { ShortLinks: 1, Misread: 0 }, $"{linkField.Network?.Stats}");
        Route("and the apron is no longer cut off", linkField, P(-300, 0), 90, 1637.5, "", "", -1400);
        var junk = TaxiNetwork.Read(Rn4(linkNodes, linkEdges, extraRaw: new[] { (1, 2, bunched), (1, 2, new[] { P(-200, 0), P(-199, 0), P(-198, 0), P(-197, 0) }) }));
        Check("the reader's junk record - four points - stays out", junk?.Stats is { ShortLinks: 1, Misread: 1 } && junk.Edges.Count == linkEdges.Length + 1, $"{junk?.Stats}");

        // A short connector inside the painted runway that joins the runway line is a way onto it,
        // not more runway - only pieces past the ends grow the runway.
        var side = Field("Side",
            new[] { P(0, -1500), P(0, 0), P(0, 1500), P(-30, 0), P(-200, 0) },
            new[]
            {
                (0, 1, new[] { P(0, -1500), P(0, 0) }),
                (1, 2, new[] { P(0, 0), P(0, 1500) }),
                (1, 3, new[] { P(0, 0), P(-30, 0) }),
                (3, 4, new[] { P(-30, 0), P(-200, 0) }),
            }, runway);
        Check("a side connector inside the strip is not runway", TaxiPlanner.LayoutOf(side.Network!, side.Runways).RunwayEdges.Count == 2);

        // One straight segment right across the runway - no point of the line on it - is one crossing;
        // a route that starts on the runway is leaving it, which is none.
        var straight = Field("Straight",
            new[] { P(-400, 0), P(400, 0), P(-400, -1400), P(-62.5, -1400), P(-20, -1400) },
            new[]
            {
                (0, 1, new[] { P(-400, 0), P(400, 0) }),
                (0, 2, new[] { P(-400, 0), P(-400, -1400) }),
                (2, 3, new[] { P(-400, -1400), P(-62.5, -1400) }),
                (3, 4, new[] { P(-62.5, -1400), P(-20, -1400) }),
            }, runway);
        var across = TaxiPlanner.Route(straight, P(400, 0), straight.Network!.SnapTo(P(-400, -1400), 5)!, P(-400, -1400));
        Eq("a straight line across the runway: one crossing, at the hold line",
            string.Join(" ", across.Crossings.Select(c => $"{c.Runway.Name}@{c.HoldAt:0}")), "09@338");
        var vacating = TaxiPlanner.Route(straight, P(-20, -1400), straight.Network.SnapTo(P(-400, -700), 5)!, P(-400, -700));
        Check("leaving the runway is no crossing", vacating.Ok && vacating.Crossings.Count == 0, $"{vacating.Crossings.Count}");

        Section("To parking after landing");

        var (park, stand) = TaxiPlanner.ToParking(field, P(-62.5, -1400));
        Check("the nearest free stand - stand 2 is occupied", stand?.Index == 1, $"stand {stand?.Index}");
        Check("1037.5 m back", Math.Abs(park.Length - 1037.5) < 1, park.Length.ToString("0.0"));
        Check("no stand for airplanes, no route",
            !TaxiPlanner.ToParking(new TaxiAirfield { Runways = field.Runways, Network = network, Stands = new() { new(1, 40, P(-300, -600), false) } }, P(-62.5, -1400)).Plan.Ok);

        Section("Airfields from DCS, matched to their networks");

        var json = """
            [{"name":"Testfield","display":"Test Field","category":0,"x":-300000,"z":600000,"lat":41.6,"lon":41.6,
              "runways":[{"name":"09","course":-1.5707963,"length":3000,"width":45,"x":-300000,"z":600000}],
              "stands":[{"index":1,"type":104,"x":-300300,"z":599400,"occupied":false},{"index":2,"type":104,"x":-300300,"z":599500,"occupied":true}]},
             {"name":"FARP","category":1,"x":-300000,"z":600000,"runways":{},"stands":{}}]
            """;
        var parsed = TaxiData.Parse(json);
        Check("airbases, runways and stands are read", parsed.Count == 2 && parsed[0].Runways.Count == 1 && parsed[0].Stands.Count == 2);
        Check("the runway heading as the ATIS reads it", Math.Abs(parsed[0].Runways[0].TrueHeading - 90) < 0.01, parsed[0].Runways[0].TrueHeading.ToString("0.00"));
        Check("an empty Lua table is no runways, not an error", parsed[1].Runways.Count == 0 && !parsed[1].IsAirdrome);
        Check("broken JSON is nothing", TaxiData.Parse("{ nope").Count == 0);

        // Abu Dhabi Intl: DCS lists a third runway lying on the southern one, shorter. One strip, one
        // runway - or every crossing there is called twice. A parallel runway beside it and one
        // crossing it are runways of their own.
        MapPoint Along130(double metres, double across = 0) => new(
            metres * Math.Cos(130 * Math.PI / 180) - across * Math.Sin(130 * Math.PI / 180),
            metres * Math.Sin(130 * Math.PI / 180) + across * Math.Cos(130 * Math.PI / 180));
        var merged = TaxiData.MergeOverlapping(new List<TaxiRunway>
        {
            new("13", Along130(0), 130, 4000, 60),
            new("31", Along130(1000, 3), 310, 3000, 45),
            new("13", Along130(0, 300), 130, 4000, 60),
            new("04", Along130(0), 40, 2000, 45),
        });
        Check("a runway lying on another is merged into it, the rest stay", merged.Count == 3, $"{merged.Count}");
        Check("and the merged one covers both", merged.Count == 3 && Math.Abs(merged[0].Length - 4500) < 1 &&
            merged[0].Center.DistanceTo(Along130(250)) < 1 && merged[0].Name == "13", $"{merged[0].Length:0} {merged[0].Center.DistanceTo(Along130(250)):0.0}");

        var elsewhere = TaxiNetwork.Read(Rn4(nodes.Select(n => new MapPoint(n.X + 50_000, n.Z)).ToArray(), edges.Select(e => (e.A, e.B, e.Line.Select(p => new MapPoint(p.X + 50_000, p.Z)).ToArray())).ToArray()))!;
        TaxiData.Attach(parsed, new List<TaxiNetwork> { elsewhere, network });
        Check("the network whose nodes sit on its stands and runway ends", ReferenceEquals(parsed[0].Network, network) && parsed[0].MatchScore >= 2,
            $"score {parsed[0].MatchScore}");
        Check("a FARP gets none", parsed[1].Network == null);

        Section("What the tower would say");

        var plan09 = TaxiPlanner.ToHoldingPoint(field, P(300, 0), runway, 90);
        Eq("the clearance, with the turn and the runway to cross", TaxiCheck.Clearance("09", plan09, 0),
            "taxi to holding point runway 09, 2050 meters, first turn right in 500 meters, hold short runway 09 in 250 meters.");
        Eq("distances to 50 m, never below 50", $"{TaxiCheck.Round(12)} {TaxiCheck.Round(137.5)} {TaxiCheck.Round(1037.5)}", "50 150 1050");

        Section("Along a runway: a backtrack, not two hold shorts");

        // An island field: the apron reaches the runway in the middle, the runway is the only way to
        // its ends, and a short stub at each end is where to hold. 2000 m long here.
        var islandRunway = new TaxiRunway("09", P(0, 0), 90, 2000, 45);
        var island = Field("Island",
            new[] { P(-300, 0), P(0, 0), P(0, -1000), P(0, 1000), P(-80, -1000), P(-80, 1000) },
            new[]
            {
                (0, 1, new[] { P(-300, 0), P(-150, 0), P(0, 0) }),
                (1, 2, new[] { P(0, 0), P(0, -500), P(0, -1000) }),
                (1, 3, new[] { P(0, 0), P(0, 500), P(0, 1000) }),
                (2, 4, new[] { P(0, -1000), P(-40, -1000), P(-80, -1000) }),
                (3, 5, new[] { P(0, 1000), P(-40, 1000), P(-80, 1000) }),
            }, islandRunway);
        var to09 = TaxiPlanner.ToHoldingPoint(island, P(-300, 0), islandRunway, 90);
        Check("for 09 the way is along the runway, 1362.5 m", to09.Ok && Math.Abs(to09.Length - 1362.5) < 1, $"{to09.Problem} {to09.Length:0.0}");
        Eq("one visit to the runway, onto it at the hold line, 1000 m west along it",
            string.Join(" ", to09.Crossings.Select(c => $"{c.Runway.Name}@{c.HoldAt:0} {c.Travel:0} {(c.AlongRunway ? "along" : "across")}")), "09@238 -1000 along");
        Eq("said as a backtrack on the runway in use",
            TaxiCheck.Clearance("09", to09, 0, islandRunway, 90),
            "taxi to holding point runway 09, 1350 meters, first turn left in 300 meters, backtrack runway 09 in 250 meters for 1000 meters.");
        var to27 = TaxiPlanner.ToHoldingPoint(island, P(-300, 0), islandRunway, 270);
        Eq("and for 27, the run east is the backtrack of 27",
            TaxiCheck.Clearance("27", to27, 0, islandRunway, 270),
            "taxi to holding point runway 27, 1350 meters, first turn right in 300 meters, backtrack runway 27 in 250 meters for 1000 meters.");
        Eq("in the direction in use it is taxiing along it",
            TaxiClearance.Say(to09.Crossings[0], islandRunway, 270, 0, new AppConfig { DcsIntelSlowSpeech = false }),
            "taxi along runway 27 in 250 meters for 1000 meters");
        Eq("and on a runway not in use, along it in the direction travelled",
            TaxiClearance.Say(to09.Crossings[0], null, null, 0, new AppConfig { DcsIntelSlowSpeech = false }),
            "taxi along runway 27 in 250 meters for 1000 meters");

        var stepOff = TaxiPlanner.JoinBacktracks(new List<TaxiPlanner.Crossing>
        {
            new(islandRunway, 200, 900, 600),
            new(islandRunway, 1000, 1600, 500),
        });
        Check("off the runway onto a turn pad and straight back on: one backtrack",
            stepOff.Count == 1 && stepOff[0] is { HoldAt: 200, OffAt: 1600, Travel: 1100 }, string.Join(" | ", stepOff));
        var twoCrossings = TaxiPlanner.JoinBacktracks(new List<TaxiPlanner.Crossing>
        {
            new(islandRunway, 200, 300, 10),
            new(islandRunway, 450, 550, -5),
        });
        Check("across and back across a little later: still two crossings", twoCrossings.Count == 2, string.Join(" | ", twoCrossings));
        var farApart = TaxiPlanner.JoinBacktracks(new List<TaxiPlanner.Crossing>
        {
            new(islandRunway, 200, 900, 600),
            new(islandRunway, 2000, 2600, 500),
        });
        Check("two backtracks with a long taxi between them stay two", farApart.Count == 2, string.Join(" | ", farApart));

        Section("What a pilot hears when asking for taxi");

        var plain = new AppConfig { DcsIntelSlowSpeech = false };
        var slow = new AppConfig { DcsIntelSlowSpeech = true };
        var toRunway = TaxiClearance.ToRunway(field, P(-300, -600), "09", 90, 0, plain, "Enfield 1-1");
        Eq("to the runway: callsign, holding point, the way", toRunway.Text,
            "Enfield 1-1, taxi to holding point runway 09, 1050 meters, first turn left in 100 meters.");
        Check("with the route it was said from", toRunway.Plan is { Ok: true });
        Eq("across the runway from the north ramp", TaxiClearance.ToRunway(field, P(300, 0), "09", 90, 0, plain).Text,
            "taxi to holding point runway 09, 2050 meters, first turn right in 500 meters, hold short runway 09 in 250 meters.");
        Eq("designators read out with slow speech", TaxiClearance.ToRunway(field, P(-300, -600), "09", 90, 0, slow).Text,
            "taxi to holding point runway zero nine, 1050 meters, first turn left in 100 meters.");
        var toStand = TaxiClearance.ToParking(field, P(-62.5, -1400), "09", 90, 0, plain, "Enfield 1-1");
        Eq("to parking: the free stand and the way", toStand.Text, "Enfield 1-1, taxi to parking, stand 1, 1050 meters, first turn right in 950 meters.");
        Check("and which stand it is", toStand.Stand?.Index == 1);

        var noNetwork = new TaxiAirfield { Name = "Bare", Center = P(0, 0), Runways = field.Runways, Stands = field.Stands };
        Eq("without a network: the instruction, without the route", TaxiClearance.ToRunway(noNetwork, P(-300, -600), "09", 90, 0, plain).Text,
            "taxi to holding point runway 09.");
        Check("and the reason in the diagnostics", TaxiClearance.ToRunway(noNetwork, P(-300, -600), "09", 90, 0, plain).Diagnostics.Contains("no taxi network", StringComparison.Ordinal));
        Eq("without any taxi data either", TaxiClearance.ToParking(null, P(-300, -600), null, null, 0, plain).Text, "taxi to parking.");
        Eq("without the aircraft's map position", TaxiClearance.ToRunway(field, null, "27", 270, 0, plain, "Enfield 1-1").Text,
            "Enfield 1-1, taxi to holding point runway 27.");
        Eq("off the taxiways: the instruction without the route", TaxiClearance.ToRunway(field, P(-2000, -2000), "09", 90, 0, plain).Text,
            "taxi to holding point runway 09.");
        Check("the runway in use found by its designator", TaxiClearance.RunwayFor(field, "27", 270, 0) == runway &&
                                                           TaxiClearance.RunwayFor(field, "04", 40, 0) == null);

        Section("Say again taxi");

        var memory = new TaxiClearanceMemory();
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        memory.Remember("taxi to parking, stand 1.", t0, "[JG52] Enfield 1-1", null, "Enfield");
        Eq("repeated to the pilot by any way of writing the name", memory.Recall(t0.AddMinutes(1), "enfield 11") ?? "(nothing)", "taxi to parking, stand 1.");
        Eq("and to the F10 group it was given to", memory.Recall(t0.AddMinutes(1), "", "Enfield") ?? "(nothing)", "taxi to parking, stand 1.");
        Check("nothing for somebody else", memory.Recall(t0.AddMinutes(1), "Uzi 1-1") == null);
        Check("nothing after twenty minutes - the aircraft has moved since", memory.Recall(t0.AddMinutes(21), "Enfield 1-1") == null);

        var check = TaxiCheck.CheckField(field, 0);
        Check("the check finds routes for both directions", check.RoutesFound == check.RoutesTried && check.RoutesTried == 4,
            $"{check.RoutesFound} of {check.RoutesTried}: {string.Join(" | ", check.Lines)}");
        var snapshot = new DcsTaxiService.Snapshot { Theatre = "Caucasus", Airfields = new() { field } };
        var html = TaxiCheck.Html(snapshot, new[] { check, TaxiCheck.CheckField(new TaxiAirfield { Name = "<Nowhere>" }, 0) }, "test");
        Check("the report draws the airfield and escapes names", html.Contains("<svg", StringComparison.Ordinal)
            && html.Contains("&lt;Nowhere&gt;", StringComparison.Ordinal) && !html.Contains("<Nowhere>", StringComparison.Ordinal));

        Section("Trying it from any stand, without an aircraft");

        Eq("every runway end is offered", string.Join(" ", TaxiTry.Ends(field, 0).Select(e => e.Designator)), "09 27");
        Check("only airfields with a network", TaxiTry.Fields(new[] { field, noNetwork }).Count == 1);
        foreach (var runwayEnd in TaxiTry.Ends(field, 0))
        {
            var spot = field.Stands[0];
            Eq($"to {runwayEnd.Designator}: word for word what the pilot gets", TaxiTry.FromStand(field, spot, runwayEnd, 0, plain, "Enfield 1-1").Text,
                TaxiClearance.ToRunway(field, spot.Position, runwayEnd.Designator, runwayEnd.Heading, 0, plain, "Enfield 1-1").Text);
            var (landed, begins) = TaxiTry.AfterLanding(field, runwayEnd, 0, plain, null);
            Check($"landed on {runwayEnd.Designator}: a way to parking from beyond its threshold",
                landed.Plan is { Ok: true } && begins is { } leaves && runway.FromStart(leaves, runwayEnd.Heading) > 0, $"{landed.Text} {landed.Diagnostics}");
        }
        var frame = TaxiCheck.FrameOf(field.Network!);
        Check("every stand on the network is on the drawing, where the drawing has it", field.Network!.Nodes.All(n =>
            frame.X(n) > 0 && frame.X(n) < frame.Width && frame.Y(n) > 0 && frame.Y(n) < frame.Height));
        var card = ReadSource("src/Darkstar.Gui/Pages/TaxiTryCard.razor");
        Check("the editor's picture is clickable and speaks", card.Contains("ChooseStand(stand)", StringComparison.Ordinal) && card.Contains("Say=\"@_result.Text\"", StringComparison.Ordinal));

        Section("Reports name no user");

        Eq("the profile folder in a path", TaxiCheck.WithoutProfile(@"C:\Users\Pilot\source\Darkstar.exe", @"C:\Users\Pilot"), @"%USERPROFILE%\source\Darkstar.exe");
        Eq("anywhere in a sentence, in any case", TaxiCheck.WithoutProfile(@"no folder at c:\users\pilot\Saved Games\DCS.", @"C:\Users\Pilot\"), @"no folder at %USERPROFILE%\Saved Games\DCS.");
        Eq("but not a longer name that starts the same", TaxiCheck.WithoutProfile(@"C:\Users\Pilot2\x", @"C:\Users\Pilot"), @"C:\Users\Pilot2\x");
        Eq("and other paths stay", TaxiCheck.WithoutProfile(@"C:\Program Files\Eagle Dynamics\DCS World Server", @"C:\Users\Pilot"), @"C:\Program Files\Eagle Dynamics\DCS World Server");

        Section("Finding DCS");

        var dcs = Path.Combine(Path.GetTempPath(), "darkstar-dcs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dcs, "bin"));
        File.WriteAllText(Path.Combine(dcs, "bin", "DCS_server.exe"), "");
        var terrain = Path.Combine(dcs, "Mods", "terrains", "Sinai");
        Directory.CreateDirectory(Path.Combine(terrain, "AirfieldsTaxiways"));
        File.WriteAllText(Path.Combine(terrain, "entry.lua"), "self_ID = \"SinaiMap\"\n");
        try
        {
            Check("a folder with DCS in it", DcsInstall.LooksLikeDcs(dcs) && !DcsInstall.LooksLikeDcs(Path.GetTempPath()));
            Check("the configured folder wins", DcsInstall.Find(new AppConfig { DcsInstallFolder = dcs }).Found?.Folder == dcs);
            Check("DCS started from bin: one folder up",
                DcsInstall.Find(new AppConfig { DcsInstallFolder = Path.Combine(dcs, "bin") }).Found?.Folder == dcs);
            Check("a map named differently from its folder is found through entry.lua",
                DcsInstall.TaxiwayFolder(dcs, "SinaiMap") == Path.Combine(terrain, "AirfieldsTaxiways"));
            Check("a map that is not installed: none", DcsInstall.TaxiwayFolder(dcs, "Kola") == null);
        }
        finally
        {
            try { Directory.Delete(dcs, recursive: true); } catch { /* best effort */ }
        }
        Eq("Steam libraries", string.Join(";", DcsInstall.SteamLibraries("\"path\"\t\t\"D:\\\\SteamLibrary\"\n\"path\" \"E:\\\\Games\"")), "D:\\SteamLibrary;E:\\Games");

        Section("Eval safety");

        // DCS executes this Lua with mission privileges, so the same promise as for the runway query:
        // a constant, nothing put into it, nothing in it that changes the mission or reaches outside.
        var airfieldSource = ReadSource("src/Darkstar.Core/TaxiAirfield.cs");
        Check("the Lua is a compile-time constant", airfieldSource.Contains("public const string QueryLua = \"\"\"", StringComparison.Ordinal));
        var luaStart = airfieldSource.IndexOf("QueryLua = \"\"\"", StringComparison.Ordinal);
        var lua = airfieldSource[luaStart..airfieldSource.IndexOf("\"\"\";", luaStart + 15, StringComparison.Ordinal)];
        foreach (var forbidden in new[] { "coalition.add", "trigger.action", "net.send", "os.", "io.", "lfs.", "loadstring", "dofile", "require" })
            Check($"it doesn't use {forbidden}", !System.Text.RegularExpressions.Regex.IsMatch(lua, @"(?<![A-Za-z_.])" + System.Text.RegularExpressions.Regex.Escape(forbidden)));
        var taxiService = ReadSource("src/Darkstar.Core/DcsTaxiService.cs");
        Check("the Eval request is built from that constant and nothing else",
            taxiService.Contains("new EvalRequest { Lua = TaxiData.QueryLua }", StringComparison.Ordinal) && taxiService.Split("EvalAsync").Length - 1 == 1);

        Section("Wired in where it belongs");

        Check("Darkstar.exe --taxi-check", ReadSource("src/Darkstar.Bot/Program.cs").Contains("TaxiCheckRunner.IsRequested(args)", StringComparison.Ordinal));
        var runnerSource = ReadSource("src/Darkstar.Bot/TaxiCheckRunner.cs");
        Check("the report says which build wrote it - an old Darkstar.exe looks the same otherwise",
            runnerSource.Contains("taxi check format {TaxiCheck.Format}", StringComparison.Ordinal) && runnerSource.Contains("TaxiCheck.Html(snapshot, results, build)", StringComparison.Ordinal));
        Check("the chat bridge hook reports the DCS folder",
            ReadSource("dcs/Scripts/Hooks/Darkstar-ChatBridge.lua").Contains("'\\\\" + DcsInstall.HookFileName + "'", StringComparison.Ordinal));
        Check("nothing of Eagle Dynamics' in the repository", !Directory.EnumerateFiles(Root, "*.rn4", SearchOption.AllDirectories).Any());
    }

    internal static TaxiAirfield Field(string name, MapPoint[] nodes, (int A, int B, MapPoint[] Line)[] edges, TaxiRunway runway) => new()
    {
        Name = name,
        Center = runway.Center,
        Runways = new List<TaxiRunway> { runway },
        Network = TaxiNetwork.Read(Rn4(nodes, edges)),
    };

    /// <summary>
    /// A .rn4 file in the layout <see cref="TaxiNetwork.Read"/> expects: the taxi lines first, then
    /// the nodes. Each line is stored as DCS stores it: with one more point beyond each end, along
    /// its end segment - 20 m out, or <paramref name="firstHandle"/> m before the first line's start.
    /// </summary>
    private static byte[] Rn4(MapPoint[] nodes, (int A, int B, MapPoint[] Line)[] edges, double firstHandle = 20,
        (int A, int B, MapPoint[] Line)[]? extraRaw = null, int[]? tiltedNodes = null, int[]? brokenNodes = null, int[]? shearedNodes = null)
    {
        static MapPoint Beyond(MapPoint end, MapPoint next, double distance)
        {
            var d = end.DistanceTo(next);
            return new MapPoint(end.X + (end.X - next.X) / d * distance, end.Z + (end.Z - next.Z) / d * distance);
        }

        edges = edges.Select((e, i) => (e.A, e.B,
            e.Line.Prepend(Beyond(e.Line[0], e.Line[1], i == 0 ? firstHandle : 20)).Append(Beyond(e.Line[^1], e.Line[^2], 20)).ToArray())).ToArray();
        // Lines stored exactly as given, handles and all.
        if (extraRaw != null) edges = edges.Concat(extraRaw).ToArray();

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(new byte[32]);
        foreach (var (a, b, line) in edges)
        {
            w.Write((ushort)1);
            w.Write((uint)a);
            w.Write((uint)b);
            w.Write(0u);
            w.Write((uint)line.Length);
            foreach (var p in line) { w.Write(p.X); w.Write(10.0); w.Write(p.Z); }
            w.Write(new byte[8]);
        }
        w.Write(new byte[64]);
        for (var i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            // On a slope DCS tilts a node's orientation: here 3 degrees about the x axis.
            double tc = Math.Cos(3 * Math.PI / 180), ts = Math.Sin(3 * Math.PI / 180);
            var matrix = shearedNodes?.Contains(i) == true
                // Sas Al Nakheel's node, as the format 9 report showed it: forward row down the slope,
                // up row straight up, third row 0.939 long - no clean rotation.
                ? new[] { 0.895, -0.343, -0.284, 0, 0, 1, 0, 0, 0.284, 0, 0.895, 0, n.X, 10.0, n.Z, 1.0 }
                : brokenNodes?.Contains(i) == true
                ? new[] { 2.0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 2, 0, n.X, 10.0, n.Z, 1.0 }   // scaled: no rotation, not taken
                : tiltedNodes?.Contains(i) == true
                ? new[] { 1.0, 0, 0, 0, 0, tc, ts, 0, 0, -ts, tc, 0, n.X, 10.0, n.Z, 1.0 }
                : new[] { 1.0, 0, -0.0, 0, 0, 1, 0, 0, 0, 0, 1, 0, n.X, 10.0, n.Z, 1.0 };
            foreach (var v in matrix) w.Write(v);
            w.Write(new byte[100]);
        }
        w.Flush();
        return ms.ToArray();
    }
}
