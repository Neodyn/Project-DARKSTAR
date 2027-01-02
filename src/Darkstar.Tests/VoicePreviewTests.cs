using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// The Listen buttons (VoicePreview in Core, VoiceListen and WindowsVoicePlayer in the editor): which
/// sentence they speak, what "no voice set" stands for, what a failure says - and that the editor
/// plays through one shared player that cannot throw into a Blazor handler.
/// </summary>
internal static class VoicePreviewTests
{
    public static void Run()
    {
        Section("What a Listen button says");

        Eq("a controller voice answers a picture call, with the radio's callsign",
            VoicePreview.ControllerSample("Magic"), "Magic, picture, single group, bullseye zero four five, twenty two, twenty thousand, hostile.");
        Check("no callsign: Overlord", VoicePreview.ControllerSample(" ").StartsWith("Overlord, ", StringComparison.Ordinal));
        Eq("the pilot voice asks, the way the F10 read-back does", VoicePreview.PilotSample("Magic"), "Magic, Mobius 1-1, bogey dope.");

        var sample = VoicePreview.ControllerSample("Magic");
        Eq("nothing typed: the sample", VoicePreview.TextFor("   ", "Magic", sample), sample);
        Eq("the operator's own sentence, with the callsign filled in",
            VoicePreview.TextFor("{Callsign}, radio check,\n five by five", "Magic", sample), "Magic, radio check, five by five");
        Check($"cut at {VoicePreview.MaxTextLength} characters",
            VoicePreview.TextFor(new string('a', 1000), "Magic", sample).Length == VoicePreview.MaxTextLength);

        Section("No voice set: what ExternalAudio would pick");

        Check("female, British English by default", VoicePreview.DefaultHints("") == ("female", "en-GB"));
        Check("unless the extra arguments say otherwise",
            VoicePreview.DefaultHints("--gender=male --culture=en-US") == ("male", "en-US"));
        Check("also written with a space and quotes",
            VoicePreview.DefaultHints("--culture \"de-DE\" --gender Male") == ("male", "de-DE"));

        Section("What a failure says");

        var david = VoicePreview.Unloadable("Microsoft David Desktop");
        Check("listed but dead: names the voice", david.Contains("Microsoft David Desktop", StringComparison.Ordinal)
            && !david.Contains("piper", StringComparison.Ordinal), david);
        var other = VoicePreview.Unloadable("piper-en_GB-cori-high");
        Check("one of another program's Piper voices: where Darkstar's are", other.Contains("Another program", StringComparison.Ordinal)
            && other.Contains("\"piper:\"", StringComparison.Ordinal), other);
        Check("no voice set and none fits: says what was asked for",
            VoicePreview.NoneFits("female", "en-GB").Contains("female, en-GB", StringComparison.Ordinal));
        Check("a Piper model without its prefix: says so",
            VoicePreview.Message(VoicePlayResult.Missing(), "en_US-joe-medium", "")?.Contains("piper:en_US-joe-medium", StringComparison.Ordinal) == true);
        Check("played: nothing", VoicePreview.Message(VoicePlayResult.Done, "Microsoft Hazel Desktop", "") == null);
        var missing = VoicePreview.Message(VoicePlayResult.Missing(), "Microsoft Hazle Desktop", "") ?? "";
        Check("a missing voice is named, and called what it would be on the radio: silence",
            missing.Contains("\"Microsoft Hazle Desktop\"", StringComparison.Ordinal) && missing.Contains("silent", StringComparison.Ordinal), missing);
        var cloud = VoicePreview.Message(VoicePlayResult.Missing(), "en-US-AndrewNeural", "--azureCredentials=\"KEY;westeurope\"") ?? "";
        Check("with cloud credentials: a cloud voice is only heard over SRS", cloud.Contains("over SRS", StringComparison.Ordinal), cloud);
        Check("any other failure passes the engine's words on",
            VoicePreview.Message(VoicePlayResult.Failed("No audio device"), "x", "")?.Contains("No audio device", StringComparison.Ordinal) == true);

        Section("Wired in where it belongs");

        var app = ReadSource("src/Darkstar.Gui/App.xaml.cs");
        Check("one player for the whole editor", app.Contains("AddSingleton<IVoicePlayer, WindowsVoicePlayer>", StringComparison.Ordinal));
        Check("it speaks with the engine ExternalAudio uses",
            ReadSource("src/Darkstar.Gui/Darkstar.Gui.csproj").Contains("Include=\"System.Speech\"", StringComparison.Ordinal));
        Check("in the version that knows the newer Windows voices, as ExternalAudio's does",
            ReadSource("src/Darkstar.Gui/Darkstar.Gui.csproj").Contains("Include=\"System.Speech\" Version=\"10.", StringComparison.Ordinal));

        // Comments stripped, as for the path picker: the file explains why it may not throw.
        var player = string.Join("\n", ReadSource("src/Darkstar.Gui/WindowsVoicePlayer.cs").Split('\n')
            .Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && !line.TrimStart().StartsWith("///", StringComparison.Ordinal)));
        Check("the player never throws into a Blazor handler", !player.Contains("throw", StringComparison.Ordinal));
        Check("a missing voice is reported, not replaced by another one", player.Contains("VoicePlayResult.Missing()", StringComparison.Ordinal));

        var listen = ReadSource("src/Darkstar.Gui/Pages/VoiceListen.razor");
        Check("the panels see the interface, not System.Speech",
            listen.Contains("@inject IVoicePlayer Player", StringComparison.Ordinal) && !listen.Contains("System.Speech", StringComparison.Ordinal));

        foreach (var (panel, where) in new[]
                 {
                     ("SpeechPanel.razor", "CH5, the global voice"),
                     ("RadiosPanel.razor", "CH4, each radio's voice"),
                     ("DcsGrpcPanel.razor", "CH8, the pilot voice"),
                 })
            Check($"a Listen button on {where}", ReadSource("src/Darkstar.Gui/Pages/" + panel).Contains("<VoiceListen ", StringComparison.Ordinal));

        var radios = ReadSource("src/Darkstar.Gui/Pages/RadiosPanel.razor");
        Check("a radio without a voice of its own is heard in the one the bot would use",
            radios.Contains("RadioIdentity.Voice(radio, Store.Config)", StringComparison.Ordinal));
        Check("the pilot voice is the one the bot would pick", ReadSource("src/Darkstar.Gui/Pages/DcsGrpcPanel.razor")
            .Contains("PilotEcho.PickVoice(Store.TtsVoiceList, Store.Config.VoiceName, Store.Config.F10EchoVoice)", StringComparison.Ordinal));
        Check("the test sentence is the editor's own, kept in editor.json",
            typeof(EditorSettings).GetProperty(nameof(EditorSettings.VoiceTestText)) != null
            && typeof(AppConfig).GetProperty("VoiceTestText") == null);
    }
}
