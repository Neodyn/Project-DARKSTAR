using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// The airfield charts: reading the signs in DCS, keeping what somebody changed by hand, putting
/// a sign from latitude and longitude onto DCS's map - and above all when a holding point is NOT
/// named, because a wrong letter sends a pilot to the wrong end of the runway.
/// </summary>
internal static class AirfieldChartTests
{
    private static MapPoint P(double x, double z) => new(x, z);

    public static void Run()
    {
        ReadingSigns();

        Section("What ships with Darkstar");

        var shipped = AirfieldChartBook.BuiltIn;
        Check("twelve maps", shipped.Maps.Count == 12, $"{shipped.Maps.Count}");
        Check("every airfield has a name and a place", shipped.Maps.All(m => m.Airfields.Count > 0 && m.Airfields.All(a => a.Name.Length > 0 && a.Lat != 0 && a.Lon != 0)));
        Check("every map says where it is from", shipped.Maps.All(m => m.Source.Length > 10));
        Check("frequencies are tower frequencies", shipped.Maps.SelectMany(m => m.Airfields).All(a => a.TowerVhfMhz is null or (>= 100 and <= 160) && a.TowerUhfMhz is null or (>= 200 and <= 400)));
        Check("signs stand on their airfield", shipped.Maps.SelectMany(m => m.Airfields).All(a => a.Signs.All(s => DcsIntelService.DistanceNm(a.Lat, a.Lon, s.Lat, s.Lon) < 3)));
        Eq("Batumi's tower", $"{shipped.Airfield("Caucasus", "Batumi")?.TowerVhfMhz}|{shipped.Airfield("Caucasus", "Batumi")?.TowerUhfMhz}", "131|260");
        Check("found under the map folder's name as well", shipped.Map("GermanyColdWar") != null && ReferenceEquals(shipped.Map("GermanyColdWar"), shipped.Map("GermanyCW")));

        Section("Your own changes on top");

        var folder = Path.Combine(Path.GetTempPath(), "darkstar-charts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var own = AirfieldChartBook.LoadOwn(out var problem, folder);
            Check("no file is no problem", problem == null && own.Maps.Count == 0);

            var batumi = shipped.Airfield("Caucasus", "Batumi")!.Copy();
            batumi.Edited = true;
            batumi.Signs.Add(new ChartSign { Taxiway = "C", Runways = "13-31", Lat = 41.605, Lon = 41.608 });
            own.Put(shipped.Map("Caucasus")!, batumi);
            own.Save(folder);
            Check("the built-in airfield is untouched", shipped.Airfield("Caucasus", "Batumi")!.Signs.Count == 2);

            own = AirfieldChartBook.LoadOwn(out _, folder);
            var merged = own.Merged("Caucasus");
            Check("yours replaces it, the others stay", merged.Count == shipped.Map("Caucasus")!.Airfields.Count && merged.Single(a => a.Name == "Batumi").Signs.Count == 3);

            var again = shipped.Map("Caucasus")!;
            var import = new ChartMap { Theatre = "Caucasus", Title = "Caucasus", Source = "test", Airfields = again.Airfields.Select(a => a.Copy()).ToList() };
            import.Airfields.Single(a => a.Name == "Kutaisi").TowerVhfMhz = 134.5;
            var (taken, kept, unchanged) = own.Import(import);
            Check("reading charts in takes what is new, keeps what you edited, stores nothing twice",
                taken == 1 && kept == 1 && unchanged == again.Airfields.Count - 2 && own.Map("Caucasus")!.Airfields.Count == 2, $"{taken}/{kept}/{unchanged}");
            Check("a map nobody had is simply added", own.Import(new ChartMap { Theatre = "Iraq", Title = "Iraq", Airfields = { new ChartAirfield { Name = "Balad", Lat = 34, Lon = 44 } } }).Taken == 1);

            File.WriteAllText(Path.Combine(folder, AirfieldChartBook.FileName), "{ broken");
            AirfieldChartBook.LoadOwn(out problem, folder);
            Check("a damaged file is said, not thrown", problem != null);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
        Check("a backup holds them", ConfigBackup.TopFiles.Contains(AirfieldChartBook.FileName));

        Section("Positions as people write them");

        foreach (var text in new[] { "N24°26.981 E054°30.784", "24.449683, 54.513067", "24 26 58.86 N 54 30 47.04 E", "24°26.981` N 054°30.784` E" })
            Check($"\"{text}\"", GeoText.TryParse(text, out var a, out var o) && Math.Abs(a - 24.449683) < 1e-5 && Math.Abs(o - 54.513067) < 1e-5, $"{a} {o}");
        Check("south and west", GeoText.TryParse("S51°49.000 W058°27.000", out var south, out var west) && Math.Abs(south + 51.8166667) < 1e-6 && Math.Abs(west + 58.45) < 1e-6);
        Eq("written the way it is read", GeoText.Format(-51.8166667, 58.45), "S51°49.000 E058°27.000");
        Check("nonsense is refused", !GeoText.TryParse("over there", out _, out _) && !GeoText.TryParse("N24°75.000 E054°30.000", out _, out _) && !GeoText.TryParse("", out _, out _));

        Section("From latitude and longitude onto DCS's map");

        // Reference values from the full projection of each map.
        TaxiAirfield At(double lat, double lon, double x, double z) => new() { Name = $"{lat}", Lat = lat, Lon = lon, Center = P(x, z) };
        var persian = new[] { At(24.2482, 54.5477, -211037.52, -173240.09), At(25.2564, 55.3642, -100590.40, -88982.23), At(27.2181, 56.3778, 115812.21, 14143.14) };
        var meridian = TaxiSigns.CentralMeridian(persian);
        Check("the map's meridian comes out of its airfields", meridian is { } m1 && Math.Abs(m1 - 57) < 0.1, $"{meridian}");
        var sign = TaxiSigns.ToMap(24.2662, 54.5301, persian[0], meridian ?? 0);
        Check("a sign 2.7 km away lands within a metre", sign.DistanceTo(P(-209011.80, -174992.51)) < 1, $"{sign.DistanceTo(P(-209011.80, -174992.51)):0.00} m");

        var falklands = new[] { At(-51.82, -58.45, 73404.43, 47700.46), At(-49.99, -68.95, 209109.70, -707846.58), At(-51.61, -69.31, 25617.86, -703230.82) };
        var southern = TaxiSigns.CentralMeridian(falklands);
        var stanley = TaxiSigns.ToMap(-51.8301, -58.4702, falklands[0], southern ?? 0);
        Check("on the southern half of the world too", stanley.DistanceTo(P(72253.31, 46330.94)) < 5, $"meridian {southern}, {stanley.DistanceTo(P(72253.31, 46330.94)):0.00} m");
        Check("one airfield alone gives none away", TaxiSigns.CentralMeridian(persian.Take(1).ToList()) == null);

        Section("Which holding point");

        var runway = new TaxiRunway("09", P(0, 0), 90, 3000, 45);
        var field = TaxiNetworkTests.Field("Chart",
            new[] { P(-400, 0), P(400, 0), P(-400, -1400), P(-62.5, -1400), P(-20, -1400) },
            new[]
            {
                (0, 1, new[] { P(-400, 0), P(400, 0) }),
                (0, 2, new[] { P(-400, 0), P(-400, -1400) }),
                (2, 3, new[] { P(-400, -1400), P(-62.5, -1400) }),
                (3, 4, new[] { P(-62.5, -1400), P(-20, -1400) }),
            }, runway);
        var plain = new AppConfig { DcsIntelSlowSpeech = false };
        TaxiClearance.Result Taxi(AppConfig? config = null) => TaxiClearance.ToRunway(field, P(-400, -700), "09", 90, 0, config ?? plain);
        void Signs(params TaxiSign[] signs) => field.Signs = signs.ToList();

        var without = Taxi().Text;
        Check("without a chart, as before", without.StartsWith("taxi to holding point runway 09, ", StringComparison.Ordinal), without);

        Signs(new TaxiSign("A", "09-27", P(-95, -1400)), new TaxiSign("B", "09-27", P(-95, 0)));
        var with = Taxi();
        Eq("the sign the route passes names it, and nothing else changes", with.Text, without.Replace("holding point runway 09", "holding point Alpha, runway 09"));
        Check("the log says which sign", with.Diagnostics.Contains("holding point A, sign", StringComparison.Ordinal), with.Diagnostics);
        Eq("switched off, it is not said", Taxi(new AppConfig { DcsIntelSlowSpeech = false, DcsTaxiSayHoldingPoint = false }).Text, without);

        Signs(new TaxiSign("A", "09-27", P(-95, -1400)), new TaxiSign("C", "09-27", P(-120, -1400)));
        Eq("two letters close together: none", Taxi().Text, without);
        Signs(new TaxiSign("", "09-27", P(-95, -1400)), new TaxiSign("A", "09-27", P(-180, -1400)));
        Eq("a sign without a letter does not take its neighbour's", Taxi().Text, without);
        Signs(new TaxiSign("A", "09-27", P(-260, -1400)));
        Eq("too far back along the taxiway", Taxi().Text, without);
        Signs(new TaxiSign("A", "09-27", P(-95, -1300)));
        Eq("a sign off every taxi line", Taxi().Text, without);
        Signs(new TaxiSign("A", "", P(-95, -1400)));
        Check("a sign without a runway counts for the nearest", Taxi().Text.Contains("holding point Alpha, ", StringComparison.Ordinal));

        Eq("letters by the alphabet, digits one by one", TaxiSigns.Speak("A31", slowSpeech: true), "Alpha three one");
        Eq("digits together without slow speech", TaxiSigns.Speak("K12", slowSpeech: false), "Kilo 12");
        Eq("a taxiway that is a number", TaxiSigns.Speak("4", slowSpeech: true), "four");

        Section("Towers on the airfields' own frequencies");

        var caucasus = shipped.Map("Caucasus")!.Airfields;
        Airfield Tower(string name) { var c = caucasus.Single(a => a.Name == name); return new Airfield { Name = name, Lat = c.Lat, Lon = c.Lon }; }
        var towers = new[] { Tower("Batumi"), Tower("Kutaisi"), new Airfield { Name = "FARP London", Lat = 42.9, Lon = 41.1 } };
        string Plan(string band, params double[] reserved) =>
            string.Join(" ", TowerPlan.Plan(towers, new AppConfig { TowerPlanFrequencies = band, TowerPlanModulation = "FM" }, reserved, caucasus).Towers
                .Select(t => $"{t.AirfieldName.Split(' ')[0]}:{FrequencyAnnouncer.Mhz(t.FrequencyHz)}{t.Modulation}"));
        Eq("VHF, and the one without gets the first invented", Plan("VHF"), "Batumi:131.000AM FARP:133.000FM Kutaisi:134.000AM");
        Eq("UHF", Plan("UHF"), "Batumi:260.000AM FARP:133.000FM Kutaisi:263.000AM");
        Eq("one that is taken is not used twice - the airfield's other own one comes before an invented one",
            Plan("VHF", 134_000_000), "Batumi:131.000AM FARP:133.000FM Kutaisi:263.000AM");
        Eq("with both taken it is invented", Plan("VHF", 134_000_000, 263_000_000), "Batumi:131.000AM FARP:133.000FM Kutaisi:133.500FM");
        Eq("invented when asked for", Plan("Invented"), "Batumi:133.000FM FARP:133.500FM Kutaisi:134.000FM");
        Check("and the notes name who got none", TowerPlan.Plan(towers, new AppConfig(), null, caucasus).Notes.Any(n => n.Contains("FARP London (none on file)", StringComparison.Ordinal)));

        // Every airfield of every map gets a tower: 20 was the limit once, and Syria has 81.
        foreach (var map in shipped.Maps)
        {
            var fields = map.Airfields.Select(a => new Airfield { Name = a.Name, Lat = a.Lat, Lon = a.Lon }).ToList();
            var all = TowerPlan.Plan(fields, new AppConfig(), null, map.Airfields).Towers;
            Check($"{map.Theatre}: a tower for each of the {fields.Count} airfields", all.Count == fields.Count, $"{all.Count}");
            Check($"{map.Theatre}: no frequency twice", all.Select(t => t.FrequencyHz).Distinct().Count() == all.Count);
            Check($"{map.Theatre}: no callsign twice", all.Select(t => t.Callsign).Distinct(StringComparer.OrdinalIgnoreCase).Count() == all.Count,
                string.Join(", ", all.GroupBy(t => t.Callsign).Where(g => g.Count() > 1).Select(g => g.Key)));
            Check($"{map.Theatre}: and an F10 marker for each", fields.Count <= FrequencyAnnouncer.MaxMarkers);
        }

        Section("Wired in");

        Check("the taxi data gets its signs", ReadSource("src/Darkstar.Core/DcsTaxiService.cs").Contains("TaxiSigns.Attach(airfields,", StringComparison.Ordinal));
        Check("bot and editor read the same file",
            ReadSource("src/Darkstar.Bot/BotService.cs").Contains("AirfieldChartBook.Folder = baseDir;", StringComparison.Ordinal) &&
            ReadSource("src/Darkstar.Gui/ConfigStore.cs").Contains("AirfieldChartBook.Folder = ConfigFolder;", StringComparison.Ordinal));
        var editor = ReadSource("src/Darkstar.Gui/Pages/AirfieldChartsEditor.razor");
        Check("a damaged file is never written over", editor.Contains("if (_unreadable)", StringComparison.Ordinal));
        Check("the signs are only read on a click too", editor.Contains("@onclick=\"FindInstalled\"", StringComparison.Ordinal));
        Check("and nothing is downloaded", !editor.Contains("Http", StringComparison.Ordinal));
    }

    /// <summary>
    /// A scenery file as DCS lays it out, as small as it goes: the list of models, one node per array
    /// of objects with some bytes nobody knows in between, then the arrays.
    /// </summary>
    private static byte[] Scenery(int version, params (string Model, double X, double Z, double AxisX, double AxisZ)[][] nodes)
    {
        var names = nodes.SelectMany(n => n).Select(o => o.Model).Distinct().ToList();
        using var data = new MemoryStream();
        using var head = new MemoryStream();
        var d = new BinaryWriter(data);
        var h = new BinaryWriter(head);
        void Text(string s) { h.Write(s.Length); h.Write(System.Text.Encoding.ASCII.GetBytes(s)); }

        Text("landscape5::Scene5File");
        h.Write(version);
        h.Write(names.Count);
        foreach (var name in names) Text(name);
        h.Write(names.Count);
        for (var i = 0; i < 6 * names.Count; i++) h.Write(1f);

        foreach (var node in nodes)
        {
            h.Write(new byte[] { 2, 0, 0, 0, 7, 2, 9 });
            var matrix = new double[16];
            (matrix[0], matrix[5], matrix[10], matrix[15]) = (1, 1, 1, 1);
            (matrix[12], matrix[14]) = (1000, -500);
            foreach (var m in matrix) h.Write(m);
            for (var i = 0; i < 8; i++) h.Write(0f);
            h.Write(2);
            h.Write(node.Length);
            h.Write(3);
            void Array(string name, int size, Action write)
            {
                h.Write(1);
                Text(name);
                h.Write((ushort)4);
                h.Write((ushort)size);
                h.Write(0);
                h.Write((long)size * node.Length);
                h.Write((uint)data.Length);
                h.Write((ushort)0);
                write();
                d.Flush();
            }
            Array("P", 12, () => { foreach (var o in node) { d.Write((float)(o.X - 1000)); d.Write(5f); d.Write((float)(o.Z + 500)); } });
            Array(version == 8 ? "TYPE" : "TYPE_OPTIONS", 4, () => { foreach (var o in node) d.Write(names.IndexOf(o.Model) | (version == 8 ? 0 : 0x300000)); });
            Array(version == 8 ? "AXISX" : "AXIS", version == 8 ? 8 : 12, () =>
            {
                foreach (var o in node)
                {
                    if (version == 8) { d.Write((float)o.AxisX); d.Write((float)o.AxisZ); continue; }
                    foreach (var v in new[] { o.AxisX, 0, o.AxisZ, -o.AxisZ, 0, o.AxisX }) d.Write((ushort)Math.Round(v * 32767 + 32768));
                }
            });
        }
        h.Write(new byte[40]);
        h.Flush();

        using var file = new MemoryStream();
        var f = new BinaryWriter(file);
        f.Write(2);
        f.Write(0x30);
        f.Write(32 + head.Length);
        f.Write(new byte[16]);
        f.Write(head.ToArray());
        f.Write(data.ToArray());
        f.Flush();
        return file.ToArray();
    }

    private static void ReadingSigns()
    {
        Section("Signs out of DCS's scenery");

        // Havadarya's A, as it stands there: a board on either side, the letter outside or inside.
        (string, double, double, double, double)[] havadarya =
        {
            ("house", 1100, -510, 1, 0),
            ("course_26_08", 1000, -500, -0.982, 0.191), ("a_block", 1000.29, -498.5, -0.982, 0.191),
            ("course_26_08", 1006, -473, -0.982, 0.191), ("a_block", 1006.29, -471.5, -0.982, 0.191),
        };
        (string, double, double, double, double)[] second = { ("tree", 1200, -400, 1, 0), ("a_left", 1050, -480, 1, 0) };
        foreach (var version in new[] { 9, 8 })
        {
            using var file = new MemoryStream(Scenery(version, havadarya, second));
            var read = SceneryFile.Read(file, TaxiSignReader.IsSign);
            Eq($"version {version}: the signs and nothing else", string.Join(" ", read.Select(o => o.Model)), "course_26_08 a_block course_26_08 a_block");
            Check("in their places", read[2].Position.DistanceTo(P(1006, -473)) < 0.01, $"{read[2].Position}");
            var points = TaxiSignReader.HoldingPoints(read);
            Check("two boards, one holding point halfway", points.Count == 1 && points[0] is { Taxiway: "A", Runways: "26-08" } && points[0].Position.DistanceTo(P(1003, -486.5)) < 0.01,
                string.Join(" ", points));
        }
        foreach (var bytes in new[] { new byte[100], System.Text.Encoding.ASCII.GetBytes(new string('x', 500)) })
        {
            var refused = false;
            try { SceneryFile.Read(new MemoryStream(bytes), TaxiSignReader.IsSign); }
            catch (InvalidDataException) { refused = true; }
            Check("another file is refused, not guessed at", refused);
        }

        Section("What a board says");

        // Reading direction east (z): the tiles left to right, the runway sign first or last.
        string Board(params (string Model, double At)[] tiles) => string.Join(" ", TaxiSignReader.HoldingPoints(tiles
            .Select(t => new SceneryObject(t.Model, P(50, t.At), P(0, 1))).ToList()).Select(p => $"{p.Taxiway}:{p.Runways}"));
        Eq("left to right after the runway", Board(("course_12r_30l", 0), ("k_new", 1), ("yellow_1", 1.9), ("yellow_2", 2.8)), "K12:12R-30L");
        Eq("and before it", Board(("course_12r_30l", 0), ("yellow_2", -1), ("yellow_1", -1.9), ("k_new", -2.8)), "K12:12R-30L");
        Eq("a small letter at the end", Board(("course_12l_30r", 0), ("m_new", 1), ("yellow_1", 1.9), ("yellow_3", 2.8), ("yellow_a", 3.7)), "M13A:12L-30R");
        Eq("the next board is another matter", Board(("course_31-13", 0), ("b_block", 1.5), ("c_block", 4)), "B:31-13");
        Eq("one runway end", Board(("course_31", 0), ("a_block", 1)), "A:31");
        Eq("the way to a runway is no holding point", Board(("course_31", 0), ("arrow_w", 1), ("yellow_m", 1.9)), "");
        Eq("two different names: none", Board(("course_31", 0), ("a_block", 1), ("b_block", -1)), ":31");
        Eq("the back of another sign does not count", string.Join(" ", TaxiSignReader.HoldingPoints(new[]
        {
            new SceneryObject("course_31", P(50, 0), P(0, 1)), new SceneryObject("a_block", P(50, 1), P(0, -1)),
        }).Select(p => $"{p.Taxiway}:{p.Runways}")), ":31");
        Eq("boards of two taxiways are not paired", Board(("course_31", 0), ("a_block", 1), ("course_31", 40), ("b_block", 41)), "A:31 B:31");

        // The Germany map's way: single figures, and everything against the tile's own direction.
        Eq("Celle's B", Board(("course_8", 0), ("course_0", 0.4), ("course_dash", 0.8), ("course_6", 1.25), ("course_2", 1.7), ("b_black", 2.35)), "B:26-08");
        Eq("Wunstorf's E1, read from the right", Board(("course_0", 0), ("course_2", 0.4), ("course_dash", 0.8), ("course_2", 1.25), ("course_0", 1.7), ("1_black", 2.35), ("e_black", 3.3)), "E1:02-20");
        Eq("a runway with sides", Board(("course_l", 0), ("course_6", 0.4), ("course_2", 0.8), ("course_dash", 1.2), ("course_r", 1.6), ("course_8", 2.05), ("course_0", 2.45), ("d_black", 3.15)), "D:08R-26L");
        Eq("an arrow beside it: the way there, no holding point", Board(("course_7", 0), ("course_2", 0.4), ("arrow_f", 1.1)), "");
        Eq("tiles standing twice", Board(("course_7", 0), ("course_7", 0.01), ("course_2", 0.4), ("course_2", 0.41), ("c_black", 1.1), ("c_black", 1.11)), "C:27");
        Eq("a one and an O are ten", Board(("course_7", 0), ("course_2", 0.4), ("o_black", 1.1), ("1_black", 2.05)), "10:27");
        Eq("a number torn apart is none", Board(("course_7", 0), ("course_2", 0.4), ("4_black", 1.1), ("2_black", 3.9)), ":27");
        Eq("no runway, no sign", Board(("course_7", 0), ("a_black", 0.7)), "");
        Eq("a yellow tile is only a direction there", Board(("course_7", 0), ("course_2", 0.4), ("yellow_d", 1.1)), ":27");

        Section("Map coordinates without a mission");

        var gulf = new MapProjection(57, 75756, -2894933);
        Check("to the map", gulf.ToMap(24.2482, 54.5477).DistanceTo(P(-211037.52, -173240.09)) < 0.1, $"{gulf.ToMap(24.2482, 54.5477)}");
        var (lat, lon) = gulf.ToGeo(P(-211037.52, -173240.09));
        Check("and back", Math.Abs(lat - 24.2482) < 1e-6 && Math.Abs(lon - 54.5477) < 1e-6, $"{lat} {lon}");
        var kola = new MapProjection(21, -62702, -7543625);
        var far = kola.ToMap(69.8, 41);
        Check("far north and far from the meridian", kola.ToGeo(far) is var (a, o) && Math.Abs(a - 69.8) < 1e-6 && Math.Abs(o - 41) < 1e-6, $"{far}");
        string Beacon(double y, double x)
        {
            var at = gulf.ToMap(y, x);
            return string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{{ beaconId = 'a'; position = {{ {at.X:0.000000}, 12.5, {at.Z:0.000000} }}; direction = 1.0; positionGeo = {{ latitude = {y:0.000000}, longitude = {x:0.000000} }}; }};\n");
        }
        var fitted = MapProjection.FromBeacons(Beacon(24.2, 54.5) + Beacon(25.3, 55.4) + Beacon(27.2, 56.4) + Beacon(29.5, 52.6) + Beacon(30.3, 57.0));
        Check("a map nobody listed, from its beacons", fitted is { Meridian: 57 } && Math.Abs(fitted.East - 75756) < 1 && Math.Abs(fitted.North + 2894933) < 1, $"{fitted}");
        Check("too few beacons give nothing", MapProjection.FromBeacons(Beacon(24.2, 54.5)) == null);

        Section("Signs onto the airfields");

        var known = new List<ChartAirfield>
        {
            new() { Name = "One", Lat = 24.2482, Lon = 54.5477, TowerVhfMhz = 126.5, Signs = { new ChartSign { Taxiway = "OLD", Lat = 24.2482, Lon = 54.5477 } } },
            new() { Name = "Two", Lat = 25.2564, Lon = 55.3642 },
            new() { Name = "Three", Lat = 27.2181, Lon = 56.3778, Signs = { new ChartSign { Taxiway = "Q", Lat = 27.2181, Lon = 56.3778 } } },
        };
        var assigned = TaxiSignReader.Assign(new[] { new TaxiSign("K1", "13L-31R", gulf.ToMap(24.24821, 54.5477)), new TaxiSign("X", "", P(0, 0)) }, known, new List<ChartAirfield>(), gulf);
        Eq("to the nearest, instead of what was known; one far from all is dropped; signs gone from DCS go here too", string.Join(" ", assigned.Select(f => $"{f.Name}:{string.Join(",", f.Signs.Select(s => s.Taxiway))}")), "One:K1 Three:");
        Check("frequencies are kept, what was known is untouched", assigned[0].TowerVhfMhz == 126.5 && known[0].Signs[0].Taxiway == "OLD" && known[2].Signs.Count == 1);

        Eq("Al Ain's holding points", string.Join(" ", AirfieldChartBook.BuiltIn.Airfield("PersianGulf", "Al Ain Intl")!.Signs.Select(s => s.Taxiway)), "A B C D E");
        Eq("Batumi's holding points", string.Join(" ", AirfieldChartBook.BuiltIn.Airfield("Caucasus", "Batumi")!.Signs.Select(s => $"{s.Taxiway}:{s.Runways}")), "A:31-13 B:31");
    }
}
