using System.Text.RegularExpressions;
using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// The editor's layout: the order of the channels in the sidebar, and the path fields that can be
/// browsed to rather than typed.
///
/// Both are read off the source. There is no way to click this editor from a test - it is a WPF
/// window hosting a WebView - so what can be checked is that the markup says what it is supposed
/// to say. That is enough for the two mistakes that actually happen: a panel quietly changing
/// place in the sidebar, and a new path field shipping without a Browse button beside the others
/// that have one.
/// </summary>
internal static class EditorPanelTests
{
    /// <summary>
    /// The sidebar, top to bottom: group titles and the entries under them.
    ///
    /// Written out rather than derived, because the order is a decision and this is where it is
    /// recorded. Changing the sidebar fails this check, which is the intended cost - the order was
    /// wrong three times running, and an accident should not be indistinguishable from a decision.
    ///
    /// The rule, in full: a group comes before another when its lowest channel number is lower,
    /// and inside a group the numbers ascend. So SERVER (1), RADIO &amp; SPEECH (4),
    /// MISSION DATA (8), MONITORING (9) - and the sidebar counts straight up, 1 to 10.
    ///
    /// Reaching that took reassigning the numbers once, which this project had treated as
    /// forbidden because the documentation names them in about three hundred places. Two earlier
    /// attempts kept the numbers and sorted the groups by how a setup is actually done; both
    /// produced a sidebar that jumped (1, 9, 10, 2, 3, 4, 5, 8, 7, 6 at worst), and both were
    /// rejected - correctly, because the numbers are the index people navigate by and a channel
    /// selector counts upwards. The numbers are fixed again from here; what moved, moved once.
    ///
    /// CH8 stays one group of five parts (connect; tactical, airfield, and the ways in without the
    /// radio; inspect) with no numbers of its own, because all five are CH8. Its position comes from its title.
    /// </summary>
    private static readonly string[] ExpectedSidebar =
    {
        "SERVER",
        "CH1 CONNECTION",
        "CH2 SERVICE",
        "CH3 PROFILES & BACKUP",

        "RADIO & SPEECH",
        "CH4 RADIOS",
        "CH5 SPEECH",
        "CH6 PHRASES",
        "CH7 VOCABULARY",

        "MISSION DATA — CH8",
        "SERVER & TEST",
        "TACTICAL REPLIES",
        "AIRFIELD & TAXI",
        "F10, CHAT & WHEEL",
        "MISSION EXPLORER",

        "MONITORING",
        "CH9 DISCORD",
        "CH10 LOGGING",
    };

    /// <summary>
    /// Every path setting that is browsable, and whether it names a folder or a file. The value is
    /// the picker method the handler has to call - pointing a folder field at a file picker is the
    /// mistake this pairing exists to catch, and it would look perfectly fine in a screenshot.
    /// </summary>
    /// <remarks>
    /// <c>Applies</c> is what the handler must be seen to do with the chosen path. Checking only
    /// that the word "picked" appears was no check at all - replacing the assignment with
    /// <c>_ = picked;</c> left a button that visibly does nothing and fired no test.
    /// </remarks>
    private static readonly (string Binding, string Picker, string Applies)[] ExpectedPathFields =
    {
        // CH1: the SRS tool every reply is transmitted through.
        ("Store.Config.ExternalAudioExePath", "PickFile", "Store.Config.ExternalAudioExePath = picked"),

        // CH5: a Whisper model is one .bin file; a Vosk model is a folder of four subfolders.
        ("Store.Config.WhisperModelPath", "PickFile", "Store.Config.WhisperModelPath = picked"),
        ("Store.Config.VoskModelPath", "PickFolder", "Store.Config.VoskModelPath = picked"),
        // CH8: the DCS installation, for the taxi networks under Mods\terrains.
        ("Store.Config.DcsInstallFolder", "PickFolder", "Store.Config.DcsInstallFolder = picked"),

        // CH2: which executable to register as the service.
        ("_exePath", "PickFile", "_exePath = picked"),

        // CH3: filled in only - loading it is a separate decision, made by its own button.
        ("_folder", "PickFolder", "_folder = picked"),

        // CH8: the folder the chat bridge hook and the bot share - a folder, each puts files in it.
        ("Store.Config.ChatBridgeFolder", "PickFolder", "Store.Config.ChatBridgeFolder = picked"),

        // The "not loaded" screen, where there is nothing on screen to lose, so it loads at once.
        ("Store.ConfigFolder", "PickFolder", "Store.UseFolder(picked)"),
    };

    private static string PagesFolder => Path.Combine(Root, "src", "Darkstar.Gui", "Pages");

    public static void Run()
    {
        Section("The sidebar is in the order it was decided to be in");

        var main = ReadSource("src/Darkstar.Gui/Pages/Main.razor");

        // Groups and entries in one pass, so the result is document order rather than two lists
        // that have to be stitched back together.
        var sidebar = Regex
            .Matches(main, @"new NavGroup\(""(?<group>[^""]*)""|new NavEntry\(""[^""]*"",\s*""(?<ch>[^""]*)"",\s*""(?<label>[^""]*)""")
            .Select(m => m.Groups["group"].Success
                ? m.Groups["group"].Value
                : (m.Groups["ch"].Value.Length > 0
                    ? $"{m.Groups["ch"].Value} {m.Groups["label"].Value}"
                    : m.Groups["label"].Value))
            .ToList();

        Check("the sidebar was parsed", sidebar.Count == ExpectedSidebar.Length,
            $"{sidebar.Count} entries: {string.Join(" | ", sidebar)}");

        var firstDifference = sidebar
            .Zip(ExpectedSidebar, (actual, expected) => (actual, expected))
            .FirstOrDefault(p => p.actual != p.expected);

        Check("and it is in the recorded order", firstDifference.actual == null,
            firstDifference.actual == null
                ? ""
                : $"expected \"{firstDifference.expected}\", found \"{firstDifference.actual}\"");

        Section("And the order follows the rule, not just the list above");

        // The list pins what the sidebar is; this pins WHY. Without it the list is a photograph -
        // somebody adding CH11 updates it to match whatever they built and the check still passes,
        // which is how the order drifted the first two times.
        var groups = new List<(string Title, List<int> Numbers)>();

        foreach (Match match in Regex.Matches(main,
                     @"new NavGroup\(""(?<group>[^""]*)""|new NavEntry\(""[^""]*"",\s*""CH(?<n>\d+)"""))
        {
            if (match.Groups["group"].Success)
                groups.Add((match.Groups["group"].Value, new List<int>()));
            else if (groups.Count > 0)
                groups[^1].Numbers.Add(int.Parse(match.Groups["n"].Value));
        }

        Check("the groups were found", groups.Count == 4, string.Join(", ", groups.Select(g => g.Title)));

        foreach (var (title, numbers) in groups)
        {
            // CH8's group carries no numbers of its own - all three entries are CH8 - so there is
            // nothing to be out of order there.
            if (numbers.Count < 2) continue;

            var ascending = numbers.Zip(numbers.Skip(1), (a, b) => a < b).All(ok => ok);
            Check($"{title} ascends: {string.Join(", ", numbers)}", ascending);
        }

        // A group's position is decided by its lowest number, which is what makes the rule total:
        // every new panel has exactly one place to go. A group whose entries carry no number of
        // their own takes it from its own title - "MISSION DATA — CH8" - rather than from a
        // constant here, so renumbering that group could not silently pass.
        var minima = groups
            .Select(g => g.Numbers.Count > 0
                ? g.Numbers.Min()
                : int.Parse(Regex.Match(g.Title, @"CH(\d+)").Groups[1].Value))
            .ToList();
        Check($"the groups themselves ascend by their lowest number: {string.Join(", ", minima)}",
            minima.Zip(minima.Skip(1), (a, b) => a < b).All(ok => ok));

        Section("Every path field can be browsed to");

        // The path settings are the ones nobody can type from memory - an SRS install folder,
        // a model folder several levels down. A field without a Browse button is the one that gets
        // a wrong path typed into it, which is how most of CH1's and CH5's support questions start.
        var browsable = new List<string>();

        foreach (var file in Directory.GetFiles(PagesFolder, "*.razor").OrderBy(f => f, StringComparer.Ordinal))
        {
            var text = File.ReadAllText(file);

            foreach (Match row in Regex.Matches(text, @"<div class=""path-row"">(?<body>.*?)</div>",
                         RegexOptions.Singleline))
            {
                var body = row.Groups["body"].Value;

                var bound = Regex.Match(body, @"@bind=""(?<target>[^""]+)""");
                Check($"{Path.GetFileName(file)}: a path row binds something", bound.Success, body.Trim());
                if (!bound.Success) continue;

                var target = bound.Groups["target"].Value;
                browsable.Add(target);

                Check($"{target} has a Browse button",
                    body.Contains("class=\"browse\"", StringComparison.Ordinal), body.Trim());

                // Which picker it calls, found through the handler the button names.
                var handler = Regex.Match(body, @"class=""browse""[^>]*@onclick=""(?<method>[A-Za-z0-9_]+)""");
                Check($"{target}'s button names a handler", handler.Success, body.Trim());
                if (!handler.Success) continue;

                var wanted = ExpectedPathFields.FirstOrDefault(p => p.Binding == target);
                if (wanted.Picker == null) continue;
                var expected = wanted.Picker;

                // The handler's body: from its signature to the closing brace of the method.
                var method = Regex.Match(text,
                    @"private (?:void|async Task) " + handler.Groups["method"].Value + @"\(\)\s*\{(?<body>.*?)\n    \}",
                    RegexOptions.Singleline);

                Check($"{handler.Groups["method"].Value} is declared", method.Success);
                if (!method.Success) continue;

                Check($"{target} is asked for with {expected}",
                    method.Groups["body"].Value.Contains("Picker." + expected, StringComparison.Ordinal),
                    method.Groups["body"].Value.Trim());

                // A picked path that is dropped on the floor would leave a button that visibly
                // does nothing, which is worse than no button - so what the handler does with it
                // is named in the table above rather than merely "mentions it somewhere".
                Check($"{target} is applied with {wanted.Applies}",
                    method.Groups["body"].Value.Contains(wanted.Applies, StringComparison.Ordinal),
                    method.Groups["body"].Value.Trim());
            }
        }

        var missing = ExpectedPathFields
            .Where(p => !browsable.Contains(p.Binding))
            .Select(p => p.Binding)
            .ToList();

        Check($"all {ExpectedPathFields.Length} path settings are in a path row", missing.Count == 0,
            string.Join(", ", missing));

        // A new path field should not be able to ship without a browser, and the list above is
        // what makes that decision visible rather than implicit.
        var unlisted = browsable
            .Where(b => ExpectedPathFields.All(p => p.Binding != b))
            .ToList();

        Check("and no path row is browsing something this list does not know about",
            unlisted.Count == 0, string.Join(", ", unlisted));

        Section("The panels stay compilable without WPF");

        // The dialogs are WPF types and the panels are compiled against plain net8.0 by the
        // offline harness, which is where a Razor change gets checked at all. A panel that reached
        // for a dialog directly would build on Windows and nowhere else, and the failure would
        // look like a broken harness rather than a misplaced reference.
        foreach (var file in Directory.GetFiles(PagesFolder, "*.razor"))
        {
            var text = File.ReadAllText(file);

            Check($"{Path.GetFileName(file)} does not open a dialog itself",
                !text.Contains("OpenFolderDialog", StringComparison.Ordinal)
                && !text.Contains("OpenFileDialog", StringComparison.Ordinal));
        }

        // A click reaches a panel inside WebView2's message callback; a modal dialog opened right
        // there runs a message loop WebView2 does not support, and "Back up to file" closed the
        // editor that way. The pickers are asynchronous and queue the dialog; every panel awaits them.
        foreach (var file in Directory.GetFiles(PagesFolder, "*.razor"))
        {
            var text = File.ReadAllText(file);
            var synchronous = Regex.Matches(text, @"Picker\.Pick(?:Folder|File|SaveFile)\(").Count;
            var notAwaited = Regex.Matches(text, @"(?<!await )Picker\.Pick\w+Async\(").Count;
            Check($"{Path.GetFileName(file)} awaits its pickers", synchronous == 0 && notAwaited == 0,
                $"{synchronous} synchronous, {notAwaited} not awaited");
        }

        var picker = ReadSource("src/Darkstar.Gui/WindowsPathPicker.cs");
        Check("the dialogs are queued on the dispatcher, not opened inside the click",
            picker.Contains("await app.Dispatcher.InvokeAsync(dialog, DispatcherPriority.Normal)", StringComparison.Ordinal)
            && !picker.Contains("app.Dispatcher.Invoke(dialog)", StringComparison.Ordinal));

        Check("an exception nothing else caught is logged, not a silently closed editor",
            ReadSource("src/Darkstar.Gui/App.xaml.cs").Contains("EditorCrashLog.Install(this);", StringComparison.Ordinal)
            && ReadSource("src/Darkstar.Gui/EditorCrashLog.cs").Contains("e.Handled = true;", StringComparison.Ordinal));

        // A WPF project gets no System.IO by itself, unlike every other project here, so a name from it
        // that reads fine in a review stops the build ("The name 'IOException' does not exist").
        var needsIo = new Regex(@"(?<![\w.])(?:(?:IO|InvalidData|EndOfStream|FileNotFound|DirectoryNotFound)Exception\b|(?:File|Memory)Stream\b|(?:Path|File|Directory)\.[A-Z]\w*\()");
        var withoutIo = Directory.GetFiles(Path.GetDirectoryName(PagesFolder)!, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".razor", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => File.ReadAllText(f) is var text && needsIo.IsMatch(text) && !text.Contains("using System.IO", StringComparison.Ordinal))
            .Select(f => Path.GetFileName(f)).ToList();
        Check("every editor file that uses System.IO says so", withoutIo.Count == 0, string.Join(", ", withoutIo));

        Check("the picker is injected as an interface",
            ReadSource("src/Darkstar.Gui/Pages/SpeechPanel.razor")
                .Contains("@inject IPathPicker Picker", StringComparison.Ordinal));

        Check("and registered once for the whole editor",
            ReadSource("src/Darkstar.Gui/App.xaml.cs")
                .Contains("AddSingleton<IPathPicker, WindowsPathPicker>", StringComparison.Ordinal));

        // The implementation is the one file in the editor the harness cannot compile, so the two
        // things it must not do are checked as text: throw out of a Blazor handler, and assume it
        // is already on the UI thread.
        // Comments stripped: the file explains at length that nothing in it may throw, and a check
        // that reads the explanation as a violation would make documenting the rule impossible.
        var picker = string.Join("\n", ReadSource("src/Darkstar.Gui/WindowsPathPicker.cs")
            .Split('\n')
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));

        Check("the implementation marshals to the UI thread",
            picker.Contains("Dispatcher.Invoke", StringComparison.Ordinal));
        // "has a catch that returns null somewhere" passed even with the dialog's own catch
        // changed to rethrow, because the two small helpers below it still matched. Nothing in
        // this class may rethrow, so that is what is checked.
        Check("and swallows its own failures rather than killing the render loop",
            picker.Contains("catch (Exception", StringComparison.Ordinal)
            && !picker.Contains("throw", StringComparison.Ordinal),
            picker.Contains("throw", StringComparison.Ordinal) ? "it rethrows" : "");

        Section("The browse button is styled");

        // Grepping for the class name matched the later ".path-row input" rules even with the
        // layout rule itself renamed away, which left the button sitting under the input instead
        // of beside it. The layout is the point, so the layout is what is checked.
        var css = ReadSource("src/Darkstar.Gui/wwwroot/css/app.css");

        var rowRule = System.Text.RegularExpressions.Regex.Match(css,
            @"\.path-row\s*\{(?<body>[^}]*)\}");

        Check("the path row has a rule of its own", rowRule.Success);
        Check("and it puts the button beside the input rather than under it",
            rowRule.Success && rowRule.Groups["body"].Value.Contains("flex", StringComparison.Ordinal),
            rowRule.Success ? rowRule.Groups["body"].Value.Trim() : "");

        Check("the button is styled", System.Text.RegularExpressions.Regex.IsMatch(css,
            @"\.path-row \.browse\s*\{"));

        CheckThemes(css);
        CheckButtons(css);
        CheckSystemIo();
    }

    /// <summary>
    /// What can be clicked has to look like it. The editor's actions used to be bare teal text -
    /// the same teal as the badges and the status lines - so a button and a remark looked alike.
    /// Now there are three kinds of button, teal means "clickable" and nothing else, and every
    /// button has a visible keyboard focus.
    /// </summary>
    /// <summary>
    /// The editor is a WPF project, and with UseWPF the SDK leaves System.IO out of the implicit
    /// usings (WPF has a Path of its own, System.Windows.Shapes.Path). A .cs file there that uses
    /// Path, File or Directory without "using System.IO;" builds nowhere but on Windows with the
    /// WPF SDK - the offline harness never notices. So it is checked here, by reading.
    /// </summary>
    private static void CheckSystemIo()
    {
        Section("Editor code that touches files says using System.IO");

        var folder = Path.Combine(Root, "src", "Darkstar.Gui");
        var missing = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                        && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Where(f =>
            {
                var code = string.Join("\n", File.ReadAllLines(f).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)));
                return Regex.IsMatch(code, @"(?<![\w.])(Path|File|Directory)\.[A-Z]")
                       && !code.Contains("using System.IO;", StringComparison.Ordinal);
            })
            .Select(Path.GetFileName)
            .ToList();

        Check("every one of them", missing.Count == 0, string.Join(", ", missing));
    }

    private static void CheckButtons(string css)
    {
        Section("Buttons look like buttons");

        static string Rule(string sheet, string selector)
        {
            var match = Regex.Match(sheet, Regex.Escape(selector) + @"\s*\{(?<body>[^}]*)\}");
            return match.Success ? match.Groups["body"].Value : "";
        }

        Check("a button has a frame and a fill", Rule(css, ".btn").Contains("border: 1px solid var(--btn-line)", StringComparison.Ordinal)
                                                && Rule(css, ".btn").Contains("background: var(--btn-bg)", StringComparison.Ordinal));
        Check("the main action is filled", Rule(css, ".btn.primary").Contains("background: var(--btn-fill)", StringComparison.Ordinal));
        Check("a text button is still underlined, so it reads as clickable",
            Rule(css, ".btn.text").Contains("text-decoration: underline", StringComparison.Ordinal));
        Check("keyboard focus is visible on every button", Rule(css, "button:focus-visible, .navitem:focus-visible").Contains("outline: 2px solid", StringComparison.Ordinal));
        Check("a badge is never teal - teal is for what can be clicked",
            Rule(css, ".badge").Length > 0 && !Rule(css, ".badge").Contains("--teal", StringComparison.Ordinal));
        Check("a waiting button's spinner turns", css.Contains(".ico.spin { animation: spin", StringComparison.Ordinal));

        var pages = Directory.GetFiles(PagesFolder, "*.razor").ToDictionary(f => Path.GetFileName(f), File.ReadAllText);

        var oldStyle = pages.Where(p => p.Value.Contains("link-action", StringComparison.Ordinal)).Select(p => p.Key).ToList();
        Check("no panel uses the old text-only action", oldStyle.Count == 0, string.Join(", ", oldStyle));

        // Every button names its kind. A bare <button> gets the browser's own grey box, which
        // matches nothing else on the page (the footer and the theme switch style theirs themselves).
        var known = new[] { "btn", "choice", "browse", "toggle", "icon-btn", "voice-chip", "primary" };
        var unstyled = pages
            .SelectMany(p => Regex.Matches(p.Value, @"<button\b(?<attrs>[^>]*)>").Select(m => (File: p.Key, Attrs: m.Groups["attrs"].Value)))
            .Where(b => !(b.File == "Main.razor" && b.Attrs.Contains("@onclick=\"Reload\"", StringComparison.Ordinal)))
            .Where(b => !(b.File == "Main.razor" && b.Attrs.Contains("Store.LightTheme", StringComparison.Ordinal)))
            .Where(b => !Regex.IsMatch(b.Attrs, @"class=""[^>]*?\b(" + string.Join("|", known) + @")\b"))
            .Select(b => $"{b.File}: <button{b.Attrs.Trim()[..Math.Min(60, b.Attrs.Trim().Length)]}")
            .ToList();
        Check("every button has a kind", unstyled.Count == 0, string.Join("; ", unstyled.Take(4)));

        // The icons are paths in BtnIcon.razor; a name it does not know falls back to an arrow,
        // which would look deliberate and be wrong.
        var iconSource = pages["BtnIcon.razor"];
        var iconNames = Regex.Matches(iconSource, @"\[""(?<name>[a-z]+)""\] = ""M").Select(m => m.Groups["name"].Value).ToHashSet();
        var unknownIcons = pages
            .SelectMany(p => Regex.Matches(p.Value, @"<BtnIcon Name=""(?<name>[a-z]+)""").Select(m => $"{p.Key}: {m.Groups["name"].Value}"))
            .Where(use => !iconNames.Contains(use[(use.IndexOf(": ", StringComparison.Ordinal) + 2)..]))
            .ToList();
        Check($"every icon a panel asks for is drawn ({iconNames.Count} icons)", iconNames.Count >= 10 && unknownIcons.Count == 0,
            string.Join(", ", unknownIcons));
        Check("and the spinner is one of them", iconNames.Contains("busy"));
    }

    /// <summary>
    /// Dark and light. A theme is a second set of values for the same variables, so it is complete
    /// exactly when every colour on screen goes through a variable and both sets name all of them.
    /// A colour written straight into a panel looks right in the theme it was written in and wrong
    /// in the other one, and only somebody switching themes on that very panel would ever see it.
    /// </summary>
    private static void CheckThemes(string css)
    {
        Section("Both colour themes cover every colour");

        static HashSet<string> Variables(string body) =>
            Regex.Matches(body, @"--(?<name>[a-z0-9-]+)\s*:").Select(m => m.Groups["name"].Value).ToHashSet();

        var dark = Regex.Match(css, @":root\s*\{(?<body>[^}]*)\}");
        var light = Regex.Match(css, @"\.theme-light\s*\{(?<body>[^}]*)\}");
        Check("the dark colours are defined on :root", dark.Success);
        Check("the light ones on .theme-light", light.Success);
        if (!dark.Success || !light.Success) return;

        var darkNames = Variables(dark.Groups["body"].Value);
        var lightNames = Variables(light.Groups["body"].Value);
        Check($"both define the same {darkNames.Count} colours",
            darkNames.Count > 10 && darkNames.SetEquals(lightNames),
            string.Join(", ", darkNames.Except(lightNames).Concat(lightNames.Except(darkNames))));

        // Everything that uses a variable has to find it - a typo in a panel falls back to the
        // browser default, which is black text on a dark page.
        var pages = Directory.GetFiles(PagesFolder, "*.razor").ToDictionary(f => Path.GetFileName(f), f => File.ReadAllText(f));
        var used = Regex.Matches(css + string.Join("\n", pages.Values), @"var\(--(?<name>[a-z0-9-]+)\)")
            .Select(m => m.Groups["name"].Value)
            .ToHashSet();
        var undefined = used.Except(darkNames).ToList();
        Check($"every colour used ({used.Count}) is defined", undefined.Count == 0, string.Join(", ", undefined));

        var hex = new Regex(@"#[0-9A-Fa-f]{6}\b|#[0-9A-Fa-f]{3}\b");
        var hardCoded = pages
            .SelectMany(p => p.Value.Split('\n').Select((line, i) => (p.Key, Line: i + 1, Text: line)))
            .Where(l => hex.IsMatch(l.Text))
            .Select(l => $"{l.Key}:{l.Line}")
            .ToList();
        Check("no panel writes a colour of its own", hardCoded.Count == 0, string.Join(", ", hardCoded.Take(5)));

        // In the stylesheet only the two sets may hold a colour - and the error bar, which sits
        // outside the themed shell and keeps its colours on purpose.
        var rest = css.Replace(dark.Value, "").Replace(light.Value, "");
        rest = Regex.Replace(rest, @"#blazor-error-ui\s*\{[^}]*\}", "");
        var strays = hex.Matches(rest).Select(m => m.Value).Distinct().ToList();
        Check("and no rule in app.css does either", strays.Count == 0, string.Join(", ", strays));

        var main = ReadSource("src/Darkstar.Gui/Pages/Main.razor");
        Check("the shell carries the theme class",
            main.Contains("<div class=\"shell @(Store.LightTheme ? \"theme-light\" : \"theme-dark\")\">", StringComparison.Ordinal));
        Check("and the title bar switches it, both ways",
            main.Contains("Store.SetTheme(false)", StringComparison.Ordinal) && main.Contains("Store.SetTheme(true)", StringComparison.Ordinal));

        // The window paints its own background before the page is up. It has to be the light
        // page colour, or every start in the light theme flashes something else first.
        var lightBg = Regex.Match(light.Groups["body"].Value, @"--bg:\s*#(?<r>[0-9A-F]{2})(?<g>[0-9A-F]{2})(?<b>[0-9A-F]{2})", RegexOptions.IgnoreCase);
        var window = ReadSource("src/Darkstar.Gui/MainWindow.xaml.cs");
        Check("the window starts in the light page colour",
            lightBg.Success && window.Contains(
                $"Color.FromRgb(0x{lightBg.Groups["r"].Value}, 0x{lightBg.Groups["g"].Value}, 0x{lightBg.Groups["b"].Value})",
                StringComparison.OrdinalIgnoreCase),
            lightBg.Success ? lightBg.Value : "no --bg in the light set");

        Section("The choice of theme is remembered");

        var folder = Path.Combine(Path.GetTempPath(), "darkstar-theme-" + Guid.NewGuid().ToString("N"));
        try
        {
            var file = Path.Combine(folder, "editor.json");
            Check("nothing chosen is dark", !EditorSettings.Load(file).IsLight);

            new EditorSettings { Theme = EditorSettings.LightTheme }.Save(file);
            Check("light comes back as light", EditorSettings.Load(file).IsLight);
            Check("and only the choice is written, not what follows from it",
                !File.ReadAllText(file).Contains("IsLight", StringComparison.Ordinal), File.ReadAllText(file).Trim());

            File.WriteAllText(file, "{ \"Theme\": \"purple\" }");
            Check("anything unexpected is dark", !EditorSettings.Load(file).IsLight);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { /* best effort */ }
        }
    }
}
