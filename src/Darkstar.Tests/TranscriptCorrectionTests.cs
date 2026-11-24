using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// Correcting the transcript (TranscriptCorrection.cs): the spelling table, the operator's
/// corrections.json, near-miss callsigns, and the list of misses the editor turns into corrections.
/// The rule held throughout: only corrections.json, which a person wrote, may turn words into a
/// request - the automatic steps fix spelling and names and nothing else.
/// </summary>
internal static class TranscriptCorrectionTests
{
    public static void Run()
    {
        var config = new AppConfig();
        var triggers = AppConfig.RequestTriggers(config);
        var protectedPhrases = triggers.Concat(config.ConfirmAffirmTriggers).Concat(config.ConfirmNegativeTriggers).ToList();

        static string Letters(string s) => new(s.ToLowerInvariant().Where(char.IsLetter).ToArray());

        Section("The spelling table only ever spells");

        var notSpelling = TranscriptFixer.Spellings
            .Where(e => Letters(e.Heard)[0] != Letters(e.Meant)[0] || TranscriptFixer.Distance(Letters(e.Heard), Letters(e.Meant)) > 2)
            .Select(e => $"{e.Heard} -> {e.Meant}")
            .ToList();
        Check("every entry is another spelling of the same word - never one word for another",
            notSpelling.Count == 0, string.Join("; ", notSpelling));

        CorrectedTranscript Fix(string text, bool spelling = true, IEnumerable<CorrectionEntry>? corrections = null,
            IEnumerable<string>? callsigns = null) =>
            TranscriptFixer.Apply(text, spelling, corrections, callsigns, protectedPhrases);

        var bogie = Fix("Overlord, bogie dope");
        Eq("\"bogie dope\" is spelled \"bogey dope\"", bogie.Text, "Overlord, bogey dope");
        Check("and the change is reported, with its reason", bogie.Changes.Single().Source == "spelling", bogie.Describe());
        Eq("letters said one by one", Fix("Overlord, A T I S").Text, "Overlord, ATIS");
        Eq("a word written apart", Fix("Overlord, alpha check bulls eye").Text, "Overlord, alpha check bullseye");
        Eq("whole words only - nothing inside another word", Fix("Overlord, bogiemen").Text, "Overlord, bogiemen");
        Eq("off: left as it was", Fix("Overlord, bogie dope", spelling: false).Text, "Overlord, bogie dope");
        Check("nothing to fix, nothing changed", !Fix("Overlord, picture").Changed);

        Section("The operator's corrections");

        var own = new List<CorrectionEntry>
        {
            new() { Heard = "boogie dub", Meant = "bogey dope" },
            new() { Heard = "on", Meant = "off" },
        };
        Eq("a correction is applied, in any case", Fix("Overlord, Boogie Dub", corrections: own).Text, "Overlord, bogey dope");
        Eq("whole words only", Fix("Overlord, boogie dubbed it", corrections: own).Text, "Overlord, boogie dubbed it");
        Eq("and with the automatic steps off, too", Fix("Overlord, boogie dub", spelling: false, corrections: own).Text, "Overlord, bogey dope");
        Eq("a two-letter one is never applied", Fix("Overlord, on station", corrections: own).Text, "Overlord, on station");
        Check("and says why", CorrectionBook.Problem(own[1])?.Contains("too short", StringComparison.Ordinal) == true);
        Eq("one that turns words into a request says which", CorrectionBook.MakesRequest(own[0], triggers) ?? "", "bogey dope");
        Check("one that only spells does not",
            CorrectionBook.MakesRequest(new CorrectionEntry { Heard = "dark star", Meant = "Darkstar" }, triggers) == null);

        Section("Near-miss callsigns become the callsign on SRS");

        var callsigns = new[] { "Overlord", "Darkstar", "Mobius 1-1", "Springfield 2-1", "Pitcher 3-1", "Spike 4-1", "Colt 1-1" };
        Eq("one letter off", Fix("Overlord, where is Mobeus 1-1", callsigns: callsigns).Text, "Overlord, where is Mobius 1-1");
        Eq("two words that are one name", Fix("dark star, picture", callsigns: callsigns).Text, "Darkstar, picture");
        Eq("also a long one", Fix("Overlord, where is spring field 2-1", callsigns: callsigns).Text, "Overlord, where is Springfield 2-1");
        Eq("a request word is never turned into a name - \"picture\" stays, whoever Pitcher is",
            Fix("Overlord, picture", callsigns: callsigns).Text, "Overlord, picture");
        Eq("a callsign that is a request word is no target either",
            Fix("Overlord, spyke two seven zero", callsigns: callsigns).Text, "Overlord, spyke two seven zero");
        Eq("short names are not guessed at", Fix("Overlord, where is Cold 1-1", callsigns: callsigns).Text, "Overlord, where is Cold 1-1");
        Eq("two names equally close: neither", Fix("Overlord, where is Biron", callsigns: new[] { "Baron", "Boron" }).Text, "Overlord, where is Biron");
        Check("a name already right is not reported as a change", !Fix("Overlord, where is mobius 1-1", callsigns: callsigns).Changed);
        Eq("off: nothing", Fix("Overlord, where is Mobeus 1-1", spelling: false, callsigns: callsigns).Text, "Overlord, where is Mobeus 1-1");

        Eq("edit distance", TranscriptFixer.Distance("mobeus", "mobius").ToString(), "1");
        Eq("Soundex", TranscriptFixer.Soundex("Robert") + " " + TranscriptFixer.Soundex("Rupert"), "R163 R163");

        Section("Flight numbers said as one number");

        Eq("eleven", PilotNames.NormalizeSpokenNumbers("mobius eleven"), "mobius 11");
        Eq("twenty one", PilotNames.NormalizeSpokenNumbers("mobius twenty one"), "mobius 21");
        Check("which is Mobius 2-1",
            PilotNames.CanonicalKey(PilotNames.NormalizeSpokenNumbers("Mobius twenty-one")) == PilotNames.CanonicalKey("Mobius 2-1"));

        Section("corrections.json on disk");

        var folder = Path.Combine(Path.GetTempPath(), "darkstar-corrections-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, CorrectionBook.FileName);
            Check("a missing file is created, empty", CorrectionBook.LoadOrCreateDefault(path).Count == 0 && File.Exists(path));
            CorrectionBook.Save(path, new List<CorrectionEntry> { new() { Heard = " boogie dub ", Meant = "bogey dope" } });
            var back = CorrectionBook.LoadOrCreateDefault(path);
            Check("and read back, tidied", back.Count == 1 && back[0].Heard == "boogie dub" && back[0].Meant == "bogey dope");
            File.WriteAllText(path, "{ not json");
            Check("a broken file is no corrections, not a crash", CorrectionBook.LoadOrCreateDefault(path).Count == 0);

            Section("The list of misses");

            var review = Path.Combine(folder, SpeechReview.FileName);
            var now = new DateTime(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
            var list = SpeechReview.Load(review);
            Check("no file, no misses", list.Count == 0);

            list = SpeechReview.Add(list, "Overlord, boogie dub", now);
            list = SpeechReview.Add(list, "overlord boogie dub!", now.AddMinutes(1));
            list = SpeechReview.Add(list, "Overlord, what's the weather", now.AddMinutes(2));
            Check("the same words count up, whatever the case and punctuation",
                list.Count == 2 && list[0].Count == 2, string.Join(" | ", list.Select(e => $"{e.Count}x {e.Heard}")));
            Check("commonest first", list[0].Heard.Contains("boogie", StringComparison.OrdinalIgnoreCase));

            SpeechReview.Save(review, list);
            Check("saved and read back", SpeechReview.Load(review).Count == 2);
            File.WriteAllText(review, "garbage");
            Check("a broken file is an empty list", SpeechReview.Load(review).Count == 0);

            Check("a miss a correction covers is not shown again",
                SpeechReview.Open(list, new[] { new CorrectionEntry { Heard = "boogie dub", Meant = "bogey dope" } }).Count == 1);

            var many = new List<ReviewEntry>();
            for (var i = 0; i < SpeechReview.MaxEntries + 20; i++) many = SpeechReview.Add(many, $"miss number {i}", now.AddSeconds(i));
            Check($"never more than {SpeechReview.MaxEntries}", many.Count == SpeechReview.MaxEntries, $"{many.Count}");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch { /* best effort */ }
        }

        Section("Wired in where it belongs");

        var bot = ReadSource("src/Darkstar.Bot/BotService.cs");
        var fixAt = bot.IndexOf("TranscriptFixer.Apply(text, config.CorrectTranscripts, corrections", StringComparison.Ordinal);
        var takeAt = bot.IndexOf("unclear.Take(senderRawName", StringComparison.Ordinal);
        var firstAction = bot.IndexOf("if (RadioCheck.Matches(config, text)", StringComparison.Ordinal);
        Check("the transcript is corrected before anything reads it", fixAt > 0 && fixAt < takeAt && fixAt < firstAction,
            $"fix {fixAt}, take {takeAt}, first action {firstAction}");
        Check("the misses keep what was heard, not what it was corrected to",
            bot.Contains("Remember(senderRawName, session.FrequencyHz, rawTranscript,", StringComparison.Ordinal));
        Check("and are written only while logging is on", bot.Contains("_config?.LoggingEnabled == true", StringComparison.Ordinal));

        Check("a backup holds corrections.json", ConfigBackup.TopFiles.Contains(CorrectionBook.FileName) &&
            ConfigBackup.TopFiles.ToList().IndexOf(CorrectionBook.FileName) < ConfigBackup.TopFiles.ToList().IndexOf("config.json"));
        Check("the startup banner lists it", StartupPaths.FileNames.Contains(CorrectionBook.FileName));

        var store = ReadSource("src/Darkstar.Gui/ConfigStore.cs");
        Check("Save changes writes it", store.Contains("SaveCorrections();", StringComparison.Ordinal));
        var panel = ReadSource("src/Darkstar.Gui/Pages/VocabularyPanel.razor");
        Check("CH7 shows the misses no correction covers", panel.Contains("SpeechReview.Open(_review, Store.Corrections)", StringComparison.Ordinal));

        Check("on by default", config.CorrectTranscripts);
    }
}
