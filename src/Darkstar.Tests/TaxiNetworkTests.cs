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

        // Header node numbers that lie: DCS's own Krasnodar-Center has a line whose header names a node
        // 100 m from where the line ends. The geometry decides, so shuffled numbers change nothing.
        var random = new Random(3);
        var liar = TaxiNetwork.Read(Rn4(nodes, edges.Select(e => (random.Next(nodes.Length), random.Next(nodes.Length), e.Line)).ToArray()));
        Check("header numbers that lie are noticed", liar?.Stats is { HeaderMismatches: > 0 }, $"{liar?.Stats}");
        Route("header numbers that lie: the same route", new TaxiAirfield { Name = "Liar", Center = P(0, 0), Runways = field.Runways, Stands = field.Stands, Network = liar },
            P(300, 0), 90, 2037.5, "R@500", "09@238", -1400);
        Check("a file whose headers agree reports none", network.Stats is { HeaderMismatches: 0, AddedNodes: 0, TeeSplits: 0, Dropped: 0 }, $"{network.Stats}");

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

        // A stand's line ending on the middle of the taxiway, with no node there: a T-junction.
        var tee = Field("Tee",
            new[] { P(-200, -1400), P(0, -1400), P(-200, 1400), P(0, 1400), P(-300, 0) },
            new[]
            {
                (0, 2, new[] { P(-200, -1400), P(-200, 1400) }),
                (0, 1, new[] { P(-200, -1400), P(0, -1400) }),
                (2, 3, new[] { P(-200, 1400), P(0, 1400) }),
                (1, 3, new[] { P(0, -1400), P(0, 1400) }),
                (4, 4, new[] { P(-300, 0), P(-200.5, 0) }),
            }, runway);
        Check("a line ending on another one joins it there", tee.Network!.Stats is { TeeSplits: 1, AddedNodes: 1 }, $"{tee.Network.Stats}");
        Route("through a T-junction", tee, P(-300, 0), 90, 1637.5, "L@100", "", -1400);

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

        var check = TaxiCheck.CheckField(field, 0);
        Check("the check finds routes for both directions", check.RoutesFound == check.RoutesTried && check.RoutesTried == 4,
            $"{check.RoutesFound} of {check.RoutesTried}: {string.Join(" | ", check.Lines)}");
        var snapshot = new DcsTaxiService.Snapshot { Theatre = "Caucasus", Airfields = new() { field } };
        var html = TaxiCheck.Html(snapshot, new[] { check, TaxiCheck.CheckField(new TaxiAirfield { Name = "<Nowhere>" }, 0) }, "test");
        Check("the report draws the airfield and escapes names", html.Contains("<svg", StringComparison.Ordinal)
            && html.Contains("&lt;Nowhere&gt;", StringComparison.Ordinal) && !html.Contains("<Nowhere>", StringComparison.Ordinal));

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
        Check("the chat bridge hook reports the DCS folder",
            ReadSource("dcs/Scripts/Hooks/Darkstar-ChatBridge.lua").Contains("'\\\\" + DcsInstall.HookFileName + "'", StringComparison.Ordinal));
        Check("nothing of Eagle Dynamics' in the repository", !Directory.EnumerateFiles(Root, "*.rn4", SearchOption.AllDirectories).Any());
    }

    private static TaxiAirfield Field(string name, MapPoint[] nodes, (int A, int B, MapPoint[] Line)[] edges, TaxiRunway runway) => new()
    {
        Name = name,
        Center = runway.Center,
        Runways = new List<TaxiRunway> { runway },
        Network = TaxiNetwork.Read(Rn4(nodes, edges)),
    };

    /// <summary>A .rn4 file in the layout <see cref="TaxiNetwork.Read"/> expects: the taxi lines first, then the nodes.</summary>
    private static byte[] Rn4(MapPoint[] nodes, (int A, int B, MapPoint[] Line)[] edges)
    {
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
        foreach (var n in nodes)
        {
            foreach (var v in new[] { 1.0, 0, -0.0, 0, 0, 1, 0, 0, 0, 0, 1, 0, n.X, 10.0, n.Z, 1.0 }) w.Write(v);
            w.Write(new byte[100]);
        }
        w.Flush();
        return ms.ToArray();
    }
}
