using System.Text;
using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// Piper voices (PiperVoices, PiperAudio, PiperRunner, PiperInstaller): what counts as a Piper
/// voice, the catalogue and its pinned revision, where the files live, the WAV-to-Ogg step that
/// makes a file ExternalAudio will send, the zip unpacking that must stay inside its folder - and
/// that the bot falls back to a spoken reply instead of silence when Piper is not there.
/// </summary>
internal static class PiperTests
{
    public static void Run()
    {
        Section("Which voices are Piper's");

        Check("\"piper:\" marks one, in any case", PiperVoices.IsPiper("piper:en_US-joe-medium") && PiperVoices.IsPiper(" Piper:en_US-joe-medium"));
        Check("a SAPI or cloud name is not", !PiperVoices.IsPiper("Microsoft Hazel Desktop") && !PiperVoices.IsPiper("en-US-AndrewNeural") && !PiperVoices.IsPiper(null));
        Eq("the model behind the name", PiperVoices.ModelOf(" piper: en_US-joe-medium "), "en_US-joe-medium");
        Check("a model name has Piper's shape", PiperVoices.IsValidModelName("en_GB-northern_english_male-medium"));
        foreach (var bad in new[] { "", "../en_US-joe-medium", "en_US-joe-medium.onnx", "C:\\voices\\en_US-joe-medium", "joe" })
            Check($"and \"{bad}\" has not - no path can hide in a voice field", !PiperVoices.IsValidModelName(bad));

        Section("The catalogue");

        var catalog = PiperVoices.Catalog;
        Check("every entry has a valid name", catalog.All(v => PiperVoices.IsValidModelName(v.Model)),
            string.Join(", ", catalog.Where(v => !PiperVoices.IsValidModelName(v.Model)).Select(v => v.Model)));
        Check("no voice twice", catalog.Select(v => v.Model).Distinct(StringComparer.OrdinalIgnoreCase).Count() == catalog.Count);
        Check("every download is pinned to the revision the Windows Piper understands",
            catalog.All(v => v.ModelUrl.Contains("/resolve/" + PiperVoices.VoicesRevision + "/", StringComparison.Ordinal)
                             && v.ConfigUrl.EndsWith(".onnx.json", StringComparison.Ordinal))
            && PiperVoices.VoicesRevision == "v1.0.0");
        Check("never the moving main branch", catalog.All(v => !v.ModelUrl.Contains("/main/", StringComparison.Ordinal)));
        var ryan = PiperVoices.Find("en_US-ryan-medium");
        Eq("a voice's place on Hugging Face", ryan?.RepositoryPath ?? "", "en/en_US/ryan/medium/");
        Check("ryan is marked non-commercial, as its model card says", ryan is { NonCommercial: true });
        Check("every non-commercial one says why",
            catalog.Where(v => v.NonCommercial).All(v => v.License.Contains("NC", StringComparison.Ordinal) || v.License.Contains("Blizzard", StringComparison.Ordinal)));
        Check("every entry says male or female", catalog.All(v => v.Gender is "Male" or "Female"));
        Check("Piper itself comes from the last release with a Windows program",
            PiperVoices.DownloadUrl.EndsWith("/2023.11.14-2/piper_windows_amd64.zip", StringComparison.Ordinal));

        Section("Where the files live");

        var configFolder = Path.Combine(Path.GetTempPath(), "darkstar-piper-" + Guid.NewGuid().ToString("N"));
        var setup = PiperSetup.From(new AppConfig(), configFolder);
        Eq("Piper lives in the bot's own folder, beside logs and recordings", setup.Folder, Path.Combine(configFolder, "piper"));
        Eq("the voices inside it", PiperVoices.VoicesFolder(setup.Folder), Path.Combine(configFolder, "piper", "voices"));
        Eq("and the files of the moment too - not %TEMP%, which for a service is somewhere under Windows",
            setup.TempFolder, Path.Combine(configFolder, "piper", "temp"));
        Check("where it lives is not a setting - a Piper elsewhere is one the service may not reach",
            typeof(AppConfig).GetProperty("PiperFolder") == null);
        foreach (var source in new[] { "src/Darkstar.Core/PiperVoices.cs", "src/Darkstar.Core/PiperRunner.cs",
                                       "src/Darkstar.Core/PiperInstaller.cs", "src/Darkstar.Gui/WindowsVoicePlayer.cs" })
            Check($"{Path.GetFileName(source)} writes nothing outside the bot folder",
                !ReadSource(source).Contains("GetTempPath", StringComparison.Ordinal));

        var installer = ReadSource("installer/Setup.iss");
        Check("the installer creates the folder, so it is there from the start",
            installer.Contains("[Dirs]", StringComparison.Ordinal) && installer.Contains("Name: \"{app}\\piper\"", StringComparison.Ordinal));
        Check("without opening it to every user - piper.exe runs as the service, as SYSTEM",
            !installer.Split('\n').Any(line => line.Contains("{app}\\piper", StringComparison.Ordinal)
                                               && line.Contains("Permissions", StringComparison.Ordinal)));
        Check("and uninstalling removes it with the voices in it",
            installer.Contains("Type: filesandordirs; Name: \"{app}\\piper\"", StringComparison.Ordinal));

        Directory.CreateDirectory(configFolder);
        try
        {
            var folder = setup.Folder;
            var voices = PiperVoices.VoicesFolder(folder);

            Check("no folder, no voices, no crash", PiperVoices.Installed(folder).Count == 0);
            Check("and the problem named: Piper is missing",
                PiperVoices.Problem(folder, "piper:en_US-joe-medium")?.Contains("Piper is not installed", StringComparison.Ordinal) == true);

            Directory.CreateDirectory(voices);
            File.WriteAllText(PiperVoices.ExePath(folder), "");
            File.WriteAllText(PiperVoices.ModelPath(folder, "en_US-joe-medium"), "");
            File.WriteAllText(PiperVoices.ConfigPath(folder, "en_US-joe-medium"), "{}");
            File.WriteAllText(PiperVoices.ModelPath(folder, "en_US-amy-medium"), "");   // no .onnx.json: half a voice
            File.WriteAllText(Path.Combine(voices, "not a voice.onnx"), "");
            File.WriteAllText(Path.Combine(voices, "not a voice.onnx.json"), "");

            var installed = PiperVoices.Installed(folder);
            Eq("a voice needs its .onnx and its .onnx.json; odd names are ignored",
                string.Join(", ", installed.Select(v => v.Name)), "piper:en_US-joe-medium");
            Check("with culture and gender for the voice lists", installed.Single() is { Culture: "en-US", Gender: "Male" });
            Check("half a voice is reported as not downloaded",
                PiperVoices.Problem(folder, "piper:en_US-amy-medium")?.Contains("not downloaded", StringComparison.Ordinal) == true);
            Check("a voice that is there: no problem", PiperVoices.Problem(folder, "piper:en_US-joe-medium") == null);

            Check("deleting a voice removes both files",
                PiperInstaller.RemoveVoice(folder, "en_US-joe-medium") == null && PiperVoices.Installed(folder).Count == 0);

            Directory.CreateDirectory(setup.TempFolder);
            var old = Path.Combine(setup.TempFolder, "old.ogg");
            var fresh = Path.Combine(setup.TempFolder, "fresh.wav");
            var other = Path.Combine(setup.TempFolder, "keep.txt");
            foreach (var f in new[] { old, fresh, other }) File.WriteAllText(f, "");
            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(old, now.AddHours(-2));
            File.SetLastWriteTimeUtc(other, now.AddHours(-2));
            Check("leftovers from a crash are cleaned at startup - only old WAV and Ogg files",
                PiperRunner.CleanTemp(setup, now) == 1 && !File.Exists(old) && File.Exists(fresh) && File.Exists(other));
        }
        finally
        {
            try { Directory.Delete(configFolder, recursive: true); } catch { /* best effort */ }
        }

        var config = new AppConfig { VoiceName = "piper:en_US-joe-medium", F10EchoVoice = "Microsoft Zira Desktop" };
        config.Radios.Add(new RadioConfig { FrequencyHz = 251_000_000, Voice = "PIPER:en_US-joe-medium" });
        config.Radios.Add(new RadioConfig { FrequencyHz = 133_000_000, Voice = "piper:en_GB-alba-medium" });
        Eq("the Piper voices a configuration uses, once each - checked at startup",
            string.Join(", ", PiperVoices.UsedBy(config)), "piper:en_US-joe-medium, piper:en_GB-alba-medium");
        Check("off by default: SAPI stays the voice", !PiperVoices.IsPiper(new AppConfig().VoiceName));

        Section("Running Piper");

        Eq("the pace, as Piper's command line wants it", PiperVoices.LengthScaleArgument(0.9), "0.9");
        Eq("clamped", PiperVoices.LengthScaleArgument(5) + " " + PiperVoices.LengthScaleArgument(0.1) + " " + PiperVoices.LengthScaleArgument(double.NaN), "1.5 0.5 1");
        var args = PiperRunner.Arguments("C:\\p\\voices\\en_US-joe-medium.onnx", "C:\\t\\a.wav", 0.9);
        Check("model, output file and pace on the command line, quoted",
            args.Contains("--model \"C:\\p\\voices\\en_US-joe-medium.onnx\"", StringComparison.Ordinal)
            && args.Contains("--output_file \"C:\\t\\a.wav\"", StringComparison.Ordinal)
            && args.EndsWith("--length_scale 0.9", StringComparison.Ordinal), args);
        Eq("the text as one line - Piper speaks one utterance per line", PiperRunner.TextFor("Overlord,\r\n  picture.\n"), "Overlord, picture.");

        Section("From Piper's WAV to a file ExternalAudio sends");

        var tone = Enumerable.Range(0, 22050).Select(i => (short)(8000 * Math.Sin(i * 2 * Math.PI * 440 / 22050))).ToArray();
        var mono = PiperAudio.ReadWav(Wav(22050, 1, tone));
        Check("a mono 16-bit WAV is read", mono is { SampleRate: 22050 } && mono.Samples.Length == tone.Length && mono.Samples[100] == tone[100]);
        var stereo = PiperAudio.ReadWav(Wav(22050, 2, new short[] { 100, 300, -100, -300 }));
        Check("stereo is mixed down", stereo != null && stereo.Samples.SequenceEqual(new short[] { 200, -200 }));
        var withList = PiperAudio.ReadWav(Wav(22050, 1, tone, listChunk: true));
        Check("a chunk before the data is skipped, not taken for audio", withList != null && withList.Samples.Length == tone.Length);
        Check("8-bit is refused rather than misread", PiperAudio.ReadWav(Wav(22050, 1, tone, bits: 8)) == null);
        Check("garbage is no audio, not an exception", PiperAudio.ReadWav(Encoding.ASCII.GetBytes("not a wav file at all")) == null);

        var ogg = PiperAudio.EncodeOgg(mono!);
        Check("Ogg Vorbis comes out", ogg.Length > 100 && Encoding.ASCII.GetString(ogg, 0, 4) == "OggS"
                                      && Encoding.ASCII.GetString(ogg).Contains("vorbis", StringComparison.Ordinal));
        Check("much smaller than the WAV", ogg.Length < tone.Length * 2 / 2, $"{ogg.Length} bytes for {tone.Length * 2}");

        var last = LastPage(ogg);
        Check("the stream is closed (end-of-stream on the last page)", last >= 0 && (ogg[last + 5] & 0x04) != 0);
        var granule = last >= 0 ? BitConverter.ToInt64(ogg, last + 6) : 0;
        Check("and claims at least every sample of the speech - the end of the last word is never cut",
            granule >= tone.Length, $"granule {granule}, speech {tone.Length} samples");
        Check("the ending is .ogg, which ExternalAudio's --file takes (with .mp3, nothing else)",
            ReadSource("src/Darkstar.Core/PiperRunner.cs").Contains("name + \".ogg\"", StringComparison.Ordinal));

        Section("Unpacking Piper stays inside its folder");

        var root = Path.Combine(Path.GetTempPath(), "piper-root");
        Eq("piper/piper.exe lands in the Piper folder itself", PiperInstaller.TargetFor(root, "piper/piper.exe") ?? "",
            Path.GetFullPath(Path.Combine(root, "piper.exe")));
        Eq("subfolders are kept", PiperInstaller.TargetFor(root, "piper/espeak-ng-data/phontab") ?? "",
            Path.GetFullPath(Path.Combine(root, "espeak-ng-data", "phontab")));
        foreach (var evil in new[] { "../evil.exe", "piper/../../evil.exe", "C:/Windows/evil.exe", "/etc/evil", "piper/" })
            Check($"\"{evil}\" is not unpacked", PiperInstaller.TargetFor(root, evil) == null);

        Section("Wired in where it belongs");

        var sender = ReadSource("src/Darkstar.Bot/ExternalAudioSender.cs");
        Check("the sender speaks a piper: voice with Piper and sends the file",
            sender.Contains("PiperVoices.IsPiper(effectiveVoice)", StringComparison.Ordinal)
            && sender.Contains("await SendFileAsync(result.Path, frequencyHz, modulation, token);", StringComparison.Ordinal));
        Check("and without Piper still answers, in the default voice rather than not at all",
            sender.Contains("await SendTtsAsync(text, frequencyHz, modulation, \"\", token);", StringComparison.Ordinal));
        Check("the file is deleted after sending", sender.Contains("PiperRunner.TryDelete(result.Path);", StringComparison.Ordinal));

        var bot = ReadSource("src/Darkstar.Bot/BotService.cs");
        Check("the bot checks every Piper voice it uses at startup",
            bot.Contains("foreach (var piperVoice in PiperVoices.UsedBy(config))", StringComparison.Ordinal)
            && bot.Contains("piper: piper);", StringComparison.Ordinal));
        var botFiles = Directory.GetFiles(Path.Combine(Root, "src", "Darkstar.Bot"), "*.cs").Select(File.ReadAllText);
        Check("the bot never downloads anything - that is the editor's button", botFiles.All(t => !t.Contains("PiperInstaller", StringComparison.Ordinal)));

        var store = ReadSource("src/Darkstar.Gui/ConfigStore.cs");
        Check("the editor's voice lists include the downloaded Piper voices",
            store.Contains("AllVoices = TtsVoiceList.Concat(PiperVoiceList).ToList()", StringComparison.Ordinal));
        Check("the pilot voice the bot picks itself stays a SAPI one, in the preview too",
            ReadSource("src/Darkstar.Gui/Pages/DcsGrpcPanel.razor").Contains("PilotEcho.PickVoice(Store.TtsVoiceList,", StringComparison.Ordinal));
        Check("the Listen buttons play Piper voices the bot's way",
            ReadSource("src/Darkstar.Gui/WindowsVoicePlayer.cs").Contains("PiperRunner.SynthesizeAsync(piper, voice, text, wav, run.Token)", StringComparison.Ordinal)
            && ReadSource("src/Darkstar.Gui/Pages/VoiceListen.razor").Contains("Store.Piper);", StringComparison.Ordinal));
        Check("CH5 has the download card",
            ReadSource("src/Darkstar.Gui/Pages/SpeechPanel.razor").Contains("@onclick=\"Store.InstallPiperAsync\"", StringComparison.Ordinal));
    }

    /// <summary>A WAV file in memory, optionally with a LIST chunk before the data.</summary>
    private static byte[] Wav(int rate, int channels, short[] samples, bool listChunk = false, int bits = 16)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        var data = new byte[samples.Length * 2];
        Buffer.BlockCopy(samples, 0, data, 0, data.Length);

        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(0);
        w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);
        w.Write((short)1);
        w.Write((short)channels);
        w.Write(rate);
        w.Write(rate * channels * bits / 8);
        w.Write((short)(channels * bits / 8));
        w.Write((short)bits);
        if (listChunk)
        {
            w.Write(Encoding.ASCII.GetBytes("LIST"));
            w.Write(5);
            w.Write(Encoding.ASCII.GetBytes("abcde"));
            w.Write((byte)0);   // word alignment
        }
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(data.Length);
        w.Write(data);
        w.Flush();

        var bytes = ms.ToArray();
        BitConverter.GetBytes(bytes.Length - 8).CopyTo(bytes, 4);
        return bytes;
    }

    private static int LastPage(byte[] ogg)
    {
        for (var i = ogg.Length - 4; i >= 0; i--)
            if (ogg[i] == 'O' && ogg[i + 1] == 'g' && ogg[i + 2] == 'g' && ogg[i + 3] == 'S') return i;
        return -1;
    }
}
