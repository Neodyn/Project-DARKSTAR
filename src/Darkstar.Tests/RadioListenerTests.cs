using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// Who is heard on a radio, and when. Every case here is a wake word that used to be lost, or
/// answered to the wrong pilot: two pilots at once, a call so short that it was over before the
/// recogniser was, a call while the bot itself was talking.
/// </summary>
internal static class RadioListenerTests
{
    private const short Talk = 3000, Quiet = 10, Wake = 9001, WakeLate = 9002;

    /// <summary>
    /// A recogniser that reads the packet's sample value instead of listening: Wake is recognised at
    /// once, WakeLate only once the transmission is over - as Vosk does with the last few tenths.
    /// </summary>
    private sealed class FakeDetector : IHotwordDetector
    {
        private readonly List<short> _heard = new();
        private bool _pending, _ended = true;

        public string Heard => string.Join(' ', _heard.Distinct());

        public bool ProcessAudio(byte[] pcm)
        {
            if (_ended) { _heard.Clear(); _ended = false; }
            var value = BitConverter.ToInt16(pcm, 0);
            _heard.Add(value);
            if (value == WakeLate) _pending = true;
            return value == Wake;
        }

        public bool EndTransmission()
        {
            var hit = _pending;
            _pending = false;
            _ended = true;
            return hit;
        }
    }

    /// <summary>A radio with a clock: sends 20 ms packets and lets the watchdog tick, noting what comes of it.</summary>
    private sealed class Radio
    {
        public readonly List<ListenEvent> Events = new();
        public readonly RadioListener Listener;
        public int Detectors;
        public DateTime Now = new(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        public Radio() => Listener = new RadioListener(() => { Detectors++; return new FakeDetector(); },
            preRollSeconds: 0.1, silentPacketsToStop: 10, noAudioTimeout: TimeSpan.FromSeconds(1));

        public void Send(string who, short value, int packets = 1)
        {
            for (var i = 0; i < packets; i++) SendTogether((who, value));
        }

        /// <summary>One packet from each, within the same 20 ms.</summary>
        public void SendTogether(params (string Who, short Value)[] packets)
        {
            foreach (var (who, value) in packets)
                Events.AddRange(Listener.Hear(who, who + " name", 2, Packet(value), Now));
            Now = Now.AddMilliseconds(20);
        }

        public void Wait(int milliseconds)
        {
            for (var t = 0; t < milliseconds; t += 100)
            {
                Now = Now.AddMilliseconds(100);
                Events.AddRange(Listener.Tick(Now));
            }
        }

        public string Kinds => string.Join(' ', Events.Select(e => $"{e.SpeakerId}:{e.Kind}"));
        public ListenEvent Only(ListenEventKind kind) => Events.Single(e => e.Kind == kind);
    }

    private static byte[] Packet(short value)
    {
        var pcm = new byte[960 * 2];
        for (var i = 0; i < 960; i++) BitConverter.TryWriteBytes(pcm.AsSpan(i * 2), value);
        return pcm;
    }

    /// <summary>The sample value of each packet in a recording, runs collapsed: "3000x5 9001x1".</summary>
    private static string Contents(byte[] audio)
    {
        var values = Enumerable.Range(0, audio.Length / 1920).Select(i => BitConverter.ToInt16(audio, i * 1920)).ToList();
        var runs = new List<string>();
        for (var i = 0; i < values.Count;)
        {
            var n = 1;
            while (i + n < values.Count && values[i + n] == values[i]) n++;
            runs.Add($"{values[i]}x{n}");
            i += n;
        }
        return string.Join(' ', runs);
    }

    public static void Run()
    {
        Section("One pilot, one call");

        var radio = new Radio();
        radio.Send("a", Talk, 20);
        radio.Send("a", Wake);
        Check("the wake word starts a recording at once", radio.Kinds == "a:Detected" && radio.Listener.IsRecording, radio.Kinds);
        radio.Send("a", 4000, 5);
        radio.Wait(900);
        Check("the recording waits for the pilot to carry on", radio.Kinds == "a:Detected", radio.Kinds);
        radio.Wait(300);
        Check("and ends when no more audio comes", radio.Kinds == "a:Detected a:Finished" && !radio.Listener.IsRecording, radio.Kinds);
        var finished = radio.Only(ListenEventKind.Finished);
        Check("it holds the pre-roll, the wake word and the request", Contents(finished.Audio) == "3000x4 9001x1 4000x5", Contents(finished.Audio));
        Check("it knows whose it is", finished is { SpeakerId: "a", SpeakerName: "a name", Coalition: 2, ByTimeout: true });

        radio = new Radio();
        radio.Send("a", Wake);
        radio.Send("a", 4000, 5);
        radio.Send("a", Quiet, 10);
        Check("an open microphone gone quiet ends it too", radio.Kinds == "a:Detected a:Finished" &&
            !radio.Only(ListenEventKind.Finished).ByTimeout, radio.Kinds);
        radio.Send("a", Talk, 5);
        radio.Wait(1500);
        Check("and what follows an answered request is not a miss", radio.Kinds == "a:Detected a:Finished", radio.Kinds);

        radio = new Radio();
        radio.Send("a", Wake);
        radio.Wait(600);
        radio.Send("a", 4000, 3);
        radio.Wait(1200);
        Check("keying up again within the timeout carries on with the same request",
            Contents(radio.Only(ListenEventKind.Finished).Audio) == "9001x1 4000x3", radio.Kinds);

        Section("A call that is over before the recogniser is");

        radio = new Radio();
        radio.Send("a", WakeLate, 2);
        radio.Send("a", 4000, 30);
        Check("while it lasts, nothing has been recognised", radio.Kinds == "", radio.Kinds);
        radio.Wait(600);
        Check("it is found when the transmission ends", radio.Kinds == "a:Detected" && radio.Events[0].AtTheEnd, radio.Kinds);
        radio.Wait(600);
        Check("and the whole transmission is the request, not just the pre-roll",
            Contents(radio.Only(ListenEventKind.Finished).Audio) == "9002x2 4000x30", radio.Kinds);

        // The old fault: the leftover came out with the next pilot's first packet, under his name.
        radio = new Radio();
        radio.Send("a", WakeLate, 2);
        radio.Wait(1500);
        radio.Send("b", Talk, 10);
        radio.Wait(1500);
        Check("it is never answered to the next pilot", radio.Kinds == "a:Detected a:Finished b:Missed", radio.Kinds);

        // Without a tick in between: the gap itself counts, not the watchdog noticing it.
        radio = new Radio();
        radio.Send("a", Talk, 3);
        radio.Now = radio.Now.AddSeconds(5);
        radio.Send("a", 4000, 3);
        Check("a gap separates two transmissions of one pilot", radio.Kinds == "a:Missed", radio.Kinds);
        Check("each with its own transcript", radio.Events[0].Heard == "3000", radio.Events[0].Heard);

        Section("Only while a transmit key is pressed");

        radio = new Radio();
        radio.Wait(60_000);
        Check("a silent radio does nothing at all", radio.Kinds == "", radio.Kinds);
        radio.Send("a", Talk, 5);
        radio.Wait(600);
        radio.Events.Clear();
        radio.Wait(60_000);
        Check("and is silent again once the key is released", radio.Kinds == "" && !radio.Listener.IsRecording, radio.Kinds);

        var srs = ReadSource("src/Darkstar.Bot/SrsConnection.cs");
        Check("audio reaches the bot in one place: a packet on a monitored frequency",
            srs.Split("OnAudioReceived?.Invoke(").Length == 2 && srs.Contains("OnAudioReceived?.Invoke(pcm, freq, speaker);", StringComparison.Ordinal));

        Section("Two pilots at once");

        radio = new Radio();
        for (var i = 0; i < 5; i++) radio.SendTogether(("a", Talk), ("b", 4000));
        radio.SendTogether(("a", Wake), ("b", 4000));
        for (var i = 0; i < 5; i++) radio.SendTogether(("a", Talk), ("b", 4000));
        radio.Wait(1500);
        Check("the one who called is heard", radio.Events.Any(e => e is { SpeakerId: "a", Kind: ListenEventKind.Finished }), radio.Kinds);
        Check("and nobody else is in the recording",
            Contents(radio.Only(ListenEventKind.Finished).Audio) == "3000x4 9001x1 3000x5", Contents(radio.Only(ListenEventKind.Finished).Audio));

        radio = new Radio();
        radio.Send("a", Wake);
        for (var i = 0; i < 5; i++) radio.SendTogether(("a", Talk), ("b", 4000));
        radio.SendTogether(("a", Talk), ("b", Wake));
        radio.Wait(1500);
        Check("a call during somebody else's request is a request of its own",
            radio.Events.Count(e => e.Kind == ListenEventKind.Finished) == 2, radio.Kinds);
        Check("two pilots took two recognisers", radio.Detectors == 2, $"{radio.Detectors}");
        radio.Send("c", Talk);
        radio.Wait(1500);
        Check("which are used again rather than made anew", radio.Detectors == 2, $"{radio.Detectors}");

        radio = new Radio();
        for (var i = 0; i < 3; i++) radio.SendTogether(Enumerable.Range(0, 10).Select(n => ($"p{n}", Talk)).ToArray());
        Check("a whole server shouting does not make a recogniser for each", radio.Detectors == RadioListener.MaxSpeakers, $"{radio.Detectors}");

        Section("What was missed is kept from its beginning");

        radio = new Radio();
        radio.Send("a", 5000, 5);
        radio.Send("a", Talk, 200);
        radio.Wait(600);
        Check("a miss holds the whole transmission - the wake word is at the front",
            Contents(radio.Only(ListenEventKind.Missed).Audio) == "5000x5 3000x200", Contents(radio.Only(ListenEventKind.Missed).Audio));

        var ring = new AudioRing(10);
        ring.Append(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 });
        Check("the end of a ring, in whole samples", ring.Last(5).SequenceEqual(new byte[] { 9, 10, 11, 12 }), string.Join(",", ring.Last(5)));
        Check("and no more than it holds", ring.Last(100).Length == 10);

        Section("The bot's own voice");

        var start = new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        Check("a pilot is heard", RadioListener.IsPilot("Enfield 1-1", start.AddHours(-1), "DARKSTAR", null));
        Check("also while the bot is transmitting", RadioListener.IsPilot("Enfield 1-1", start.AddHours(-1), "DARKSTAR", start));
        Check("the bot is not, whether it is transmitting or not",
            !RadioListener.IsPilot("DARKSTAR", start.AddHours(-1), "DARKSTAR", null) && !RadioListener.IsPilot("darkstar", start.AddHours(-1), "DARKSTAR", start));
        Check("nor a client that appeared for this transmission, whatever its name",
            !RadioListener.IsPilot("Tower", start.AddSeconds(1), "DARKSTAR", start));
        Check("nor one nobody announced", !RadioListener.IsPilot(null, null, "DARKSTAR", start));
        Check("which is a pilot again once the bot is silent", RadioListener.IsPilot(null, null, "DARKSTAR", null));

        Section("The spacing does not matter");

        var overlord = HotwordVariants.BuildRegex(new[] { "overlord" });
        Check("\"over lord\" is Overlord without a variant", overlord.IsMatch("over lord bogey dope"));
        Check("still not inside another word", !overlord.IsMatch("rover lord") && !overlord.IsMatch("over lords"));
        Check("a wake word of two words may come as one", HotwordVariants.BuildRegex(new[] { "dark star" }).IsMatch("darkstar picture"));

        Eq("a near miss names what was heard", HotwordVariants.NearMiss(new[] { "overlord" }, "overload request picture") ?? "", "overload");
        Check("ordinary talk is none", HotwordVariants.NearMiss(new[] { "overlord" }, "two you have a bandit on your six") == null);

        Section("Whether the model knows the wake word");

        var model = new HashSet<string> { "overlord", "dark", "star", "over", "lord" };
        Check("a known word", WakeWordVocabulary.Check(new[] { "overlord" }, model.Contains).Verdict == WakeWordVocabulary.Verdict.Known);
        var two = WakeWordVocabulary.Check(new[] { "darkstar" }, model.Contains);
        Check("an invented one that comes out as two", two.Verdict == WakeWordVocabulary.Verdict.InTwo && two.HeardAs == "dark star", $"{two}");
        var unknown = WakeWordVocabulary.Check(new[] { "adlerhorst" }, model.Contains);
        Check("one that can never come out", unknown.Verdict == WakeWordVocabulary.Verdict.Unknown && unknown.Unknown.Single() == "adlerhorst", $"{unknown}");
        Check("a variant the model knows is enough",
            WakeWordVocabulary.Check(new[] { "adlerhorst", "over lord" }, model.Contains).Verdict == WakeWordVocabulary.Verdict.Known);

        Eq("the spellings a second look listens for are made of words the model knows",
            string.Join("|", WakeWordVocabulary.Spellings(new[] { "overlord", "darkstar", "adlerhorst" }, model.Contains)),
            "overlord|over lord|dark star");

        Section("A recording is tested against its own radio");

        var plan = new AppConfig
        {
            VoskKeyword = "Overlord",
            Radios = new() { new RadioConfig { FrequencyHz = 252_000_000, Keyword = "Crystal Palace" }, new RadioConfig { FrequencyHz = 251_000_000 } }
        };
        Eq("its own wake word", string.Join("|", HotwordVariants.ForRecording("2026-12-30_20-15-00.123_252.000MHz_missed_x.wav", plan) ?? new()), "crystal palace");
        Eq("also from a name written with a comma", string.Join("|", HotwordVariants.ForRecording("2026-12-30_20-15-00.123_252,000MHz_missed_x.wav", plan) ?? new()), "crystal palace");
        Eq("the global one for a radio without", string.Join("|", HotwordVariants.ForRecording("a_251.000MHz_hit_x.wav", plan) ?? new()), "overlord");
        Check("and none for a file that names no radio", HotwordVariants.ForRecording("my test.wav", plan) == null &&
            HotwordVariants.ForRecording("a_300.000MHz_hit_x.wav", plan) == null);

        Section("The towers' own wake word and voice");

        var tower = new RadioConfig { FrequencyHz = 133_000_000, Callsign = "Batumi Tower", AnswerAirfieldRequests = true, AnswerTacticalRequests = false };
        var awacs = new RadioConfig { FrequencyHz = 251_000_000, Callsign = "Overlord" };
        var split = new AppConfig { VoskKeyword = "Overlord", VoskKeywordVariants = new() { "oberlord" }, VoiceName = "David", TowerVoiceName = "Zira", Radios = new() { tower, awacs } };
        Eq("ATC unless told otherwise", RadioIdentity.WakeWord(tower, split), "ATC");
        Eq("the AWACS keeps the global word", string.Join("|", RadioIdentity.WakeWords(awacs, split)), "overlord|oberlord");
        Check("the tower does not listen for it, nor for its variants",
            !RadioIdentity.WakeWords(tower, split).Any(w => w is "overlord" or "oberlord"));
        Eq("each in its own voice", RadioIdentity.Voice(tower, split) + "/" + RadioIdentity.Voice(awacs, split), "Zira/David");
        Eq("a tower on the map is a tower for its recordings too",
            HotwordVariants.ForRecording("a_133.000MHz_hit_x.wav", split)?.FirstOrDefault() ?? "", "atc");
        Eq("and on a marker", RadioIdentity.WakeWordAt(133_000_000, split), "ATC");

        var ownTower = new RadioConfig { Keyword = "Batumi", Voice = "Mark", AnswerAirfieldRequests = true, AnswerTacticalRequests = false };
        Eq("what a tower sets itself goes first", RadioIdentity.WakeWord(ownTower, split) + "/" + RadioIdentity.Voice(ownTower, split), "Batumi/Mark");
        var emptied = new AppConfig { VoskKeyword = "Overlord", VoiceName = "David", TowerKeyword = " ", TowerVoiceName = "" };
        Eq("both left empty: the global ones, as before", RadioIdentity.WakeWord(tower, emptied) + "/" + RadioIdentity.Voice(tower, emptied), "Overlord/David");
        Check("a radio for everything is no tower", !RadioIdentity.IsTower(new RadioConfig { AnswerAirfieldRequests = true }) &&
            !RadioIdentity.IsTower(new RadioConfig { AnswerTacticalRequests = false }) && !RadioIdentity.IsTower(new RadioConfig()));
        Check("a generated tower is one", TowerPlan.ToRadios(TowerPlan.Plan(new[] { new Airfield { Name = "Batumi", Lat = 41, Lon = 41 } }, split)).All(RadioIdentity.IsTower));
        Check("the tower voice is checked at startup like the others",
            PiperVoices.UsedBy(new AppConfig { TowerVoiceName = "piper:en_US-joe-medium" }).Contains("piper:en_US-joe-medium"));

        Section("An abbreviation is spoken letter by letter");

        Eq("ATC, and what sounds the same", string.Join("|", HotwordVariants.Resolve("ATC", null)), "atc|a t c|eighty c|eighty see|eighty sea");
        Eq("another one in capitals", string.Join("|", HotwordVariants.Resolve("GCI", null)), "gci|g c i");
        Eq("a short word is a word", string.Join("|", HotwordVariants.Resolve("Mike", null)), "mike");
        var atc = HotwordVariants.BuildRegex(HotwordVariants.Resolve("ATC", null));
        Check("heard as letters", atc.IsMatch("a t c request taxi"));
        Check("or as the number", atc.IsMatch("batumi eighty see request taxi"));
        Check("but not in ordinary words", !atc.IsMatch("we are at the field") && !atc.IsMatch("turn heading eighty") && !atc.IsMatch("catch you later"));
        Check("\"at\" is no near miss of it", HotwordVariants.NearMiss(HotwordVariants.Resolve("ATC", null), "we are at angels eighty") == null,
            HotwordVariants.NearMiss(HotwordVariants.Resolve("ATC", null), "we are at angels eighty") ?? "");
        Eq("\"a d c\" is", HotwordVariants.NearMiss(HotwordVariants.Resolve("ATC", null), "a d c request taxi") ?? "", "a d c");
        var letters = new HashSet<string> { "a", "t", "c", "eighty", "see" };
        Check("a model that knows the letters can hear it",
            WakeWordVocabulary.Check(HotwordVariants.Resolve("ATC", null), letters.Contains).Verdict == WakeWordVocabulary.Verdict.Known);
        Check("the second look listens for the letters",
            WakeWordVocabulary.Spellings(HotwordVariants.Resolve("ATC", null), letters.Contains).Contains("a t c"));

        Section("Where the transmit key is enough");

        var names = new[] { "overlord", "Overlord" };
        Check("off unless asked for: it sends everything on the frequency to the transcriber", !new RadioConfig().AnswerWithoutWakeWord);
        Check("a known request is answered", KeyedRequest.Reason("request bogey dope", names, "bogey dope", null, false) == "bogey dope");
        Check("so is a phrase", KeyedRequest.Reason("radio check", names, null, null, true) != null);
        Check("and anything with the callsign in it, however it is spaced",
            KeyedRequest.Reason("over lord how is the weather", names, null, null, false)?.Contains("over lord", StringComparison.Ordinal) == true);
        Check("a request the transcriber was not sure of is asked back", KeyedRequest.Reason("bogey dove", names, null, "bogey dope", false) != null);
        Check("two pilots talking to each other are left alone", KeyedRequest.Reason("two, break left", names, null, null, false) == null);
        Check("and a click of the key says nothing", KeyedRequest.Reason(" ", names, null, null, false) == null);

        var open = new AppConfig { SpeechEngine = "Gemini", Radios = new() { new RadioConfig { FrequencyHz = 251_000_000, AnswerWithoutWakeWord = true } } };
        Check("the privacy line names the frequency", NetworkUse.Describe(open)[0].Detail.Contains("251.000 MHz (AnswerWithoutWakeWord)", StringComparison.Ordinal),
            NetworkUse.Describe(open)[0].Detail);

        Section("Wired into the bot");

        var bot = ReadSource("src/Darkstar.Bot/BotService.cs");
        var watchdog = bot[bot.IndexOf("// Watchdog: notices", StringComparison.Ordinal)..];
        watchdog = watchdog[..watchdog.IndexOf("}, stoppingToken);", StringComparison.Ordinal)];
        Check("the watchdog ends transmissions on every radio", watchdog.Contains("session.Listener.Tick(DateTime.UtcNow)", StringComparison.Ordinal));
        Check("and never waits for an answer to be worked out", !watchdog.Contains("FinalizeRecordingAsync", StringComparison.Ordinal));
        Check("the radio is not deaf while the bot talks", bot.Contains("srs.IsPilot(speaker.Guid, session.TransmittingSince)", StringComparison.Ordinal));
        var gate = bot.IndexOf("KeyedRequest.Reason(", StringComparison.Ordinal);
        Check("without the wake word, the transcript decides before anything is answered",
            gate > bot.IndexOf("[STT] \\\"{text}", StringComparison.Ordinal) && gate < bot.IndexOf("string? intelReply = null;", StringComparison.Ordinal));
        Check("and only then does it count against the pilot's limit",
            bot.Contains("if (!withoutWakeWord && await OverRateLimitAsync()) return;", StringComparison.Ordinal) &&
            bot.IndexOf("if (await OverRateLimitAsync()) return;", StringComparison.Ordinal) > gate);
        var look = ReadSource("src/Darkstar.Bot/HotwordSecondLook.cs");
        Check("a second look may only choose between the wake word and something else", look.Contains("spellings.Append(\"[unk]\")", StringComparison.Ordinal));
        Check("and is only taken with a model that can be restricted", look.Contains("HCLr.fst", StringComparison.Ordinal));
        Check("what it finds goes through the transcript like any call without the wake word",
            bot.Contains("secondLook: !session.AnswersWithoutWakeWord", StringComparison.Ordinal) &&
            bot.Contains("var withoutWakeWord = recording.Kind == ListenEventKind.Missed;", StringComparison.Ordinal));
        Check("a wake word the model does not know is said at startup", bot.Contains("WakeWordVocabulary.Check(", StringComparison.Ordinal));

        var vosk = ReadSource("src/Darkstar.Bot/VoskHotwordDetector.cs");
        var tail = vosk.IndexOf("_recognizer.AcceptWaveform(Tail", StringComparison.Ordinal);
        Check("the recogniser is given silence, then asked for the rest",
            tail > 0 && vosk.IndexOf("_recognizer.FinalResult()", StringComparison.Ordinal) > tail);
        Check("the test runner ends its transmissions like the bot does",
            ReadSource("src/Darkstar.Bot/HotwordTestRunner.cs").Contains("detector.EndTransmission()", StringComparison.Ordinal));
    }
}
