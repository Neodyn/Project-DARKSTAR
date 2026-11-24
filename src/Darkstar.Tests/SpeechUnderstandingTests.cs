using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// Hearing better and deciding safely (SpeechUnderstanding.cs): the names the transcriber is told
/// about, Gemini's answer and its shape, asking back instead of guessing, and the read-back.
/// The one rule everything here is held to: a request phrase never reaches the transcriber as a
/// hint, and a guess is never carried out - only asked about.
/// </summary>
internal static class SpeechUnderstandingTests
{
    public static void Run()
    {
        var config = new AppConfig();
        var triggers = AppConfig.RequestTriggers(config);

        Section("The names the transcriber is told about");

        var hints = SpeechHints.Build(
            vocabulary: new[] { "Viggen", "Batumi" },
            ownCallsigns: new[] { "Overlord", "Overlord", "Magic" },
            pilots: new[] { "[ISAF] Mobius 1-1", "Spike 2-1", "Springfield 3-1" },
            airfields: new[] { "Batumi", "Kobuleti" },
            triggers: triggers);

        Eq("own callsigns first, then pilots, the vocabulary and the airfields - each once",
            string.Join(", ", hints), "Overlord, Magic, Mobius 1-1, Springfield 3-1, Viggen, Batumi, Kobuleti");
        Check("a squadron tag is not a name anybody says", !hints.Any(h => h.Contains('[')));
        Check("a pilot whose callsign contains a request is left out - it would bias the transcriber towards \"spike\"",
            !hints.Any(h => h.StartsWith("Spike", StringComparison.Ordinal)));
        Check("no request phrase is ever a hint from the mission",
            hints.All(h => TriggerMatcher.FindMatch(h, triggers.Where(t => t != null).Select(t => t!)) == null || h is "Viggen" or "Batumi"),
            string.Join(", ", hints));

        var vocabularyConflict = SpeechHints.Build(new[] { "bogey dope" }, null, null, null, triggers);
        Check("the vocabulary file is passed as it is - its conflicts are warned about at startup, not hidden",
            vocabularyConflict.Contains("bogey dope"));

        var many = SpeechHints.Build(null, null, Enumerable.Range(1, 200).Select(i => $"Pilot {i}"), null, triggers);
        Check($"the list stops at {SpeechHints.MaxTerms} names", many.Count == SpeechHints.MaxTerms, $"{many.Count}");

        Section("Whisper gets the same names as its prompt");

        var prompt = SpeechHints.WhisperPrompt(hints);
        Check("the prompt names them", prompt.Contains("Mobius 1-1", StringComparison.Ordinal) && prompt.Contains("Kobuleti", StringComparison.Ordinal), prompt);
        Check("and asks for nothing", TriggerMatcher.FindMatch(prompt, triggers.Where(t => t != null).Select(t => t!)) == null, prompt);
        Check($"a long list is cut to {SpeechHints.MaxWhisperPromptChars} characters",
            SpeechHints.WhisperPrompt(many).Length <= SpeechHints.MaxWhisperPromptChars, $"{SpeechHints.WhisperPrompt(many).Length}");
        Eq("no names, no prompt", SpeechHints.WhisperPrompt(Array.Empty<string>()), "");

        var whisper = ReadSource("src/Darkstar.Bot/WhisperClient.cs");
        Check("the Whisper client passes it on", whisper.Contains("builder.WithPrompt(prompt)", StringComparison.Ordinal));

        Section("What Gemini is asked, and the shape of its answer");

        var instruction = TranscriptionPrompt.Build(hints, "Blue");
        Check("the transcript is word for word, never corrected towards a request",
            instruction.Contains("word for word", StringComparison.Ordinal) &&
            instruction.Contains("never correct it towards a request", StringComparison.Ordinal));
        Check("the names are in it", instruction.Contains("Mobius 1-1, Springfield 3-1", StringComparison.Ordinal));
        Check("and the coalition", instruction.Contains("Blue coalition", StringComparison.Ordinal));

        Check("Gemini can name the requests answered from mission data",
            TranscriptionPrompt.CallIds.Contains("bogey_dope") && TranscriptionPrompt.CallIds.Contains("runway_in_use") &&
            TranscriptionPrompt.CallIds.Contains(UnclearRequests.FriendlyPositionId) && TranscriptionPrompt.CallIds.Contains("none"),
            string.Join(", ", TranscriptionPrompt.CallIds));
        Check("but not the ones not worth asking back for",
            !TranscriptionPrompt.CallIds.Contains("radio_check") && !TranscriptionPrompt.CallIds.Contains("say_again") &&
            !TranscriptionPrompt.CallIds.Contains("check_in"));

        var schema = TranscriptionPrompt.Schema();
        var order = (string[])schema["propertyOrdering"];
        Eq("the transcript is written first, before an opinion on what was meant", order[0], "transcript");
        Check("every field is required", ((string[])schema["required"]).Length == 5);

        var gemini = ReadSource("src/Darkstar.Bot/GeminiClient.cs");
        Check("transcription runs at temperature 0", gemini.Contains("Temperature = 0,", StringComparison.Ordinal) &&
                                                     gemini.Contains("new GeminiGenerationConfig { Temperature = 0 }", StringComparison.Ordinal));
        Check("the answer is held to the schema",
            gemini.Contains("ResponseMimeType = \"application/json\"", StringComparison.Ordinal) &&
            gemini.Contains("ResponseSchema = TranscriptionPrompt.Schema()", StringComparison.Ordinal));
        Check("a failed request is nothing heard, not \"Understood.\"",
            gemini.Contains("if (string.IsNullOrWhiteSpace(raw)) return Hearing.Nothing;", StringComparison.Ordinal));

        Section("Reading Gemini's answer");

        var full = Hearing.Parse("{\"transcript\":\"overlord bogie dop\",\"certain\":false,\"call\":\"bogey_dope\",\"meant\":\"Overlord, bogey dope\",\"reply\":\"Copy.\"}");
        Check("every field is read",
            full.Transcript == "overlord bogie dop" && full.Certain == false && full.Call == "bogey_dope" &&
            full.Meant == "Overlord, bogey dope" && full.Reply == "Copy.", full.ToString());

        var fenced = Hearing.Parse("```json\n{\"transcript\":\"picture\",\"reply\":\"x\"}\n```");
        Check("markdown fences are stripped", fenced.Transcript == "picture");
        Check("a missing verdict is unknown, not unsure", fenced.Certain == null);
        Check("\"none\" is no request", Hearing.Parse("{\"transcript\":\"hello\",\"call\":\"none\",\"meant\":\"\"}").Call == null &&
                                        Hearing.Parse("{\"transcript\":\"hello\",\"call\":\"none\",\"meant\":\"\"}").Meant == null);
        var plain = Hearing.Parse("Roger, standing by.");
        Check("an answer that is not JSON is kept as the reply, with nothing heard", plain.Transcript == "" && plain.Reply == "Roger, standing by.");
        Check("an empty answer is nothing at all", Hearing.Parse("") == Hearing.Nothing && Hearing.Parse(null) == Hearing.Nothing);

        Section("Asking back instead of guessing");

        Eq("off: as before", UnclearRequests.Decide(false, false, true, true).ToString(), "Proceed");
        Eq("a request, clearly heard: carried out", UnclearRequests.Decide(true, true, true, false).ToString(), "Proceed");
        Eq("a request, and the verdict unknown: carried out, as before", UnclearRequests.Decide(true, null, true, false).ToString(), "Proceed");
        Eq("a request, not clearly heard: asked about", UnclearRequests.Decide(true, false, true, false).ToString(), "AskAboutHeard");
        Eq("no request, but one was meant: asked about - never carried out",
            UnclearRequests.Decide(true, true, false, true).ToString(), "AskAboutMeant");
        Eq("no request, none meant: the usual reply", UnclearRequests.Decide(true, false, false, false).ToString(), "Proceed");

        Eq("the question names the request", UnclearRequests.Question(config.ConfirmUnclearReply, "bogey dope"),
            "Say again, did you request bogey dope?");
        Eq("a template without the placeholder gets the name at the end", UnclearRequests.Question("Confirm", "picture"), "Confirm picture?");
        Eq("an empty template is the default", UnclearRequests.Question("", "picture"), "Say again, did you request picture?");

        string Answer(string text) =>
            UnclearRequests.Classify(text, config.ConfirmAffirmTriggers, config.ConfirmNegativeTriggers).ToString();

        Eq("\"Overlord, affirm\" is yes", Answer("Overlord, affirm"), "Affirm");
        Eq("\"Overlord, that's correct\" too", Answer("Overlord, that's correct"), "Affirm");
        Eq("\"Overlord, negative\" is no", Answer("Overlord, negative"), "Negative");
        Eq("both at once is no answer", Answer("affirm, negative"), "Other");
        Eq("a new request is no answer", Answer("Overlord, picture"), "Other");
        Eq("\"incorrect\" is not \"correct\" - whole words only", Answer("that was incorrect"), "Other");

        var book = new UnclearRequests();
        var now = new DateTime(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
        book.Ask("Mobius 1-1", 251_000_000, "Overlord, bogey dope", "bogey dope", now);
        Check("a question is open", book.Open(now) == 1);
        Check("not for another pilot", book.Take("Springfield 3-1", 251_000_000, now) == null);
        Check("not on another radio", book.Take("Mobius 1-1", 255_000_000, now) == null);
        var taken = book.Take("Mobius 1-1", 251_000_000, now.AddSeconds(10));
        Check("the pilot's next transmission gets it, with the request to carry out", taken?.Text == "Overlord, bogey dope");
        Check("and only once", book.Take("Mobius 1-1", 251_000_000, now.AddSeconds(11)) == null);

        book.Ask("Mobius 1-1", 251_000_000, "Overlord, picture", "picture", now);
        Check($"after {UnclearRequests.AnswerWindow.TotalSeconds:0} seconds the question has run out",
            book.Take("Mobius 1-1", 251_000_000, now + UnclearRequests.AnswerWindow + TimeSpan.FromSeconds(1)) == null);

        Section("The default answer words are not requests");

        Check("no yes or no word is also a request phrase",
            TriggerMatcher.FindVocabularyConflicts(config.ConfirmAffirmTriggers.Concat(config.ConfirmNegativeTriggers), triggers).Count == 0);
        var warnings = new List<string>();
        AppConfig.ValidateValues(new AppConfig { GeminiApiKey = "key" }, warnings.Add);
        Check("so the defaults raise no warning about them", !warnings.Any(w => w.Contains("Confirm", StringComparison.Ordinal)),
            string.Join(" | ", warnings.Where(w => w.Contains("Confirm", StringComparison.Ordinal))));

        warnings.Clear();
        AppConfig.ValidateValues(new AppConfig { GeminiApiKey = "key", ConfirmAffirmTriggers = new() { "picture" } }, warnings.Add);
        Check("one that is a request is warned about", warnings.Any(w => w.Contains("\"picture\"", StringComparison.Ordinal)),
            string.Join(" | ", warnings));

        warnings.Clear();
        AppConfig.ValidateValues(new AppConfig { GeminiApiKey = "key", ConfirmAffirmTriggers = new() }, warnings.Add);
        Check("and asking back with no way to say yes", warnings.Any(w => w.Contains("ConfirmAffirmTriggers is empty", StringComparison.Ordinal)));

        Section("Every request has a name for the question");

        var unnamedIntel = Enum.GetValues<IntelRequestKind>().Where(k => k != IntelRequestKind.None && RequestNames.Question(k) == null).ToList();
        Check("every tactical request", unnamedIntel.Count == 0, string.Join(", ", unnamedIntel));
        var unnamedAirfield = Enum.GetValues<AirfieldRequestKind>().Where(k => k != AirfieldRequestKind.None && RequestNames.Question(k) == null).ToList();
        Check("every airfield request", unnamedAirfield.Count == 0, string.Join(", ", unnamedAirfield));

        Section("Read-back: the answer says what was understood");

        Eq("the request goes in front", RequestNames.WithReadBack(true, RequestNames.ReadBack(IntelRequestKind.BogeyDope), "Bogey, BRAA two seven zero, thirty."),
            "Bogey dope. Bogey, BRAA two seven zero, thirty.");
        Eq("a negative says which request it refuses",
            RequestNames.WithReadBack(true, RequestNames.ReadBack(AirfieldRequestKind.RunwayInUse), "Negative, no airfield data available at this time."),
            "Runway in use. Negative, no airfield data available at this time.");
        Eq("an answer that starts with it already is left alone",
            RequestNames.WithReadBack(true, RequestNames.ReadBack(IntelRequestKind.AlphaCheck), "Alpha check, bullseye zero three zero, twelve miles."),
            "Alpha check, bullseye zero three zero, twelve miles.");
        Eq("only the whole name counts: \"Threat, bearing\" does not say which request it answers",
            RequestNames.WithReadBack(true, RequestNames.ReadBack(IntelRequestKind.Threat), "Threat, bearing one eight zero."),
            "Threat check. Threat, bearing one eight zero.");
        Eq("a threat circle's confirmation names itself", RequestNames.WithReadBack(true, RequestNames.ReadBack(IntelRequestKind.ThreatCircleStart), "Threat circle active, 40 miles."),
            "Threat circle active, 40 miles.");
        Eq("off: unchanged", RequestNames.WithReadBack(false, "Picture", "Group A."), "Group A.");

        Section("The bot uses all of it, in the right order");

        var bot = ReadSource("src/Darkstar.Bot/BotService.cs");
        Check("the hints leave out every request phrase", bot.Contains("requestTriggers)", StringComparison.Ordinal) &&
                                                          bot.Contains("var requestTriggers = AppConfig.RequestTriggers(config);", StringComparison.Ordinal));
        Check("Gemini gets them", bot.Contains("gemini.TranscribeAndReplyAsync(audio, hints, coalitionLabel)", StringComparison.Ordinal));
        Check("Whisper gets them", bot.Contains("whisper.TranscribeAsync(audio, SpeechHints.WhisperPrompt(hints), stoppingToken)", StringComparison.Ordinal));

        var askAt = bot.IndexOf("unclear.Ask(senderRawName, session.FrequencyHz, askText", StringComparison.Ordinal);
        var takeAt = bot.IndexOf("unclear.Take(senderRawName, session.FrequencyHz, askedAt)", StringComparison.Ordinal);
        var firstAction = bot.IndexOf("if (RadioCheck.Matches(config, text)", StringComparison.Ordinal);
        var intelAt = bot.IndexOf("await intel.AnswerAsync(kind, text", StringComparison.Ordinal);
        Check("an answer to a question is looked for before anything is carried out",
            takeAt > 0 && firstAction > 0 && takeAt < firstAction, $"take {takeAt}, first action {firstAction}");
        Check("and the question is asked before it, too - a guess never reaches the mission data",
            askAt > 0 && askAt < firstAction && askAt < intelAt, $"ask {askAt}, first action {firstAction}, intel {intelAt}");
        Check("the read-back is applied to tactical and airfield answers",
            bot.Contains("RequestNames.ReadBack(kind), intelResult.Reply", StringComparison.Ordinal) &&
            bot.Contains("RequestNames.ReadBack(airfieldKind), airfieldResult.Reply", StringComparison.Ordinal));

        Section("On by default");

        Check("names for the transcriber", config.SpeechMissionHints);
        Check("asking back", config.ConfirmUnclearRequests);
        Check("read-back", config.ReadBackRequests);
    }
}
