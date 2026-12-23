using System.Globalization;
using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// The radio wheel's logic, without its window: which slices it has, what it types, which slice a
/// hat points at, and the file it hands to the client hook. The window itself cannot be tested
/// here - it needs a desktop - so everything it decides is decided in Darkstar.Core.
/// </summary>
internal static class RadioWheelTests
{
    public static void Run()
    {
        Section("The slices");

        var settings = new WheelSettings();
        var top = RadioWheel.Build(settings);

        Eq("the top level, clockwise from the top",
            string.Join(", ", top.Select(i => i.Label)),
            "Bogey dope, Threat check, Picture, Position, Threat circle, Airfield, Radio check");
        Check("no level has more slices than an eight-way hat has directions, minus one to spare",
            top.Count <= RadioWheel.MaxSlices && top.All(i => (i.Children?.Count ?? 0) <= RadioWheel.MaxSlices));

        var circle = top.Single(i => i.Label == "Threat circle");
        Eq("the threat circle opens its distances, then Off",
            string.Join(", ", circle.Children!.Select(i => i.Label)), "20 NM, 30 NM, 40 NM, 60 NM, 80 NM, Off");
        var airfield = top.Single(i => i.Label == "Airfield");
        Eq("the airfield calls sit one level down",
            string.Join(", ", airfield.Children!.Select(i => i.Label)), "Runway in use, ATIS, Divert, Request taxi, Taxi to parking, Say again taxi");
        var position = top.Single(i => i.Label == "Position");
        Eq("the alpha check and the ground targets share the position wheel",
            string.Join(", ", position.Children!.Select(i => i.Label)), "Alpha check, Target near me, Target on my route");
        Check("only the two ground-target calls need them switched on",
            position.Children!.Count(i => i.NeedsGroundTargets) == 2 && !position.Children![0].NeedsGroundTargets &&
            top.SelectMany(i => i.Children ?? new[] { i }).Count(i => i.NeedsGroundTargets) == 2);
        Check("a door to a sub-wheel sends nothing itself",
            circle.ChatText == null && airfield.ChatText == null && position.ChatText == null);

        // Every slice must be reachable by the hat on every level - the reason the airfield calls
        // moved into a sub-wheel when the threat circle arrived.
        foreach (var level in new[] { ("top", top), ("position", position.Children!), ("threat circle", circle.Children!), ("airfield", airfield.Children!) })
        {
            var reached = Enumerable.Range(0, 8)
                .Select(d => RadioWheel.SliceForHat(d * 4500, level.Item2.Count))
                .Where(x => x != null)
                .Select(x => x!.Value)
                .Distinct()
                .Count();
            Check($"every slice of the {level.Item1} level has a hat direction", reached == level.Item2.Count,
                $"{reached} of {level.Item2.Count}");
        }

        Section("What a pick types");

        var picture = top.Single(i => i.Label == "Picture");
        Eq("marker, callsign, colon, the menu label", RadioWheel.ChatLine(settings, picture), "» Overlord: Picture");
        Eq("a distance types the threat circle with its radius",
            RadioWheel.ChatLine(settings, circle.Children![2]), "» Overlord: Threat circle 40");

        // Every leaf must come out of the other end as what it was: the server hook strips the
        // marker and the callsign, ChatBridge matches a menu call, and the threat circle goes
        // through the same classifier and radius parser as the spoken call.
        var intel = new DcsIntelService(new AppConfig());
        var leaves = top.SelectMany(i => i.OpensSubWheel ? i.Children! : new[] { i }).ToList();
        Check("there are thirteen calls and six circle choices to check", leaves.Count == 19, $"{leaves.Count}");

        foreach (var leaf in leaves)
        {
            var line = RadioWheel.ChatLine(settings, leaf);
            var text = line[(line.IndexOf(':') + 1)..].Trim();
            var call = ChatBridge.MatchCall(text);

            if (leaf.Label.EndsWith(" NM", StringComparison.Ordinal))
            {
                var radius = int.Parse(leaf.Label[..^3]);
                Check($"\"{text}\" starts a circle of {radius} NM",
                    call == null && intel.Classify(text) == IntelRequestKind.ThreatCircleStart
                    && Math.Abs(intel.ParseRequestedRadiusNm(text) - radius) < 0.01,
                    $"{intel.Classify(text)}, {intel.ParseRequestedRadiusNm(text)}");
            }
            else if (leaf.Label == "Off")
            {
                Check($"\"{text}\" cancels the circle",
                    call == null && intel.Classify(text) == IntelRequestKind.ThreatCircleCancel, $"{intel.Classify(text)}");
            }
            else
            {
                Check($"\"{text}\" is understood as {leaf.Label}", call?.MenuLabel == leaf.Label, call?.Id ?? "no call");
            }
        }

        Check("the marker is one the server hook accepts",
            ReadSource("dcs/Scripts/Hooks/" + ChatBridge.HookFileName).Contains("'\\194\\187'", StringComparison.Ordinal)
            && settings.Marker == "\u00bb");

        Check("the radii come from the settings",
            string.Join(",", RadioWheel.Build(new WheelSettings { ThreatCircleRadii = new() { 10, 25 } })
                .Single(i => i.Label == "Threat circle").Children!.Select(i => i.Label)) == "10 NM,25 NM,Off");

        Section("The hat");

        void Points(int pov, int? expected) =>
            Eq($"POV {pov}", RadioWheel.SliceForHat(pov, 8)?.ToString() ?? "centred", expected?.ToString() ?? "centred");

        Points(0, 0);          // forward: the top slice
        Points(4500, 1);       // forward-right
        Points(9000, 2);       // right
        Points(18000, 4);      // back: the bottom slice
        Points(27000, 6);      // left
        Points(31500, 7);      // forward-left
        Points(35900, 0);      // just left of forward is still the top
        Points(2000, 0);       // a hat that reads a few degrees off still lands on the slice it means
        Points(65535, null);   // centred
        Points(-1, null);
        Check("no slices, no slice", RadioWheel.SliceForHat(0, 0) == null);

        Section("The file the client hook sends");

        var folder = Path.Combine(Path.GetTempPath(), "darkstar-wheel-" + Guid.NewGuid().ToString("N")[..8], "Out");
        try
        {
            var first = RadioWheel.Write(folder, "» Overlord: Picture");
            var second = RadioWheel.Write(folder, "» Overlord: Bogey dope\r\nsecond line");

            Check("written as .txt", first.EndsWith(".txt", StringComparison.Ordinal) && File.Exists(first));
            Check("no .tmp left behind", Directory.GetFiles(folder, "*.tmp").Length == 0);
            Check("named so that sorting by name is the order of the picks",
                string.CompareOrdinal(Path.GetFileName(first), Path.GetFileName(second)) < 0,
                $"{Path.GetFileName(first)} / {Path.GetFileName(second)}");

            var bytes = File.ReadAllBytes(first);
            Check("UTF-8 without a byte order mark, which Lua would send as part of the line",
                bytes.Length > 3 && !(bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF));
            Eq("one line, as typed", File.ReadAllText(first), "» Overlord: Picture\n");
            Eq("a line break inside a pick cannot become a second chat line",
                File.ReadAllText(second), "» Overlord: Bogey dope  second line\n");
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true); } catch { /* temp */ }
        }

        Check("the outbox is the folder the client hook watches",
            RadioWheel.OutboxFolder.EndsWith(Path.Combine("Darkstar-Wheel", "Out"), StringComparison.Ordinal));

        var hook = ReadSource("dcs/Scripts/Hooks/Darkstar-Wheel.lua");
        Check("which reads it under the same name",
            hook.Contains("local wheelDir = tmp .. '\\\\Darkstar-Wheel'", StringComparison.Ordinal)
            && hook.Contains("local outDir = wheelDir .. '\\\\Out'", StringComparison.Ordinal));
        Check("and leaves the server's answer where the wheel looks for it",
            WheelState.FilePath.EndsWith(Path.Combine("Darkstar-Wheel", "State.txt"), StringComparison.Ordinal)
            && hook.Contains("local stateFile = wheelDir .. '\\\\State.txt'", StringComparison.Ordinal));
        Check("from TMP before TEMP, the order Windows and Path.GetTempPath use",
            hook.Contains("os.getenv('TMP') or os.getenv('TEMP')", StringComparison.Ordinal));
        Check("and sends only to the own side", hook.Contains("net.send_chat, line, false", StringComparison.Ordinal));
        Check("and only as a client", hook.Contains("multiplayer == true and server == false", StringComparison.Ordinal));

        Section("The player's settings");

        var temp = Path.Combine(Path.GetTempPath(), "darkstar-wheel-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var path = Path.Combine(temp, "wheel.json");

            var missing = WheelSettings.Load(path, out var noFile);
            Check("no file gives the defaults, quietly", noFile == null && missing.Callsign == "Overlord" && missing.KeyCode == 0x91);

            var changed = new WheelSettings { Callsign = "Magic", JoystickId = 2, JoystickButton = 5, Size = 0.6 };
            Check("saved", changed.Save(path) == null);
            var back = WheelSettings.Load(path, out var none);
            Check("and read back", none == null && back.Callsign == "Magic" && back.JoystickId == 2 && back.JoystickButton == 5
                && Math.Abs(back.Size - 0.6) < 1e-9);

            File.WriteAllText(path, "{ this is not json");
            var broken = WheelSettings.Load(path, out var problem);
            Check("a broken file still gives a working wheel, and says why",
                problem != null && broken.Callsign == "Overlord", problem ?? "no problem reported");

            File.WriteAllText(path, "{ \"Callsign\": \"  \", \"Marker\": \"\", \"JoystickId\": 40, \"JoystickButton\": 99, \"Size\": 7, \"ThreatCircleRadii\": [0, 500, 40, 40] }");
            var repaired = WheelSettings.Load(path, out _);
            Check("hand-edited nonsense is repaired rather than used",
                repaired.Callsign == "Overlord" && repaired.Marker == "»" && repaired.JoystickId == -1
                && repaired.JoystickButton == 0 && repaired.Size <= 0.95
                && string.Join(",", repaired.ThreatCircleRadii) == "40",
                $"{repaired.Callsign} {repaired.Marker} {repaired.JoystickId} {repaired.JoystickButton} {repaired.Size}");
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { /* temp */ }
        }

        Section("The wheel program");

        var app = ReadSource("src/Darkstar.Wheel/WheelApp.cs");
        Check("it only reacts while DCS is in front - the key types normally everywhere else",
            app.Contains("if (!_wheel.Visible && !DcsInFront()) return false;", StringComparison.Ordinal));
        Check("the hook delegate is kept in a field, so it is not collected under user32",
            app.Contains("_hookProc = OnKeyboard;", StringComparison.Ordinal));
        Check("a key swallowed on the way down is swallowed on the way up",
            app.Contains("if (up && _swallowed.Remove(vk)) return (IntPtr)1;", StringComparison.Ordinal));
        Check("and it says so when a pick was not picked up",
            app.Contains("was not sent", StringComparison.Ordinal));

        var window = ReadSource("src/Darkstar.Wheel/WheelWindow.cs");
        var painter = ReadSource("src/Darkstar.Wheel/WheelPainter.cs");
        Check("the wheel never takes the focus or a click from DCS",
            window.Contains("WS_EX_NOACTIVATE", StringComparison.Ordinal) && window.Contains("WS_EX_TRANSPARENT", StringComparison.Ordinal)
            && window.Contains("ShowWithoutActivation => true", StringComparison.Ordinal));
        Check("slice 1 is drawn at the top, where the hat's forward points",
            painter.Contains("var mid = i * sweep - 90;", StringComparison.Ordinal));
        Check("a sub-wheel waits for the hat to come back to the centre before it picks",
            app.Contains("_hatWasCentred = false;", StringComparison.Ordinal)
            && app.Contains("if (hatSlice == null) _hatWasCentred = true;", StringComparison.Ordinal));

        Section("Enter sends the last call again, + and - resize");

        Check("Enter with nothing highlighted repeats, and so does 0",
            app.Contains("if (_wheel.Highlighted is { } marked) Take(marked);", StringComparison.Ordinal)
            && app.Contains("else Repeat();", StringComparison.Ordinal)
            && app.Contains("if (vk is 0x30 or 0x60) { Repeat(); return true; }", StringComparison.Ordinal));
        Check("+ and - on both keyboards change the size",
            app.Contains("if (vk is 0xBB or 0x6B) { ChangeSize(+1); return true; }", StringComparison.Ordinal)
            && app.Contains("if (vk is 0xBD or 0x6D) { ChangeSize(-1); return true; }", StringComparison.Ordinal));
        Check("and every pick is remembered for the repeat", app.Contains("_settings.Remember(item, what);", StringComparison.Ordinal));

        Eq("a step bigger", WheelSettings.StepSize(0.5, +1).ToString(CultureInfo.InvariantCulture), "0.55");
        Eq("a step smaller", WheelSettings.StepSize(0.5, -1).ToString(CultureInfo.InvariantCulture), "0.45");
        Eq("never past the largest", WheelSettings.StepSize(WheelSettings.MaxSize, +1).ToString(CultureInfo.InvariantCulture), "0.95");
        Eq("nor below the smallest", WheelSettings.StepSize(WheelSettings.MinSize, -1).ToString(CultureInfo.InvariantCulture), "0.25");
        Eq("and no 0.30000000000000004 in the file", WheelSettings.StepSize(0.25, +1).ToString(CultureInfo.InvariantCulture), "0.3");

        var fresh = new WheelSettings();
        Check("no last call before the first pick", fresh.LastCall == null);
        var top = RadioWheel.Build(fresh);
        var circleDoor = top.First(i => i.OpensSubWheel && i.Icon == WheelIcon.ThreatCircle);
        fresh.Remember(circleDoor.Children![2], "Threat circle 40 NM");
        Check("after one, it is that call - label, chat text, group",
            fresh.LastCall is { Label: "Threat circle 40 NM", ChatText: "Threat circle 40", Group: WheelGroup.Tactical },
            $"{fresh.LastCall}");
        Check("a door is never remembered - Enter must send, not open", Remembers(top.First(i => i.OpensSubWheel)) == null);

        var folder = Path.Combine(Path.GetTempPath(), "darkstar-wheel-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(folder, "wheel.json");
            fresh.Size = 0.65;
            Check("it is saved", fresh.Save(path) == null);
            var back = WheelSettings.Load(path, out _);
            Check("and survives a restart, with the size", back.LastCall?.ChatText == "Threat circle 40" && Math.Abs(back.Size - 0.65) < 1e-9);

            File.WriteAllText(path, "{ \"LastChatText\": \"Picture\\nBogey dope\", \"LastGroup\": 99 }");
            var repaired = WheelSettings.Load(path, out _);
            Check("a hand-edited one is repaired, not obeyed: one line, a known group",
                repaired.LastChatText == "Picture Bogey dope" && repaired.LastGroup == WheelGroup.Tactical, repaired.LastChatText);

            Section("What the server tells the wheel");

            var full = new WheelState(Tactical: true, Airfield: false, ThreatCircle: true, GroundTargets: true);
            Eq("in the hook's words", full.Describe(), "tactical on, airfield off, threat circle on, ground targets on");
            Check("read back the same", WheelState.Parse(full.Describe()) == full);
            Check("also from the whole chat line",
                WheelState.Parse("» Overlord wheel: tactical on, airfield off, threat circle on, ground targets on") == full);
            Check("a part that is missing counts as answered - a newer server never greys out by accident",
                WheelState.Parse("tactical off") is { Tactical: false, Airfield: true, ThreatCircle: false });
            Check("except the ground targets: a server that does not mention them does not know them",
                WheelState.Parse("tactical on, airfield on, threat circle off") is { GroundTargets: false });
            Check("\"offline\": the bot is not running there", WheelState.Parse("wheel: offline") is { Online: false });
            Check("nonsense is no state", WheelState.Parse("hello") == null && WheelState.Parse("") == null && WheelState.Parse(null) == null);

            var statePath = Path.Combine(folder, "State.txt");
            File.WriteAllText(statePath, "wheel: tactical on, airfield off, threat circle off\n");
            Check("the client hook's file is read", WheelState.Load(statePath, DateTime.UtcNow) is { Airfield: false });
            Check("unless it is older than a mission can be",
                WheelState.Load(statePath, DateTime.UtcNow + WheelState.MaxAge + TimeSpan.FromMinutes(1)) == null);
            Check("no file, no state", WheelState.Load(Path.Combine(folder, "none.txt"), DateTime.UtcNow) == null);

            var airfieldDoor = top.First(i => i.OpensSubWheel && i.Group == WheelGroup.Airfield);
            var pictureSlice = top.First(i => i.ChatText == "Picture");
            var radioCheck = top.First(i => i.Group == WheelGroup.Radio);
            var off = circleDoor.Children!.Last();
            var noAirfield = new WheelState(Tactical: true, Airfield: false, ThreatCircle: false);

            Check("without a state, every slice works - as before", top.All(i => WheelState.Serves(null, i)) && WheelState.Serves(null, off));
            Check("a server without airfield replies greys out the airfield wheel", !WheelState.Serves(noAirfield, airfieldDoor));
            Check("but not the tactical calls", WheelState.Serves(noAirfield, pictureSlice));
            Check("Off needs a circle to cancel", !WheelState.Serves(noAirfield, off) && WheelState.Serves(noAirfield with { ThreatCircle = true }, off));
            Check("and the threat-circle door stays open for starting one", WheelState.Serves(noAirfield, circleDoor));
            Check("the radio check always works", WheelState.Serves(new WheelState(false, false, false), radioCheck));

            var positionDoor = top.First(i => i.Label == "Position");
            var targetNearMe = positionDoor.Children!.First(i => i.NeedsGroundTargets);
            Check("ground targets off: their slices are grey", !WheelState.Serves(noAirfield, targetNearMe));
            Check("but the position wheel stays open for the alpha check", WheelState.Serves(noAirfield, positionDoor));
            Check("ground targets on: their slices work", WheelState.Serves(noAirfield with { GroundTargets = true }, targetNearMe));
            Check("unless no radio answers tactical calls at all",
                !WheelState.Serves(new WheelState(false, true, false, GroundTargets: true), targetNearMe));
            Eq("a grey target slice says why", WheelState.WhyNot(noAirfield, targetNearMe), "not on this server");
            Check("a bot that is not running greys out nothing - the hub says so instead",
                top.All(i => WheelState.Serves(new WheelState(false, false, false, Online: false), i)));
            Eq("a grey slice says why", WheelState.WhyNot(noAirfield, airfieldDoor), "not on this server");
            Eq("Off says there is none", WheelState.WhyNot(noAirfield, off), "none running");

            Check("greyed out in place, never removed - every slice is drawn, each asked whether it works",
                painter.Contains("var serves = items.Select(item => WheelState.Serves(picture.State, item)).ToArray();", StringComparison.Ordinal)
                && painter.Contains("for (var i = 0; i < items.Count; i++)", StringComparison.Ordinal));
            Check("and a greyed slice sends nothing", app.Contains("if (!_wheel.Serves(item))", StringComparison.Ordinal));
            Check("the state is read at every opening", app.Contains("WheelState.Load(WheelState.FilePath, DateTime.UtcNow)", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { /* best effort */ }
        }

        Section("The way there: bot, server hook, client hook");

        Eq("the bot's file", ChatBridge.WheelStateContent(true, false, true, new[] { "Mobius 1-1", " ", "Mobius 1-1", "[ISAF] Viper" }),
            "darkstar-wheel 1\ntactical=1\nairfield=0\ntargets=1\ncircle=Mobius 1-1\ncircle=[ISAF] Viper\n");

        var bot = ReadSource("src/Darkstar.Bot/BotService.cs");
        Check("the bot writes it when it changes", bot.Contains("if (wheelState != lastWheelState)", StringComparison.Ordinal)
            && bot.Contains("threatCircles?.PlayersWithCircle()", StringComparison.Ordinal));
        Check("with the ground targets only where a radio answers tactical calls",
            bot.Contains("anyTactical && config.DcsTargetEnabled", StringComparison.Ordinal));

        var server = ReadSource("dcs/Scripts/Hooks/Darkstar-ChatBridge.lua");
        Check("the server hook reads wheel.txt", server.Contains("local wheelFile = base .. '\\\\wheel.txt'", StringComparison.Ordinal)
            && server.Contains("first ~= 'darkstar-wheel 1'", StringComparison.Ordinal));
        Check("and writes the line in the words WheelState reads",
            server.Contains("'%s %s wheel: tactical %s, airfield %s, threat circle %s, ground targets %s'", StringComparison.Ordinal)
            && new WheelState(true, true, true, true).Describe() == "tactical on, airfield on, threat circle on, ground targets on");
        Check("the server hook reads the ground targets, off when the bot does not mention them",
            server.Contains("elseif key == 'targets' then state.targets = (value == '1')", StringComparison.Ordinal)
            && server.Contains("targets = false, circles = {}", StringComparison.Ordinal));
        Check("only to the player, and only when it changed",
            server.Contains("pcall(net.send_chat_to, line, id, serverId)", StringComparison.Ordinal) && server.Contains("if line ~= user.sent then", StringComparison.Ordinal));
        Check("only to players who used the wheel", server.Contains("if trim(msg):sub(1, #MARKERS[1]) == MARKERS[1] then", StringComparison.Ordinal));
        Check("and a state line typed by a player is hidden, not believed",
            server.Contains("if text:lower():sub(1, 6) == 'wheel:' then return '' end", StringComparison.Ordinal));

        var client = ReadSource("dcs/Scripts/Hooks/Darkstar-Wheel.lua");
        Check("the client hook keeps the server's line for the wheel",
            client.Contains("function cb.onChatMessage(message, from)", StringComparison.Ordinal) && client.Contains("State.txt", StringComparison.Ordinal));
        Check("from the server only", client.Contains("from ~= serverId then return end", StringComparison.Ordinal));
        Check("and forgets it between missions", client.Contains("function cb.onMissionLoadBegin() forgetState() end", StringComparison.Ordinal)
            && client.Contains("function cb.onSimulationStop() forgetState() end", StringComparison.Ordinal));

        Section("Reset");

        var used = new WheelSettings
        {
            Callsign = "Magic", Marker = "@", KeyCode = 0x7A, KeyName = "F11", JoystickId = 2, JoystickButton = 5,
            UseHat = false, Size = 0.8, ThreatCircleRadii = new List<int> { 15, 25 },
        };
        used.Remember(top.First(i => i.ChatText == "Picture"), "Picture");
        Eq("what opens it, in words", used.DescribeBinding(), "F11 or button 5 on joystick 3");

        used.Reset(everything: false);
        Eq("a reset brings back Scroll Lock and no button", used.DescribeBinding(), "Scroll Lock");
        Check("the hat on, the normal size, no last call", used.UseHat && Math.Abs(used.Size - 0.5) < 1e-9 && used.LastCall == null);
        Check("and keeps what the wheel talks to", used.Callsign == "Magic" && used.Marker == "@" && used.ThreatCircleRadii.SequenceEqual(new[] { 15, 25 }));
        used.Reset(everything: true);
        Check("everything: the callsign, marker and radii too",
            used.Callsign == "Overlord" && used.Marker == "»" && used.ThreatCircleRadii.SequenceEqual(new WheelSettings().ThreatCircleRadii));
        Eq("nothing at all", new WheelSettings { KeyCode = 0, JoystickId = -1 }.DescribeBinding(), "No key or button");

        var resetFolder = Path.Combine(Path.GetTempPath(), "darkstar-wheel-reset-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(resetFolder);
        try
        {
            var file = Path.Combine(resetFolder, "wheel.json");
            Check("no file, no backup", WheelSettings.Backup(file) == null);
            new WheelSettings { KeyName = "F11", KeyCode = 0x7A }.Save(file);
            var backup = WheelSettings.Backup(file);
            Check("the file before the reset is kept as wheel.json.bak",
                backup == file + ".bak" && WheelSettings.Load(backup!, out _).KeyName == "F11");
        }
        finally
        {
            Directory.Delete(resetFolder, recursive: true);
        }

        Section("The status window's checks");

        var ok = new WheelEnvironment(true, null, new[] { new WheelHookFolder("DCS", true, true) }, true,
            new WheelState(true, true, false), 0);
        string Lines(WheelSettings s, WheelEnvironment e) =>
            string.Join(" | ", WheelChecks.Build(s, e).Select(c => $"{WheelChecks.Symbol(c.Level)} {c.Title}"));

        Eq("all in place", Lines(new WheelSettings(), ok),
            "✓ Wheel key: Scroll Lock | • No joystick button | ✓ Saved Games\\DCS: DCS hook installed | • DCS is running | " +
            "✓ Server answers: tactical on, airfield on, threat circle off");
        Check("nothing opens it: a problem",
            WheelChecks.Build(new WheelSettings { KeyCode = 0 }, ok)[0] is { Level: WheelCheckLevel.Problem, Title: "Nothing opens the wheel" });
        Check("no keyboard hook: the key is a problem",
            WheelChecks.Build(new WheelSettings(), ok with { KeyboardHookActive = false })[0].Level == WheelCheckLevel.Problem);
        var withButton = new WheelSettings { JoystickId = 1, JoystickButton = 4 };
        Check("the button's joystick unplugged: a warning that says to learn it again",
            WheelChecks.Build(withButton, ok with { JoystickConnected = false })[1] is { Level: WheelCheckLevel.Warning } unplugged &&
            unplugged.Detail.Contains("learn the button again", StringComparison.Ordinal));
        Check("connected: fine", WheelChecks.Build(withButton, ok with { JoystickConnected = true })[1].Level == WheelCheckLevel.Ok);

        var twoDcs = ok with { Hooks = new[] { new WheelHookFolder("DCS", true, true), new WheelHookFolder("DCS.openbeta", false, false) } };
        Check("one DCS without the hook while another has it: a warning",
            WheelChecks.Build(new WheelSettings(), twoDcs).Any(c => c is { Level: WheelCheckLevel.Warning, Title: "Saved Games\\DCS.openbeta: no DCS hook" }));
        Check("no hook anywhere: a problem",
            WheelChecks.Build(new WheelSettings(), ok with { Hooks = new[] { new WheelHookFolder("DCS", false, false) } })
                .Any(c => c is { Level: WheelCheckLevel.Problem, Title: "Saved Games\\DCS: no DCS hook" }));
        Check("an older hook: a warning",
            WheelChecks.Build(new WheelSettings(), ok with { Hooks = new[] { new WheelHookFolder("DCS", true, false) } })
                .Any(c => c is { Level: WheelCheckLevel.Warning, Title: "Saved Games\\DCS: an older DCS hook" }));
        Check("no DCS in Saved Games at all: a problem",
            WheelChecks.Build(new WheelSettings(), ok with { Hooks = Array.Empty<WheelHookFolder>() })
                .Any(c => c is { Level: WheelCheckLevel.Problem, Title: "No DCS found in Saved Games" }));
        Check("no server answer yet: information, not a fault",
            WheelChecks.Build(new WheelSettings(), ok with { State = null }).Any(c => c is { Level: WheelCheckLevel.Info, Title: "No answer from a server yet" }));
        Check("the bot not running there: a warning",
            WheelChecks.Build(new WheelSettings(), ok with { State = new WheelState(true, true, true, Online: false) })
                .Any(c => c.Level == WheelCheckLevel.Warning && c.Title.Contains("not running", StringComparison.Ordinal)));
        Check("picks not sent: a problem",
            WheelChecks.Build(new WheelSettings(), ok with { UnsentPicks = 2 }).Any(c => c is { Level: WheelCheckLevel.Problem, Title: "2 pick(s) not sent" }));

        Check("client DCS folders, not a dedicated server's",
            WheelChecks.IsClientDcsFolder("DCS") && WheelChecks.IsClientDcsFolder("DCS.openbeta") &&
            !WheelChecks.IsClientDcsFolder("DCS.server") && !WheelChecks.IsClientDcsFolder("DCS.openbeta_server") &&
            !WheelChecks.IsClientDcsFolder("Halo"));

        var games = Path.Combine(Path.GetTempPath(), "darkstar-saved-games-" + Guid.NewGuid().ToString("N"));
        try
        {
            void Hook(string dcs, string content)
            {
                var folder = Path.Combine(games, dcs, "Scripts", "Hooks");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, WheelChecks.HookFile), content);
            }

            Hook("DCS", "-- current");
            Hook("DCS.openbeta", "-- old");
            Directory.CreateDirectory(Path.Combine(games, "DCS.server"));
            Directory.CreateDirectory(Path.Combine(games, "DCS.mt"));
            var shipped = Path.Combine(games, "shipped.lua");
            File.WriteAllText(shipped, "-- current");

            Eq("the hooks found, compared with the one installed",
                string.Join(" ", WheelChecks.FindHooks(games, shipped).Select(h => $"{h.Name}:{(h.Installed ? h.Current ? "current" : "old" : "none")}")),
                "DCS:current DCS.mt:none DCS.openbeta:old");
            Check("no Saved Games folder: nothing, no exception", WheelChecks.FindHooks(Path.Combine(games, "missing"), shipped).Count == 0);
        }
        finally
        {
            if (Directory.Exists(games)) Directory.Delete(games, recursive: true);
        }

        var wheelApp = ReadSource("src/Darkstar.Wheel/WheelApp.cs");
        var wheelProgram = ReadSource("src/Darkstar.Wheel/Program.cs");
        Check("the tray opens the status window, also by double-click",
            wheelApp.Contains("\"Status and keys...\"", StringComparison.Ordinal) && wheelApp.Contains("_tray.DoubleClick += (_, _) => ShowStatus();", StringComparison.Ordinal));
        Check("trying the wheel sends nothing", wheelApp.Contains("if (_trying)\n        {\n            _wheel.ShowStatus($\"Would send: {what}\");", StringComparison.Ordinal));
        Check("and is not closed for DCS not being in front", wheelApp.Contains("if (_wheel.Visible && !_trying && !DcsInFront()) CloseWheel();", StringComparison.Ordinal));
        Check("a reset keeps a backup first", wheelApp.Contains("WheelSettings.Backup(_settingsPath)", StringComparison.Ordinal));
        Check("the first start opens the status window", wheelProgram.Contains("var firstStart = !File.Exists(path);", StringComparison.Ordinal)
            && wheelApp.Contains("if (firstStart) ShowStatus(firstStart: true);", StringComparison.Ordinal));
        Check("a second start opens the running wheel's status window", wheelProgram.Contains("EventWaitHandle.TryOpenExisting(ShowStatusSignal", StringComparison.Ordinal)
            && wheelApp.Contains("_showSignal.WaitOne(0)", StringComparison.Ordinal));
        Check("--reset, and a Start menu entry for it", wheelProgram.Contains("\"--reset\"", StringComparison.Ordinal)
            && ReadSource("installer/Wheel.iss").Contains("Parameters: \"--reset\"", StringComparison.Ordinal));

        Section("Look and speed");

        Check("Bahnschrift, with Segoe UI where it is missing",
            painter.Contains("\"Bahnschrift\"", StringComparison.Ordinal) && painter.Contains(": \"Segoe UI\";", StringComparison.Ordinal));
        Check("labels shrink to fit, but not below readable", painter.Contains("var floor = px * 0.7f;", StringComparison.Ordinal));
        Check("fonts are made once per size, not on every redraw", painter.Contains("if (_fontsFor == size) return;", StringComparison.Ordinal));
        Check("the canvas is kept between redraws", window.Contains("if (_canvas == null || _canvas.Width != size)", StringComparison.Ordinal));
        Check("an unchanged highlight is not redrawn", window.Contains("if (next == Highlighted) return;", StringComparison.Ordinal));
        Check("a joystick button held at start is not a press",
            app.Contains("if (!_buttonKnown)", StringComparison.Ordinal) && app.Contains("_buttonWasDown = down;\n            return;", StringComparison.Ordinal));

        var program = ReadSource("src/Darkstar.Wheel/Program.cs");
        Check("--wheel-png draws the wheel without DCS", program.Contains("\"--wheel-png\"", StringComparison.Ordinal)
            && ReadSource("src/Darkstar.Wheel/WheelPreview.cs").Contains("painter.Draw(pg, Panel, panels[i].Picture);", StringComparison.Ordinal));
    }

    private static string? Remembers(WheelItem item)
    {
        var settings = new WheelSettings();
        settings.Remember(item, item.Label);
        return settings.LastCall?.ChatText;
    }
}
