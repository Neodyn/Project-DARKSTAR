using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// High value ground targets: the coordinates, which target is picked, and the words.
///
/// The coordinates are the part nobody can check by ear. A pilot types them into a navigation
/// system and flies there; one wrong figure in an MGRS square is a kilometre, one wrong letter is
/// a hundred. So the MGRS reference values below come from an independent implementation, not
/// from this one, and the DDM/DMS cases are the roundings that go wrong (the carry into the next
/// minute or degree).
/// </summary>
internal static class GroundTargetTests
{
    public static void Run()
    {
        Section("Coordinates — MGRS against reference values");

        // From an independent MGRS library, one-metre truncation: if any of these move, the
        // conversion is wrong, not the reference.
        var references = new (double Lat, double Lon, string Mgrs)[]
        {
            (0, 0, "31N AA 66021 00000"),
            (41.6103, 41.5997, "37T GG 16618 09774"),
            (25.2532, 55.3657, "40R CN 35408 93986"),
            (42.17, 41.87, "37T GG 37062 72639"),
            (60.0, 5.0, "32V KM 76979 58157"),   // south-west Norway: zone 32, not 31
            (69.0, 33.0, "36W WB 00000 54362"),
            (78.0, 15.0, "33X WG 00000 58369"),  // Svalbard: zone 33, not 32 or 34
        };
        foreach (var (lat, lon, mgrs) in references)
            Eq($"MGRS of {lat}, {lon}", Coordinates.Mgrs(lat, lon), mgrs);

        Check("the Norway exception", Coordinates.ZoneOf(60.0, 5.0) == 32, Coordinates.ZoneOf(60.0, 5.0).ToString());
        Check("but not outside it", Coordinates.ZoneOf(55.9, 5.0) == 31);
        Check("Svalbard skips zone 32", Coordinates.ZoneOf(78.0, 8.9) == 31 && Coordinates.ZoneOf(78.0, 9.0) == 33);

        Section("Coordinates — DDM and DMS");

        Eq("DDM, Caucasus", Coordinates.Text(42.5, 41.75, CoordinateFormat.Ddm), "N 42°30.000' E 041°45.000'");
        Eq("DMS, Caucasus", Coordinates.Text(42.17, 41.87, CoordinateFormat.Dms), "N 42°10'12\" E 041°52'12\"");
        Eq("south and west get S and W", Coordinates.Text(-33.5, -70.25, CoordinateFormat.Ddm), "S 33°30.000' W 070°15.000'");
        Eq("DDM rounds into the next degree, not to 60 minutes",
            Coordinates.Text(42.9999999, 41.0, CoordinateFormat.Ddm), "N 43°00.000' E 041°00.000'");
        Eq("DMS rounds into the next degree, not to 60 seconds",
            Coordinates.Text(41.99999, 41.0, CoordinateFormat.Dms), "N 42°00'00\" E 041°00'00\"");
        Check("formats parse in any case", Coordinates.ParseFormat(" mgrs ") == CoordinateFormat.Mgrs &&
                                           Coordinates.ParseFormat("ddm") == CoordinateFormat.Ddm &&
                                           Coordinates.ParseFormat("UTM") == null);

        Section("Coordinates — as spoken");

        Eq("DDM figure by figure, with \"decimal\"",
            Coordinates.Speech(42.5, 41.75, CoordinateFormat.Ddm),
            "north four two, three zero decimal zero zero zero, east zero four one, four five decimal zero zero zero");
        Eq("DMS figure by figure",
            Coordinates.Speech(42.17, 41.87, CoordinateFormat.Dms),
            "north four two, one zero, one two, east zero four one, five two, one two");
        Eq("MGRS with the letters in the NATO alphabet and \"niner\"",
            Coordinates.Speech(41.6103, 41.5997, CoordinateFormat.Mgrs),
            "three seven tango, golf golf, one six six one eight, zero niner seven seven four");

        Section("Which groups are targets");

        var sams = GroundTargets.SamSystems;
        var prefixes = new AppConfig().DcsTargetNamePrefixes;

        var sa11 = GroundTargets.FromGroup("Red SAM 4", new[]
        {
            new GroundUnit("SA-11 Buk SR 9S18M1", 42.0, 42.0, 300),
            new GroundUnit("SA-11 Buk LN 9A310M1", 42.01, 42.02, 310),
        }, prefixes, includeSams: true, sams);
        Check("a group with an SA-11 launcher is an SA-11 site", sa11?.Label == "SA-11 site", sa11?.Label ?? "null");
        Check("placed on the launcher, not the radar", sa11 != null && sa11.Lat == 42.01 && sa11.Lon == 42.02);
        Check("with the SA-11's reach as its threat", sa11?.ThreatNm == 19);

        var mixed = GroundTargets.FromGroup("Red mixed", new[]
        {
            new GroundUnit("Osa 9A33 ln", 42.0, 42.0, 0),
            new GroundUnit("S-300PS 5P85C ln", 42.1, 42.1, 0),
        }, prefixes, includeSams: true, sams);
        Check("a mixed group is named after the longest reach", mixed?.Label == "SA-10 site", mixed?.Label ?? "null");

        Check("a SAM site needs no prefix while SAM sites are allowed", sa11?.Marked == false);
        Check("and is no target at all when they are not",
            GroundTargets.FromGroup("Red SAM 4", new[] { new GroundUnit("SA-11 Buk LN 9A310M1", 42, 42, 0) },
                prefixes, includeSams: false, sams) == null);
        Check("unless the mission maker marked it",
            GroundTargets.FromGroup("HVT-SAM", new[] { new GroundUnit("SA-11 Buk LN 9A310M1", 42, 42, 0) },
                prefixes, includeSams: false, sams)?.Label == "SA-11 site");

        var command = GroundTargets.FromGroup("hvt_Command_Post-2", new[] { new GroundUnit("Ural-375", 42.2, 42.3, 150) },
            prefixes, includeSams: true, sams);
        Eq("a marked group is named from its name, any case, count dropped", command?.Label ?? "null", "Command Post");
        Check("and ranks below any SAM", command?.ThreatNm == 0);

        Check("an unmarked, unarmed group is nothing",
            GroundTargets.FromGroup("Red convoy", new[] { new GroundUnit("Ural-375", 42, 42, 0) }, prefixes, true, sams) == null);
        Check("a group with nobody left is nothing", GroundTargets.FromGroup("HVT-Bunker", Array.Empty<GroundUnit>(), prefixes, true, sams) == null);

        Eq("a marked static is a target", GroundTargets.FromStatic("HVT Fuel Depot", 42, 42, 0, prefixes)?.Label ?? "null", "Fuel Depot");
        Check("an unmarked static is not", GroundTargets.FromStatic("Fuel Depot", 42, 42, 0, prefixes) == null);
        Eq("a name that is only the prefix still says something", GroundTargets.LabelFrom("HVT-", "HVT-"), "target");
        Eq("the longest prefix wins", GroundTargets.MarkedWith("HVT-Bridge", new[] { "HVT", "HVT-" }) ?? "null", "HVT-");

        var extra = new AppConfig { DcsTargetExtraSamTypes = { "CHAP_TorM2=SA-15C=8", "broken entry" } };
        var table = GroundTargets.SamTable(extra);
        Check("extra SAM launchers join the table", table.TryGetValue("chap_torm2", out var torm2) && torm2.Name == "SA-15C" && torm2.ReachNm == 8);
        Check("and a malformed one is left out", !table.ContainsKey("broken entry"));
        Check("a reach that is not a positive number is malformed",
            GroundTargets.ParseSamEntry("X=Y=0") == null && GroundTargets.ParseSamEntry("X=Y=far") == null);

        Section("Which target is picked");

        var me = (Lat: 42.0, Lon: 42.0);
        var near = new GroundTarget("HVT-Bunker", "Bunker", 42.05, 42.0, 0, 0, true);               // ~3 NM
        var sa6 = new GroundTarget("SAM 1", "SA-6 site", 42.2, 42.0, 0, 13, false);                 // ~12 NM
        var sa10 = new GroundTarget("SAM 2", "SA-10 site", 42.4, 42.0, 0, 40, false);               // ~24 NM
        var faraway = new GroundTarget("SAM 3", "SA-5 site", 44.0, 42.0, 0, 130, false);            // ~120 NM

        var pick = GroundTargets.Best(new[] { near, sa6, sa10, faraway }, me.Lat, me.Lon, 30);
        Check("the longest reach inside the radius wins, not the nearest", pick?.Target == sa10, pick?.Target.Label ?? "null");
        Check("a site outside the radius is not considered, however dangerous", pick?.Target != faraway);
        Check("with equal threat, the nearest wins",
            GroundTargets.Best(new[] { sa6 with { Lat = 42.25 }, sa6 }, me.Lat, me.Lon, 30)?.Target == sa6);
        Check("nothing inside the radius is nothing", GroundTargets.Best(new[] { faraway }, me.Lat, me.Lon, 30) == null);

        var route = new List<RoutePoint>
        {
            new(0, 42.0, 42.0),     // the home field
            new(1, 42.3, 42.5),
            new(2, 42.6, 43.0),
        };
        var onHome = new GroundTarget("SAM 9", "SA-10 site", 42.0, 42.01, 0, 40, false);
        var onWp2 = new GroundTarget("SAM 8", "SA-6 site", 42.62, 43.0, 0, 13, false);
        var routePick = GroundTargets.BestAlongRoute(new[] { onHome, onWp2 }, route, 10);
        Check("along the route the start is left out", routePick?.Target == onWp2, routePick?.Target.Label ?? "null");
        Check("and the answer names the waypoint it is near", routePick?.Waypoint?.Number == 2);
        Check("a route of only a start has nothing to search",
            GroundTargets.BestAlongRoute(new[] { onHome }, route.Take(1).ToList(), 10) == null);

        Section("The waypoint in the call");

        var waypoints = new (string Said, int? Number)[]
        {
            ("Overlord, high value target near waypoint three", 3),
            ("high value target near waypoint 12", 12),
            ("hvt near way point one two", 12),
            ("target near steerpoint four", 4),
            ("target near waypoint for", 4),
            ("target near waypoint niner", 9),
            ("target near waypoint twelve", 12),
            ("target near waypoint number two", 2),
            ("target near wp 5", 5),
            ("high value target near waypoint three for the strike", 3),
            ("high value target near me", null),
            ("high value target near waypoint", null),
            ("high value target near waypoints please", null),
        };
        foreach (var (said, number) in waypoints)
            Check($"\"{said}\" → {(number?.ToString() ?? "none")}", GroundTargets.ParseWaypoint(said) == number,
                GroundTargets.ParseWaypoint(said)?.ToString() ?? "none");

        Section("The flight plan from the mission");

        var routes = GroundTargets.ParseRoutes(
            """[{"name":"Enfield 1","points":[{"n":0,"lat":42.0,"lon":41.6},{"n":1,"lat":42.3,"lon":42.1}]},{"name":"Empty","points":[]},{"oops":1}]""");
        Check("routes are found by group name, any case", routes.TryGetValue("ENFIELD 1", out var enfield) && enfield.Count == 2);
        Check("a group without points is left out", !routes.ContainsKey("Empty"));
        Check("an empty Lua table (JSON object) is no route, not an error", GroundTargets.ParseRoutes("{}").Count == 0);
        Check("garbage is no route, not an error", GroundTargets.ParseRoutes("not json").Count == 0);

        var lua = GroundTargets.RouteQueryLua;
        Check("the route query only reads: no trigger, no spawn, no write",
            !lua.Contains("trigger.") && !lua.Contains("coalition.add") && !lua.Contains("io.") && !lua.Contains("os.") &&
            !lua.Contains("dostring") && !lua.Contains("loadstring"));
        Check("and is a constant: nothing from the call is put into it",
            !lua.Contains("{0}") && !lua.Contains("{name}") && ReadSource("src/Darkstar.Core/DcsIntelService.cs")
                .Contains("Lua = GroundTargets.RouteQueryLua"));

        Section("The coordinate format per aircraft");

        var config = new AppConfig();
        Check("an A-10C gets MGRS", GroundTargets.FormatFor("A-10C_2", config) == CoordinateFormat.Mgrs);
        Check("a Hornet gets DDM", GroundTargets.FormatFor("FA-18C_hornet", config) == CoordinateFormat.Ddm);
        Check("a Harrier gets DMS", GroundTargets.FormatFor("AV8BNA", config) == CoordinateFormat.Dms);
        Check("a type not listed gets the default", GroundTargets.FormatFor("Some-New-Jet", config) == CoordinateFormat.Ddm);
        Check("and the default is the server's choice",
            GroundTargets.FormatFor("Some-New-Jet", new AppConfig { DcsTargetDefaultCoordinateFormat = "mgrs" }) == CoordinateFormat.Mgrs);
        Check("a malformed format entry is not \"type=format\"",
            GroundTargets.ParseFormatEntry("A-10C") == null && GroundTargets.ParseFormatEntry("A-10C=UTM") == null);

        Section("What is said and shown");

        var nearPick = GroundTargets.Best(new[] { sa10 }, me.Lat, me.Lon, 30)!;
        var nearReply = GroundTargets.Reply(nearPick, TargetSearch.NearMe, "Enfield 1-1", me.Lat, me.Lon, 0, CoordinateFormat.Ddm, config);
        Check("near me: addressed, named, bearing and range from the pilot",
            nearReply.StartsWith("Enfield 1-1, high value target: SA-10 site, bearing three six zero, twenty four miles."), nearReply);
        Check("then the coordinates and the elevation",
            nearReply.Contains("Coordinates north four two, two four decimal zero zero zero, east zero four two,") &&
            nearReply.EndsWith("elevation 0 feet."), nearReply);

        var wpReply = GroundTargets.Reply(routePick!, TargetSearch.Route, null, me.Lat, me.Lon, 0, CoordinateFormat.Mgrs, config);
        Check("along the route: the waypoint and where from it",
            wpReply.StartsWith("high value target near waypoint two: SA-6 site, one mile north of waypoint two."), wpReply);

        var atWp = new GroundTargetPick(onWp2, 0.2, route[2]);
        Check("right on a waypoint it says so",
            GroundTargets.Reply(atWp, TargetSearch.NearWaypoint, null, 0, 0, 0, CoordinateFormat.Ddm, config).Contains(": SA-6 site, at waypoint two."));

        var text = GroundTargets.Text(routePick!, TargetSearch.Route, CoordinateFormat.Mgrs);
        Check("on screen: short, with the exact figures", text.StartsWith("HVT near WP2: SA-6 site\n38T ") && text.EndsWith("\nElevation 0 ft"), text);

        Check("directions to eight points", GroundTargets.Direction(44) == "north-east" && GroundTargets.Direction(350) == "north" &&
                                            GroundTargets.Direction(225) == "south-west");

        Section("Asking for one");

        var off = new DcsIntelService(new AppConfig());
        Check("while it is off, nothing is a ground target",
            off.Classify("Overlord, high value target near waypoint three") != IntelRequestKind.GroundTarget);
        var on = new DcsIntelService(new AppConfig { DcsTargetEnabled = true });
        Check("when on, \"high value target near waypoint three\" is one",
            on.Classify("Overlord, high value target near waypoint three") == IntelRequestKind.GroundTarget);
        Check("\"sam site near me\" too", on.Classify("Overlord, sam site near me") == IntelRequestKind.GroundTarget);
        Check("and a bogey dope is still a bogey dope", on.Classify("Overlord, bogey dope") == IntelRequestKind.BogeyDope);

        var nothingOn = new CallContext { TacticalAvailable = true };
        var targetsOn = new CallContext { TacticalAvailable = true, GroundTargets = true };
        Check("ground targets are offered only when they are on",
            !CallCatalog.Available(nothingOn).Any(c => c.Kind == CallKind.GroundTargetNearMe) &&
            CallCatalog.Available(targetsOn).Any(c => c.Kind == CallKind.GroundTargetNearMe));
        Check("near me and on my route are menu entries",
            CallCatalog.MenuOffers(CallCatalog.All.First(c => c.Kind == CallKind.GroundTargetNearMe)) &&
            CallCatalog.MenuOffers(CallCatalog.All.First(c => c.Kind == CallKind.GroundTargetOnRoute)));
        Check("a waypoint cannot be clicked, so it is not",
            !CallCatalog.MenuOffers(CallCatalog.All.First(c => c.Kind == CallKind.GroundTargetNearWaypoint)));

        Section("Settings that cannot work");

        var warnings = new List<string>();
        AppConfig.ValidateValues(new AppConfig
        {
            DcsIntelEnabled = true, DcsTargetEnabled = true, DcsTargetNamePrefixes = new(), DcsTargetIncludeSamSites = false,
            DcsTargetDefaultCoordinateFormat = "UTM", DcsTargetCoordinateFormats = new() { "A-10C" },
            DcsTargetExtraSamTypes = new() { "nonsense" }, DcsTargetNearMeRadiusNm = 0,
        }, warnings.Add);
        Check("nothing to find is warned about", warnings.Any(w => w.Contains("no DcsTargetNamePrefixes")));
        Check("a zero radius is warned about", warnings.Any(w => w.Contains("DcsTargetNearMeRadiusNm (0)")));
        Check("an unknown default format is warned about", warnings.Any(w => w.Contains("'UTM'")));
        Check("malformed entries are warned about",
            warnings.Any(w => w.Contains("'A-10C'")) && warnings.Any(w => w.Contains("'nonsense'")));

        var quiet = new List<string>();
        AppConfig.ValidateValues(new AppConfig { DcsIntelEnabled = true, DcsTargetEnabled = true }, quiet.Add);
        Check("the defaults raise no target warning", !quiet.Any(w => w.Contains("DcsTarget")), string.Join(" | ", quiet.Where(w => w.Contains("DcsTarget"))));
    }
}
