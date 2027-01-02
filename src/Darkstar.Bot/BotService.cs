using Microsoft.Extensions.Hosting;
using System.Linq;
using Vosk;

namespace Darkstar;

/// <summary>
/// The actual bot logic, wrapped as a BackgroundService so it can run either as a normal
/// console app (via `dotnet run` / the .exe directly) or as a real Windows Service, using the
/// exact same code either way (Program.cs decides which based on how the process was started).
/// </summary>
public sealed class BotService : BackgroundService
{
    private readonly IHostApplicationLifetime _lifetime;
    private SrsConnection? _srs;

    /// <summary>
    /// What became of each transmission, for the quality report. Held here rather than inside the
    /// receive loop so shutdown can summarise it, and locked because several radios reach it from
    /// their own threads.
    ///
    /// "It does not understand me" is the hardest complaint to act on. This is the bot keeping
    /// the evidence as it goes, so nobody has to set up an experiment to get numbers.
    /// </summary>
    private readonly List<Transmission> _heard = new();

    private int _sayAgainCount;

    /// <summary>speech-review.json, next to config.json - see SpeechReview. Null until RunAsync has a folder.</summary>
    private string? _reviewPath;

    /// <summary>One writer at a time for speech-review.json; several radios can miss in the same second.</summary>
    private readonly object _reviewLock = new();

    private void Remember(string pilot, double frequencyHz, string transcript,
        TransmissionOutcome outcome, string? trigger)
    {
        SpeechReport? running = null;

        // What was heard and not understood goes to the list the config editor turns into
        // corrections. Not while logging is off: somebody who switched that off asked for the bot
        // to keep no record of what was said, and this would be one.
        if (outcome == TransmissionOutcome.Unmatched && _reviewPath != null && _config?.LoggingEnabled == true &&
            !string.IsNullOrWhiteSpace(transcript))
        {
            try
            {
                lock (_reviewLock)
                {
                    // Read back every time rather than kept in memory: the editor's "clear the
                    // list" deletes the file, and a copy held here would write it all back.
                    var list = SpeechReview.Add(SpeechReview.Load(_reviewPath), transcript, DateTime.UtcNow);
                    SpeechReview.Save(_reviewPath, list);
                }
            }
            catch (Exception ex)
            {
                Logger.Debug($"[Speech] {SpeechReview.FileName} not updated: {ex.Message}");
            }
        }

        lock (_heard)
        {
            _heard.Add(new Transmission(DateTime.UtcNow, pilot ?? "", frequencyHz,
                transcript ?? "", outcome, trigger));

            if (_heard.Count > SpeechQuality.MaxRemembered) _heard.RemoveAt(0);

            // A running line every so often, because a dedicated server is usually killed rather
            // than stopped - a report that only appears at shutdown is one nobody ever sees.
            if (_heard.Count % 25 == 0) running = SpeechQuality.Analyse(_heard, _sayAgainCount);
        }

        // Outside the lock on purpose: this one is taken by every radio's receive loop, and the
        // logger can block on disk. Holding it across a write would stall the radios behind it.
        if (running != null)
            Logger.Log($"[Speech] So far: {running.Calls} of {running.Total} transmissions understood as a call, " +
                       $"{running.Unmatched} matched nothing, {running.ImmediateRepeats} were a pilot trying again.");
    }

    /// <summary>The full report, for the log at shutdown.</summary>
    private void ReportSpeechQuality()
    {
        List<Transmission> snapshot;
        int sayAgains;
        lock (_heard)
        {
            snapshot = _heard.ToList();
            sayAgains = _sayAgainCount;
        }

        foreach (var line in SpeechQuality.Describe(SpeechQuality.Analyse(snapshot, sayAgains)))
            Logger.Log($"[Speech] {line}");
    }

    private AppConfig? _config;
    private Model? _voskModel;

    public BotService(IHostApplicationLifetime lifetime)
    {
        _lifetime = lifetime;
    }

    /// <summary>
    /// Per-radio runtime state: every monitored frequency gets its own hotword detector,
    /// recording buffer, pre-roll buffer, and self-mute flag, so activity on one radio never
    /// interferes with another (e.g. two pilots talking on different frequencies at once).
    /// </summary>
    private sealed class RadioSession
    {
        public double FrequencyHz;
        public string Modulation = "AM";
        public string Callsign = "Overlord";


        /// <summary>
        /// TTS voice for this radio's replies, resolved once at startup (radio's own, else the
        /// global one, else empty for whatever ExternalAudio picks). Empty is passed through
        /// rather than substituted, so the decision stays in one place.
        /// </summary>
        public string Voice = "";

        /// <summary>
        /// The voice that reads a menu click back as the pilot. Resolved once at startup against
        /// the voices this machine actually has; null means none was distinguishable from
        /// <see cref="Voice"/>, and the read-back stays off for this radio.
        /// </summary>
        public string? EchoVoice;

        /// <summary>Who is talking, whether they said the wake word, and what they said after it.</summary>
        public RadioListener Listener = null!;

        /// <summary>The wake word as it is written in the configuration.</summary>
        public string WakeWord = "";

        /// <summary>Every spelling of the wake word this radio accepts, the wake word first.</summary>
        public IReadOnlyList<string> WakeWords = Array.Empty<string>();

        /// <summary>The transmit key is enough here - see <see cref="KeyedRequest"/>.</summary>
        public bool AnswersWithoutWakeWord;

        /// <summary>Listens for the wake word alone in what was missed; null when off or not possible with this model.</summary>
        public HotwordSecondLook? SecondLook;

        /// <summary>Near misses already pointed out in the log: once is a hint, every time is noise.</summary>
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> NearMisses = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// What this radio is for. Resolved once at startup from the radio's own three-way
        /// setting and the global master switch, so the hot path is a plain bool.
        /// </summary>
        public bool AnswersTactical = true;
        public bool AnswersAirfield = true;

        /// <summary>
        /// Whether this radio tells pilots where other players are. Its own role rather than part
        /// of the tactical one, because it is a different decision - the tactical replies are about
        /// the enemy, this is about your own side.
        /// </summary>
        public bool AnswersFriendlyPosition;

        /// <summary>True while a request is being recorded on this radio.</summary>
        public bool IsRecording => Listener.IsRecording;

        /// <summary>
        /// When the current transmission of the bot on this radio began, null while it is silent.
        /// Not a mute: pilots are heard meanwhile, only the bot's own voice is not. Kept as ticks,
        /// because it is written by the reply and read on the audio path (0 = silent).
        /// </summary>
        public DateTime? TransmittingSince
        {
            get
            {
                var ticks = Interlocked.Read(ref _transmittingSince);
                if (ticks == 0) return null;
                return new DateTime(ticks, DateTimeKind.Utc);
            }
            set => Interlocked.Exchange(ref _transmittingSince, value?.Ticks ?? 0);
        }

        private long _transmittingSince;

        /// <summary>
        /// Serializes everything this radio transmits. Without it, a slow-request acknowledgement
        /// and the real reply could end up starting DCS-SR-ExternalAudio.exe twice at the same
        /// time on the same frequency, talking over each other.
        /// </summary>
        public readonly SemaphoreSlim TransmitLock = new(1, 1);

        /// <summary>
        /// Cancels the pending "message received, standby" acknowledgement for the request
        /// currently being processed on this radio - used as soon as the real reply is ready (or
        /// the request is dropped), so the acknowledgement is only ever sent while the pilot
        /// would actually still be waiting.
        /// </summary>
        public CancellationTokenSource? PendingAckCts;

        /// <summary>Whose request <see cref="PendingAckCts"/> belongs to - two pilots can be recorded at once.</summary>
        public string PendingAckSpeaker = "";
    }

    /// <summary>
    /// Pairs each airfield with the tower frequency that serves it: the nearest radio that answers
    /// airfield requests. With one tower per airfield this is the obvious one-to-one mapping; with a
    /// single tower for the whole map every airfield maps to that one, which is also correct, because
    /// the airfield is resolved from the pilot's own position rather than from the frequency.
    /// </summary>
    /// <remarks>
    /// Distance is measured against the frequency's own callsign rather than a configured position,
    /// because a radio has no position: a generated tower carries its airfield's name in its
    /// callsign, so matching on that is exact where it exists and simply falls back to "all airfields
    /// share the one tower" where it does not.
    /// </remarks>
    private static Dictionary<string, double> TowerFrequencyByAirfield(
        IReadOnlyList<Airfield> airfields, IEnumerable<RadioSession> radios, string callsignSuffix)
    {
        var towers = radios.Where(r => r.AnswersAirfield).ToList();
        var byCallsign = towers.Select(t => new TowerCalls.Radio(t.FrequencyHz, t.Callsign, true, false)).ToList();
        var map = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        if (towers.Count == 0) return map;

        foreach (var airfield in airfields)
        {
            if (string.IsNullOrWhiteSpace(airfield.Name)) continue;

            // The tower the generator named for this airfield, "Senaki Tower" for Senaki-Kolkhi.
            var named = TowerCalls.TowerFor(airfield.Name, airfield.DisplayName, isAirdrome: true, byCallsign, callsignSuffix);
            if (named != null)
            {
                map[airfield.Name] = named.FrequencyHz;
                continue;
            }

            // Otherwise a hand-written callsign that starts with the airfield's name, "Batumi Approach".
            // PilotNames.CanonicalKey folds away spaces, case and punctuation.
            var key = PilotNames.CanonicalKey(airfield.Name);

            var own = towers.FirstOrDefault(t =>
            {
                var callsign = PilotNames.CanonicalKey(t.Callsign);
                return callsign.Length >= 4 && (key.StartsWith(callsign, StringComparison.Ordinal) ||
                                                callsign.StartsWith(key, StringComparison.Ordinal));
            });

            // No tower names this airfield, so whatever single tower exists serves it. With several
            // unnamed towers there is no right answer, and naming one would be a guess.
            map[airfield.Name] = own?.FrequencyHz ?? (towers.Count == 1 ? towers[0].FrequencyHz : 0);
        }

        return map;
    }

    private static string CoalitionLabel(int coalition) => coalition switch
    {
        1 => "Red",
        2 => "Blue",
        _ => "Spectator/Unknown"
    };

    /// <summary>
    /// The callsign the bot addresses a pilot by, taken from their SRS name. See PilotNames for
    /// what gets stripped and why - squadron tags in particular, since "[ISAF] Mobius 1" read out
    /// by a speech engine is not a radio call.
    /// </summary>
    private static string ParseCallsign(string rawName, string separator) =>
        PilotNames.DisplayCallsign(rawName, separator);

    /// <summary>
    /// Makes a callsign sound natural when spoken via TTS: flight numbers digit by digit ("Spare
    /// 15" as "Spare one five", the way every air force says it), hyphens and underscores as
    /// pauses rather than as the word "dash", and squadron tags dropped. Only used right before
    /// building the text that actually goes to the speech engine - logs and everywhere else keep
    /// showing the original, readable "Titan 1-1" form. See PilotNames.ForSpeech.
    /// </summary>
    private static string ForSpeech(string text) => PilotNames.ForSpeech(text);

    /// <summary>
    /// Fills the {pilot}/{callsign} placeholders of the acknowledgement text (AckMessage). If the
    /// pilot's name is unknown (no SRS client entry for the sender), "{pilot}, " is dropped
    /// entirely instead of leaving a dangling comma or an empty form of address.
    /// </summary>
    private static string BuildAckText(string template, string pilotCallsign, string botCallsign)
    {
        if (string.IsNullOrWhiteSpace(template)) return "";

        string text;
        if (string.IsNullOrWhiteSpace(pilotCallsign))
        {
            text = template.Replace("{pilot}, ", "").Replace("{pilot} ", "").Replace("{pilot}", "").Trim();

            // Dropping a leading "{pilot}, " would otherwise leave the sentence starting
            // lower-case ("this is Overlord, ...") in the log output.
            if (text.Length > 0)
                text = char.ToUpperInvariant(text[0]) + text[1..];
        }
        else
        {
            text = template.Replace("{pilot}", pilotCallsign.Trim());
        }

        return text.Replace("{callsign}", botCallsign).Trim();
    }

    /// <summary>Exit code for "the bot is fine, the configuration isn't" - a wrong path, a missing model.</summary>
    public const int ExitCodeConfigurationError = 2;

    /// <summary>Exit code for anything unexpected that stopped the bot from starting.</summary>
    public const int ExitCodeStartupFailure = 3;

    /// <summary>
    /// Wraps the actual startup so that nothing reaches the runtime as an unhandled exception.
    /// An unhandled exception in a BackgroundService takes the whole process down and prints a
    /// .NET stack trace - which tells the person running a voice bot nothing at all. Every
    /// failure that gets here is logged as a sentence, followed by a clean stop.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown (service stop / Ctrl+C).
        }
        catch (VoskModelLoadException ex)
        {
            FailStartup(ex.Message, ex.Hints, ExitCodeConfigurationError);
        }
        catch (Exception ex)
        {
            Logger.Log("");
            Logger.Log($"ERROR: the bot stopped unexpectedly - {ex.GetType().Name}: {ex.Message}");

            // The full trace goes to the log file only; the console gets the readable version.
            Logger.Debug(ex.ToString());

            Logger.Log("The full details are in the log file under logs\\.");
            DiscordNotifier.Notify($"❌ **D.A.R.K.S.T.A.R.** stopped unexpectedly: {ex.Message}");

            Environment.ExitCode = ExitCodeStartupFailure;
            _lifetime.StopApplication();
        }
    }

    /// <summary>Logs a startup failure the way a person can act on it, then stops the host cleanly.</summary>
    private void FailStartup(string message, IReadOnlyList<string> hints, int exitCode)
    {
        Logger.Log("");
        Logger.Log($"ERROR: {message}");
        foreach (var hint in hints)
            Logger.Log($"  - {hint}");
        Logger.Log("");

        DiscordNotifier.Notify($"❌ **D.A.R.K.S.T.A.R.** could not start: {message}");

        Environment.ExitCode = exitCode;
        _lifetime.StopApplication();
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        // IMPORTANT: a Windows Service's working directory defaults to C:\Windows\System32,
        // not the folder the .exe lives in - so config.json/phrases.json must be resolved
        // relative to the executable's own directory, not the current working directory.
        var baseDir = AppContext.BaseDirectory;
        var configPath = Path.Combine(baseDir, "config.json");
        var phraseBookPath = Path.Combine(baseDir, "phrases.json");
        var vocabularyPath = Path.Combine(baseDir, "vocabulary.json");

        // Which files, exactly - before any of them is read, so the folder is already named when
        // a warning about an empty setting follows. See StartupPaths for why this earns its lines.
        foreach (var line in StartupPaths.Describe(baseDir, StartupPaths.Inspect(baseDir)))
            Logger.Log(line);

        var config = AppConfig.LoadOrCreateDefault(configPath);
        if (config == null)
        {
            // Either a new default config was just created, or parsing failed.
            // Either way: the message was already logged in AppConfig - stop the whole host
            // instead of leaving a Windows Service stuck in "starting" with nothing to do.
            _lifetime.StopApplication();
            return;
        }
        _config = config;

        DiscordNotifier.Init(config.DiscordEnabled, config.DiscordWebhookUrl);

        var phrases = PhraseBook.LoadOrCreateDefault(phraseBookPath);
        Logger.Log($"{phrases.Count} fixed reply phrase(s) loaded from phrases.json.");

        var vocabulary = VocabularyBook.LoadOrCreateDefault(vocabularyPath);
        Logger.Log($"{vocabulary.Count} vocabulary hint(s) loaded from vocabulary.json.");

        // A trigger phrase in the vocabulary makes the transcriber turn unclear audio into that
        // very command, which the bot then answers instead of asking for a repeat. Worth a loud
        // warning, because nothing about the symptom points at vocabulary.json.
        AppConfig.WarnAboutVocabularyTriggerConflicts(config, vocabulary);

        // Every phrase that sets off a request: kept out of the names the transcriber is told
        // about, and never mistaken for the answer to "did you request ...?".
        var requestTriggers = AppConfig.RequestTriggers(config);

        // The operator's own corrections (TranscriptFixer, step 2). Listed at startup, and the ones
        // that turn words into a request said so - that is a correction changing what the bot does.
        AirfieldChartBook.Folder = baseDir;
        var correctionsPath = Path.Combine(baseDir, CorrectionBook.FileName);
        var corrections = CorrectionBook.LoadOrCreateDefault(correctionsPath);
        Logger.Log($"{corrections.Count} correction(s) loaded from {CorrectionBook.FileName}.");
        foreach (var entry in corrections)
        {
            var problem = CorrectionBook.Problem(entry);
            if (problem != null)
                Logger.Log($"WARNING: {CorrectionBook.FileName} - \"{entry.Heard}\" is not applied: {problem}.");
            else if (CorrectionBook.MakesRequest(entry, requestTriggers) is { } request)
                Logger.Log($"[Correct] \"{entry.Heard}\" is read as \"{entry.Meant}\" - which is the request \"{request}\".");
        }

        // Words the callsign correction never touches: every request phrase, the yes and no
        // answers, and the phrase triggers - so a near miss can only ever become a name.
        var protectedPhrases = requestTriggers
            .Concat((config.ConfirmAffirmTriggers ?? new List<string>()).Select(t => (string?)t))
            .Concat((config.ConfirmNegativeTriggers ?? new List<string>()).Select(t => (string?)t))
            .Concat(phrases.Select(p => (string?)p.Trigger))
            .ToList();

        _reviewPath = Path.Combine(baseDir, SpeechReview.FileName);

        // Questions the bot asked back and is waiting on - see UnclearRequests.
        var unclear = new UnclearRequests();

        // The running mission's airfields, as names for the transcriber. Filled in the background
        // once the airfield service exists; empty until then, which only means fewer hints.
        var missionAirfields = Array.Empty<string>();

        if (config.SpeechMissionHints)
            Logger.Log("[Speech] Mission names are passed to the transcriber (SpeechMissionHints).");
        if (config.ConfirmUnclearRequests)
            Logger.Log("[Speech] Unclear requests are asked back, not guessed (ConfirmUnclearRequests).");

        // Tidy up before doing anything else, so a folder that filled up during the last session
        // is dealt with rather than added to.
        PruneOwnFiles(config);

        Logger.DebugEnabled = config.DebugLogging;
        if (config.DebugLogging)
            Logger.Log("Verbose debug logging is active (DebugLogging in config.json).");

        if (!config.LoggingEnabled)
        {
            // Still print this message while logging is active - after this, it's truly silent.
            Logger.Log("Logging is now being fully disabled (LoggingEnabled=false in config.json) - no further console/file output from here on.");
            Logger.Enabled = false;
        }

        string? eamPassword = string.IsNullOrWhiteSpace(config.ExternalAwacsPassword) ? null : config.ExternalAwacsPassword;

        var radioConfigs = config.GetEffectiveRadios();

        // Which features exist at all this run. Each radio can then narrow that further - one
        // frequency as the AWACS, another as the tower - but nothing can switch on what the
        // global settings turned off.
        var tacticalGloballyOn = config.DcsIntelEnabled && config.DcsGrpcEnabled;
        var airfieldGloballyOn = tacticalGloballyOn && config.DcsAirfieldEnabled;
        var friendlyGloballyOn = tacticalGloballyOn && config.DcsIntelFriendlyPositionEnabled;

        // Load the Vosk model once (it's often 40MB+) and share it across one lightweight
        // VoskRecognizer per radio, instead of loading the whole model from disk per radio.
        if (!string.IsNullOrWhiteSpace(config.VoskModelPath))
        {
            try
            {
                _voskModel = VoskHotwordDetector.LoadModel(config.VoskModelPath);
                Logger.Log($"Wake word detection active (Vosk, offline), {radioConfigs.Count} radio(s):");

                if (config.HotwordAudioFilter == HotwordAudioFilter.Average)
                    Logger.Log("NOTE: HotwordAudioFilter is \"Average\" - the old audio path, kept for comparison. " +
                               "\"LowPass\" recognizes noticeably better; see the manual's chapter on wake word accuracy.");

                if (config.HotwordAutoGain)
                    Logger.Log("[Hotword] Automatic gain is on - quiet pilots are amplified for detection. " +
                               "Watch for wake words firing on noise.");

                if (config.HotwordSecondLook)
                    Logger.Log("[Hotword] Missed calls get a second look" +
                               (HotwordSecondLook.IsSupported(config.VoskModelPath)
                                   ? "."
                                   : " for near misses only - listening for the wake word alone needs a small model."));
            }
            catch (VoskModelLoadException ex)
            {
                // A configured-but-unusable model is a stop condition, not something to work
                // around: falling back to the volume detector would leave a bot that looks like
                // it started normally and then answers every loud noise on the frequency.
                var hints = ex.Hints.ToList();
                hints.Add("To start without wake word detection anyway, clear VoskModelPath in config.json - " +
                          "the bot then reacts to loud audio instead of a spoken word (for testing only).");

                FailStartup($"the wake word model could not be loaded. {ex.Message}", hints, ExitCodeConfigurationError);
                return;
            }
        }
        else
        {
            Logger.Log("WARNING: VoskModelPath is not set in config.json - falling back to the volume placeholder (no real wake word) on every radio.");
            Logger.Log("Recommendation: set VoskModelPath (free, offline, no account needed - see README).");
        }

        // Who is on station and what they were last told. Outside the DCS-gRPC gate on purpose:
        // "say again" repeats whatever the bot said last, which includes a fixed phrase or a
        // Gemini reply on an installation with no DCS connection at all.
        var roster = new PilotRoster(config);
        if (config.DcsIntelCheckInGatesCalls)
            Logger.Log("[Roster] Unprompted calls are limited to pilots who have checked in " +
                       "(DcsIntelCheckInGatesCalls is true).");

        // Tactical replies from live mission data - only useful when DCS-gRPC is actually enabled.
        DcsIntelService? intel = null;
        ThreatCircleService? threatCircles = null;
        DcsAirfieldService? airfields = null;
        DcsMenuService? menus = null;

        if (config.DcsIntelEnabled && config.DcsGrpcEnabled)
        {
            intel = new DcsIntelService(config);

            // The hostile aircraft streamed instead of asked for - except where only the AWACS's
            // own sensors may be used, which the stream knows nothing about.
            if (config.DcsIntelLiveUnitStream &&
                !string.Equals(config.DcsIntelContactSource?.Trim(), "AwacsOnly", StringComparison.OrdinalIgnoreCase))
                intel.LivePicture = new LiveAirPicture(config);
            if (config.DcsIntelThreatCircleEnabled)
                threatCircles = new ThreatCircleService(config, intel);
            var source = string.IsNullOrWhiteSpace(config.DcsIntelAwacsUnitName)
                ? "mission data (god's eye)"
                : $"sensors of '{config.DcsIntelAwacsUnitName}' (falls back to mission data)";
            Logger.Log($"[Intel] Enabled - tactical requests are answered from {source} via DCS-gRPC at {config.DcsGrpcAddress}.");

            if (threatCircles != null)
                Logger.Log($"[ThreatCircle] Enabled - pilots can request a standing watch (default {config.DcsIntelThreatCircleDefaultRadiusNm:0} NM, " +
                           $"swept every {config.DcsIntelThreatCirclePollSeconds}s, expires after {config.DcsIntelThreatCircleDurationMinutes} min).");

            if (config.DcsAirfieldEnabled)
            {
                airfields = new DcsAirfieldService(config, intel);
                Logger.Log("[Airfield] Enabled - \"runway in use\" and ATIS answered from live weather. " +
                           "The runway headings need \"evalEnabled = true\" on the DCS-gRPC server; " +
                           "without it the weather still works and the runway is reported as unknown.");
            }

            // The airfield names for the transcriber. Every ten minutes, because a mission can be
            // changed under a running bot, and the list costs one small query.
            if (airfields != null && config.SpeechMissionHints)
            {
                var airfieldSource = airfields;
                _ = Task.Run(async () =>
                {
                    while (!stoppingToken.IsCancellationRequested)
                    {
                        try
                        {
                            var list = await airfieldSource.ListAirfieldsAsync(stoppingToken);
                            if (list.Count > 0)
                            {
                                missionAirfields = list
                                    .Select(a => string.IsNullOrWhiteSpace(a.DisplayName) ? a.Name : a.DisplayName)
                                    .Where(n => !string.IsNullOrWhiteSpace(n))
                                    .Distinct(StringComparer.OrdinalIgnoreCase)
                                    .ToArray();
                                Logger.Debug($"[Speech] {missionAirfields.Length} airfield name(s) from the mission passed to the transcriber.");
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            Logger.Debug($"[Speech] Airfield names not refreshed: {ex.Message}");
                        }

                        try { await Task.Delay(TimeSpan.FromMinutes(10), stoppingToken); }
                        catch (OperationCanceledException) { break; }
                    }
                }, stoppingToken);
            }

            if (config.F10MenuEnabled)
            {
                menus = new DcsMenuService(config);
                Logger.Log($"[Menu] Enabled - the bot's calls also appear under F10 > \"{menus.RootName}\", " +
                           $"refreshed every {Math.Max(5, config.F10MenuRefreshSeconds)}s, " +
                           $"up to {Math.Max(1, config.F10MenuMaxGroups)} flight(s), " +
                           $"replies sent as {config.F10ReplyMode}. Nothing is installed on any pilot's machine.");
            }
        }
        else if (config.F10MenuEnabled)
        {
            Logger.Log("[Menu] F10MenuEnabled is true, but DcsGrpcEnabled is false - the menu is built over " +
                       "DCS-gRPC, so it cannot appear. Switch on DcsGrpcEnabled or switch this off.");
        }
        else if (config.DcsIntelEnabled)
        {
            Logger.Log("[Intel] DcsIntelEnabled is true, but DcsGrpcEnabled is false - tactical requests will be handled by phrases/Gemini as before.");
        }

        if (config.AckEnabled)
            Logger.Log($"[Ack] Enabled - if a reply takes longer than {config.AckAfterSeconds:0.#}s (measured from the wake word), " +
                       $"the bot sends: \"{config.AckMessage}\"");

        if (config.RestrictToOwnCoalition)
            Logger.Log($"[Coalition Check] Enabled - the bot will ignore requests from the opposing coalition (bot coalition: {CoalitionLabel(config.Coalition)}).");

        // One RadioSession per configured radio, keyed by the frequency rounded to the nearest
        // Hz (to avoid floating-point equality issues when matching against frequencies parsed
        // back off the wire). Wake word and voice are the radio's own, else the towers', else the
        // global ones (RadioIdentity) - so different radios can respond to different wake words
        // (e.g. "Overlord" on AWACS, "Texaco" on the tanker frequency, "ATC" on the towers).
        var sessions = new Dictionary<long, RadioSession>();

        // Shared across all radios: how long to wait for more audio before ending a recording via
        // timeout. (How much audio is kept before a hotword detection is each radio's listener's.)
        var noAudioTimeout = TimeSpan.FromMilliseconds(config.SilenceFramesToStopRecording * 20);
        var checkedWakeWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var radioConfig in radioConfigs)
        {
            var effectiveKeyword = RadioIdentity.WakeWord(radioConfig, config);
            var effectiveCallsign = string.IsNullOrWhiteSpace(radioConfig.Callsign) ? config.BotCallsign : radioConfig.Callsign;
            var effectiveVoice = RadioIdentity.Voice(radioConfig, config);

            // Variants follow the wake word, not the radio: a radio with its own Keyword starts
            // from an empty variant list rather than inheriting another word's spellings.
            var acceptedPhrases = RadioIdentity.WakeWords(radioConfig, config);

            // One per pilot talking at the same time on this radio - see RadioListener.
            IHotwordDetector NewDetector() => _voskModel != null
                ? new VoskHotwordDetector(_voskModel, effectiveKeyword, config.HotwordAudioFilter,
                    config.HotwordAutoGain, acceptedPhrases.Skip(1))
                : new EnergyThresholdPlaceholderDetector(config.HotwordEnergyThreshold, config.HotwordConsecutiveFramesNeeded);

            if (_voskModel != null)
                Logger.Log($"  {radioConfig.FrequencyHz / 1_000_000:0.000} MHz ({radioConfig.Modulation}): wake word \"{effectiveKeyword}\"" +
                           // Spelled out because an accepted variant is the one thing that can make
                           // a radio react to something that isn't its wake word.
                           (acceptedPhrases.Count > 1
                               ? $" (also: {string.Join(", ", acceptedPhrases.Skip(1).Select(p => $"\"{p}\""))})"
                               : "") + ", " +
                           $"callsign \"{effectiveCallsign}\", answers: {radioConfig.DescribeRole(tacticalGloballyOn, airfieldGloballyOn, friendlyGloballyOn)}" +
                           // Named here because a wrong voice name is otherwise invisible: the
                           // transmission simply doesn't arrive, and nothing says why.
                           (string.IsNullOrWhiteSpace(effectiveVoice) ? "" : $", voice \"{effectiveVoice}\"") +
                           (radioConfig.AnswerWithoutWakeWord ? ", the transmit key is enough" : ""));

            // A wake word the model has no word for can never fire, however clearly it is spoken.
            // Once per word, not per radio: a map's towers all share one.
            if (_voskModel != null && checkedWakeWords.Add(string.Join("|", acceptedPhrases)))
                ReportWakeWordVocabulary(effectiveKeyword, acceptedPhrases);

            var key = (long)Math.Round(radioConfig.FrequencyHz);
            sessions[key] = new RadioSession
            {
                FrequencyHz = radioConfig.FrequencyHz,
                Modulation = radioConfig.Modulation,
                Callsign = effectiveCallsign,
                Voice = effectiveVoice,
                WakeWord = effectiveKeyword,
                WakeWords = acceptedPhrases,
                AnswersWithoutWakeWord = radioConfig.AnswerWithoutWakeWord,
                SecondLook = _voskModel != null && config.HotwordSecondLook
                    ? HotwordSecondLook.Create(_voskModel, config.VoskModelPath, acceptedPhrases, config.HotwordAudioFilter, config.HotwordAutoGain)
                    : null,
                AnswersTactical = RadioConfig.Answers(radioConfig.AnswerTacticalRequests, tacticalGloballyOn),
                AnswersAirfield = RadioConfig.Answers(radioConfig.AnswerAirfieldRequests, airfieldGloballyOn),
                AnswersFriendlyPosition = RadioConfig.Answers(radioConfig.AnswerFriendlyPositionRequests, friendlyGloballyOn),
                Listener = new RadioListener(NewDetector, config.PreRollSeconds, config.SilenceFramesToStopRecording, noAudioTimeout),
            };
        }

        // The voice that reads a menu click back as the pilot. Resolved once, here, rather than
        // per click: listing the voices starts DCS-SR-ExternalAudio.exe and waits for it, which
        // is fine at startup and not fine in the middle of answering a call.
        //
        // Only when there is a menu to click and a read-back to make - an installation with
        // neither must not pay for a subprocess it has no use for.
        if (config.F10MenuEnabled && config.DcsGrpcEnabled && config.F10EchoEnabled)
        {
            var voices = await TtsVoices.ListAsync(config.ExternalAudioExePath);

            if (!voices.Ok)
            {
                Logger.Log($"[Menu] Could not list the installed voices ({voices.Error}) - the pilot read-back " +
                           "is off until that works. The answers themselves are unaffected.");
            }
            else
            {
                foreach (var session in sessions.Values)
                {
                    session.EchoVoice = PilotEcho.PickVoice(voices.Voices, session.Voice, config.F10EchoVoice);

                    if (session.EchoVoice == null)
                        Logger.Log(PilotEcho.NoVoiceHint(session.Voice));
                    else
                        Logger.Log($"[Menu] {session.FrequencyHz / 1_000_000:0.000} MHz: a menu click is read back " +
                                   $"as the pilot in \"{session.EchoVoice}\", then answered in " +
                                   $"\"{(string.IsNullOrWhiteSpace(session.Voice) ? "the engine's default" : session.Voice)}\".");
                }
            }
        }

        // Who can serve what, for handing a pilot off to the right frequency when they call the
        // wrong one. Built once: the radio set doesn't change while the bot runs.
        var radioRoles = sessions.Values
            .Select(r => (r.FrequencyHz, r.Callsign, Tactical: r.AnswersTactical, Airfield: r.AnswersAirfield,
                          FriendlyPosition: r.AnswersFriendlyPosition))
            .ToList();

        // Which engine turns a transmission into text. Gemini is the default and the only one
        // built in; selecting Whisper is checked here rather than failing later, because the
        // failure would otherwise be a bot that connects, listens, and answers nothing.
        var whisperSelected = string.Equals(config.SpeechEngine?.Trim(), "Whisper", StringComparison.OrdinalIgnoreCase);

        WhisperClient? whisper = null;

        if (whisperSelected)
        {
            // Checked before the native library ever sees the path: a bad model reported here is a
            // sentence naming the file, reported there it is "invalid model data" from inside a
            // native call, or nothing at all.
            var model = WhisperModelCheck.Check(config.WhisperModelPath);
            Logger.Log($"[Speech] Engine: Whisper (local). {WhisperModelCheck.Describe(model)}");

            foreach (var hint in model.Hints)
                Logger.Log($"[Speech]   {hint}");

            // Deliberately a refusal, not a silent fall back to Gemini. Somebody who selected
            // Whisper did so for a reason - no API key, no traffic to Google, or no internet at
            // all - and quietly using the other engine would defeat every one of those.
            if (!model.IsUsable)
                throw new InvalidOperationException(
                    $"SpeechEngine is \"Whisper\", but the model is not usable: {model.Message} " +
                    "Fix WhisperModelPath, or set SpeechEngine back to \"Gemini\".");

            whisper = new WhisperClient(model.ResolvedPath!, config.WhisperLanguage);

            Logger.Log("[Speech] Transcription stays on this machine. Freely worded replies are off with " +
                       "this engine - mission data, the radio check, phrases.json and FallbackResponse " +
                       "answer everything.");
        }
        else
        {
            Logger.Log("[Speech] Engine: Gemini (transcription and reply in one call).");

            if (string.IsNullOrWhiteSpace(config.GeminiApiKey))
            {
                Logger.Log("WARNING: GeminiApiKey is empty in config.json - transcription/reply will not work.");
                Logger.Log("Create a key at https://aistudio.google.com/apikey and enter it in config.json.");
            }
        }

        // Stated at every start, under both engines. "We run this offline" is a promise somebody
        // makes to their squadron, and it is kept or broken by four unrelated settings - switching
        // the engine is only the most obvious one. A list of what reaches the internet can be
        // checked; a claim that nothing does has to be trusted.
        Logger.Log($"[Privacy] {NetworkUse.Summarise(config)}");

        foreach (var reach in NetworkUse.Describe(config))
            Logger.Log($"[Privacy]   {reach.Component}: {reach.Detail}");

        var gemini = new GeminiClient(
            config.GeminiApiKey,
            config.GeminiModel,
            fallbackModel: config.GeminiFallbackModel,
            maxRetries: config.GeminiMaxRetries,
            retryDelayMs: config.GeminiRetryDelayMs);

        // One pilot must not be able to spend the whole Gemini quota and hold the frequency by
        // themselves - see RateLimiter for what that failure looks like from the outside.
        var rateLimiter = new RateLimiter(config.RateLimitMaxRequests, config.RateLimitWindowSeconds);
        if (rateLimiter.Enabled)
            Logger.Log($"Rate limit active: {config.RateLimitMaxRequests} request(s) per pilot " +
                       $"every {config.RateLimitWindowSeconds:0} seconds.");
        else
            Logger.Log("Rate limit disabled (RateLimitMaxRequests is 0) - one pilot can use the whole Gemini quota.");

        // Piper, for voices named "piper:...". Checked once, here, for every such voice the radios,
        // the global setting and the pilot read-back use: a missing download is a line at startup,
        // not a surprise on the first call - which would still be answered, in the default voice.
        var piper = PiperSetup.From(config, AppContext.BaseDirectory);
        PiperRunner.CleanTemp(piper, DateTime.UtcNow);
        foreach (var piperVoice in PiperVoices.UsedBy(config))
        {
            var problem = piper.Problem(piperVoice);
            Logger.Log(problem == null
                ? $"[Piper] {piperVoice} ready ({piper.Folder}, pace {PiperVoices.LengthScaleArgument(config.PiperLengthScale)})."
                : $"[Piper] WARNING: {problem} Until then that voice is replaced by ExternalAudio's default.");
        }

        var audioSender = new ExternalAudioSender(
            config.ExternalAudioExePath,
            config.SrsHost,
            config.SrsPort,
            coalition: config.Coalition,
            name: config.ClientName,
            voiceName: config.VoiceName,
            extraArgs: config.ExternalAudioExtraArgs,
            piper: piper);

        _srs = new SrsConnection(
            config.SrsHost,
            config.SrsPort,
            config.ClientName,
            radioConfigs,
            eamPassword);
        var srs = _srs;

        // Transmits one piece of text on a radio, serialized per radio and with the bot's own
        // voice kept out of its ears for the whole transmission (see RadioListener.IsPilot). Used for both the real reply and the standby acknowledgement.
        // voiceOverride is for the one transmission that is not the controller speaking: the
        // pilot read-back after a menu click. Everything else passes null and keeps the radio's
        // own voice, so the decision about which voice belongs to which radio stays in one place.
        async Task TransmitAsync(RadioSession session, string spokenText, CancellationToken token = default,
            string? voiceOverride = null)
        {
            await session.TransmitLock.WaitAsync(token);
            session.TransmittingSince = DateTime.UtcNow;
            try
            {
                // Runs entirely through the official DCS-SR-ExternalAudio.exe - no need for our
                // own Opus encoding/UDP sending, which makes it protocol-safe.
                // The voice travels with the radio, not with the bot: on a mission with an AWACS,
                // a tanker and a tower configured, each answers in its own voice.
                // Whatever the text is, no callsign in it is read as "one to one".
                await audioSender.SendTextAsync(PilotNames.InSpeech(spokenText), session.FrequencyHz, session.Modulation,
                    string.IsNullOrWhiteSpace(voiceOverride) ? session.Voice : voiceOverride);

                // Small safety margin in case the transmission trails off slightly before it
                // arrives back at the bot itself as incoming audio.
                await Task.Delay(500, CancellationToken.None);
            }
            finally
            {
                session.TransmittingSince = null;
                session.TransmitLock.Release();
            }
        }

        // Cancels this radio's pending acknowledgement (reply is ready, or the request was
        // dropped). When "expected" is given, only that exact acknowledgement is cancelled: if
        // the pilot already fired off a SECOND request while the first one was still being
        // processed, finishing the first request must not silently cancel the second one's
        // acknowledgement.
        void CancelPendingAck(RadioSession session, CancellationTokenSource? expected = null)
        {
            CancellationTokenSource? cts;
            if (expected == null)
            {
                cts = Interlocked.Exchange(ref session.PendingAckCts, null);
            }
            else
            {
                cts = Interlocked.CompareExchange(ref session.PendingAckCts, null, expected) == expected ? expected : null;
            }

            if (cts == null) return;
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
            cts.Dispose();
        }

        // Stands for "this request has no acknowledgement pending".
        var noAck = new CancellationTokenSource();

        // Starts the "message received, standby" timer for a freshly detected request. Fires only
        // if the request is still being worked on when AckAfterSeconds (counted from the wake word
        // detection) have passed, and never while the pilot is still transmitting.
        void ScheduleAck(RadioSession session, string speakerId, string pilotCallsign)
        {
            CancelPendingAck(session);

            var cts = new CancellationTokenSource();
            session.PendingAckSpeaker = speakerId;
            session.PendingAckCts = cts;
            var token = cts.Token;
            var freqLabel = $"{session.FrequencyHz / 1_000_000:0.000} MHz";

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(0.1, config.AckAfterSeconds)), token);

                    // Don't step on the pilot's own transmission: if they're still talking when
                    // the timer expires, wait until their recording has actually been finalized.
                    while (session.IsRecording)
                        await Task.Delay(100, token);

                    token.ThrowIfCancellationRequested();

                    var ackText = BuildAckText(config.AckMessage, pilotCallsign, session.Callsign);
                    if (string.IsNullOrWhiteSpace(ackText))
                        return;

                    Logger.Log($"[Ack] {freqLabel}: reply still being worked on - sending \"{ackText}\"");
                    await TransmitAsync(session, ForSpeech(ackText), token);
                }
                catch (OperationCanceledException)
                {
                    // Normal case: the real reply was ready before the acknowledgement was due.
                }
                catch (Exception ex)
                {
                    // An acknowledgement is a nice-to-have - never let it take down the request
                    // it belongs to, the real reply is still on its way.
                    Logger.Log($"[Ack] {freqLabel}: could not send the acknowledgement: {ex.Message}");
                }
            }, stoppingToken);
        }

        async Task FinalizeRecordingAsync(RadioSession session, ListenEvent recording)
        {
            var audio = recording.Audio;
            var senderRawName = recording.SpeakerName;
            var senderName = ParseCallsign(senderRawName, config.PlayerNameCallsignSeparator);
            var senderCoalition = recording.Coalition;

            // No wake word was heard for certain - the transmit key is enough on this radio, or a
            // second look suspects one. Whether it is for the bot at all only shows in the transcript.
            var withoutWakeWord = recording.Kind == ListenEventKind.Missed;

            // The acknowledgement belonging to THIS request - captured up front so a later
            // request's acknowledgement can never be cancelled by this one finishing. None of its
            // own (somebody else called meanwhile, or none is configured) must not mean "any".
            var ackCts = !withoutWakeWord && session.PendingAckSpeaker == recording.SpeakerId ? session.PendingAckCts ?? noAck : noAck;

            var freqLabel = $"{session.FrequencyHz / 1_000_000:0.000} MHz";

            // The counterpart to the "missed" recordings: together the two make up a corpus of real
            // traffic that --test-hotword can be measured against.
            if (config.SaveRecordings && !withoutWakeWord)
                SaveRecording(audio, "hit", session.FrequencyHz, senderRawName);

            // Coalition security check happens BEFORE transcribing (not just before replying) -
            // this both matches realistic radio discipline (no engagement with the opposing
            // coalition at all) and avoids spending a Gemini call on a transmission we're going
            // to ignore anyway. Coalition 0 (Spectator/unknown) is never restricted.
            if (config.RestrictToOwnCoalition && senderCoalition != 0 && senderCoalition != config.Coalition)
            {
                // No reply at all means no acknowledgement either - otherwise the bot would
                // answer the opposing coalition with "standby" and then stay silent forever.
                CancelPendingAck(session, ackCts);
                Logger.Log($"[Coalition Check] {freqLabel}: ignoring transmission from {CoalitionLabel(senderCoalition)} " +
                           $"coalition (bot is {CoalitionLabel(config.Coalition)}) - no reply sent.");
                return;
            }

            // Counts the request and says what to do about one too many: true = not answered.
            async Task<bool> OverRateLimitAsync()
            {
                var verdict = rateLimiter.Check(senderRawName, DateTime.UtcNow);
                if (verdict != RateLimiter.Verdict.Allow)
                {
                    CancelPendingAck(session, ackCts);

                    var retryAfter = rateLimiter.RetryAfter(senderRawName, DateTime.UtcNow);

                    if (verdict == RateLimiter.Verdict.RejectAndSay)
                    {
                        var limitReply = RateLimiter.BuildReply(config.RateLimitReply, senderName, retryAfter);

                        Logger.Log($"[Rate limit] {freqLabel}: \"{senderRawName}\" is over " +
                                   $"{config.RateLimitMaxRequests} request(s) per {config.RateLimitWindowSeconds:0}s - " +
                                   $"told to stand by for {retryAfter.TotalSeconds:0}s. " +
                                   $"({rateLimiter.TrackedPilots} pilot(s) tracked.)");

                        if (!string.IsNullOrWhiteSpace(limitReply))
                            await TransmitAsync(session, limitReply);
                    }
                    else
                    {
                        // Already told. Saying it again would occupy exactly the frequency this is
                        // protecting, so the transmission is dropped - but it is still logged, because
                        // otherwise a pilot complaining about being ignored leaves no trace.
                        Logger.Log($"[Rate limit] {freqLabel}: \"{senderRawName}\" still over the limit " +
                                   $"({retryAfter.TotalSeconds:0}s remaining) - transmission ignored, already advised.");
                    }

                    return true;
                }

                return false;
            }

            // Checked here for the same reason the coalition check is: before the Gemini call, which
            // is what costs money, and before the reply, which is what occupies the frequency. The
            // pilot's name is known by now, which is what the limit is per. Without the wake word it
            // is not known yet whether there is a request to count: "you are over the limit" to
            // somebody talking to his wingman would be absurd, so there it comes after the transcript.
            if (!withoutWakeWord && await OverRateLimitAsync()) return;

            try
            {
                Logger.Log($"[Recording finished] {freqLabel}: {audio.Length} bytes of PCM, transcribing...");

                var coalitionLabel = senderCoalition is 1 or 2 ? CoalitionLabel(senderCoalition) : null;
                // Two engines, two shapes. Gemini answers transcript and reply in one call, which
                // is what halves its quota use and is worth keeping. Whisper transcribes and
                // nothing more, so there is no free reply to fall back on - which the chain below
                // handles the same way it handles RestrictToKnownPhrases.
                string text;
                string? geminiReply;

                // What Gemini made of it beyond the words - sure or not, and what was meant. Null
                // with Whisper, which says neither, so nothing is ever asked back there.
                Hearing? hearing = null;

                // The names the transcriber should expect right now: the bot's callsigns, the
                // pilot talking, the others on SRS, the vocabulary file, the mission's airfields.
                // Never a request phrase. Off, it is the vocabulary file alone, as it always was.
                var ownCallsigns = new[] { session.Callsign, config.BotCallsign }
                    .Concat((config.Radios ?? new List<RadioConfig>()).Select(r => r.Callsign))
                    .ToList();
                var pilotCallsigns = new[] { senderName }
                    .Concat(srs.ClientNames().Select(n => PilotNames.DisplayCallsign(n, config.PlayerNameCallsignSeparator)))
                    .ToList();

                // The list is short, and a map's worth of towers would leave no room for the pilots and
                // the vocabulary. The tower being called is in it; the others are airfield names anyway.
                var hintCallsigns = new[] { session.WakeWord, session.Callsign, config.BotCallsign }
                    .Concat((config.Radios ?? new List<RadioConfig>()).Where(r => !RadioIdentity.IsTower(r)).Select(r => r.Callsign));

                IReadOnlyList<string> hints = config.SpeechMissionHints
                    ? SpeechHints.Build(vocabulary, hintCallsigns, pilotCallsigns, missionAirfields, requestTriggers)
                    : vocabulary;

                if (whisper != null)
                {
                    text = await whisper.TranscribeAsync(audio, SpeechHints.WhisperPrompt(hints), stoppingToken);
                    geminiReply = null;
                }
                else
                {
                    hearing = await gemini.TranscribeAndReplyAsync(audio, hints, coalitionLabel);
                    text = hearing.Transcript;
                    geminiReply = hearing.Reply.Length == 0 && text.Length > 0 ? "Understood." : hearing.Reply;
                }

                Logger.Log($"[STT] \"{text}\"");
                if (hearing != null && (hearing.Certain == false ||
                                        (hearing.Meant != null && !string.Equals(hearing.Meant, text, StringComparison.OrdinalIgnoreCase))))
                    Logger.Log($"[STT] {(hearing.Certain == false ? "not sure of every word" : "sure")}" +
                               (hearing.Meant != null ? $", most likely meant \"{hearing.Meant}\" ({hearing.Call ?? "no request"})" : "") + ".");

                // "<pilot>, this is <callsign>... <body>", spelled for the voice. For the
                // questions below, which leave before the reply chain further down is reached.
                string SpokenToPilot(string body) => string.IsNullOrWhiteSpace(senderName)
                    ? $"This is {ForSpeech(session.Callsign)}... {body}"
                    : $"{ForSpeech(senderName)}, this is {ForSpeech(session.Callsign)}... {body}";

                // Tactical requests (bogey dope / picture / threat) are answered from live mission
                // data and take priority over everything else: a fixed phrase or a Gemini reply
                // would invent an answer, while this one is actually true for the running mission.
                // Nothing intelligible came back. Everything below this point would be guessing:
                // the tactical classifier would match whatever the transcriber invented, and a
                // fixed phrase or a Gemini reply would answer a request nobody made. Ask for a
                // repeat instead, which is what a real controller does.
                if (string.IsNullOrWhiteSpace(text))
                {
                    if (withoutWakeWord)
                    {
                        Logger.Debug($"[Radio] {freqLabel}: nothing intelligible and no wake word - not answered.");
                        return;
                    }

                    var sayAgain = string.IsNullOrWhiteSpace(geminiReply) ? config.UnintelligibleReply : geminiReply;
                    Logger.Log($"[STT] {freqLabel}: nothing intelligible in the transmission - asking for a repeat.");

                    var spokenSayAgain = string.IsNullOrWhiteSpace(senderName)
                        ? $"This is {ForSpeech(session.Callsign)}... {sayAgain}"
                        : $"{ForSpeech(senderName)}, this is {ForSpeech(session.Callsign)}... {sayAgain}";

                    Remember(senderRawName, session.FrequencyHz, "",
                        TransmissionOutcome.Unintelligible, null);

                    CancelPendingAck(session, ackCts);
                    await TransmitAsync(session, spokenSayAgain);
                    return;
                }

                // ----- Correcting the transcript (TranscriptFixer) -----------------------------

                // What the transcriber wrote, kept for the list of misses: a correction is made
                // from what was actually heard, not from what an earlier correction made of it.
                var rawTranscript = text;

                var corrected = TranscriptFixer.Apply(text, config.CorrectTranscripts, corrections,
                    ownCallsigns.Concat(pilotCallsigns), protectedPhrases);
                if (corrected.Changed)
                {
                    Logger.Log($"[Correct] {freqLabel}: \"{corrected.Text}\" ({corrected.Describe()}).");
                    text = corrected.Text;
                }

                // Gemini's "meant" is held to the same spelling, so a question about it and the
                // request carried out on "affirm" read the way everything else does.
                if (hearing?.Meant != null)
                    hearing = hearing with
                    {
                        Meant = TranscriptFixer.Apply(hearing.Meant, config.CorrectTranscripts, corrections,
                            ownCallsigns.Concat(pilotCallsigns), protectedPhrases).Text
                    };

                // ----- Asking back instead of guessing (UnclearRequests) -----------------------

                // The request this radio would carry out for these words, named the way the
                // question names it - or null when the words ask for nothing this radio answers.
                // Only the requests answered from mission data: nothing about a radio check or a
                // fixed phrase is worth a second transmission to confirm.
                string? RequestNameFor(string words)
                {
                    if (intel != null)
                    {
                        var kind = intel.Classify(words);
                        var serves = kind switch
                        {
                            IntelRequestKind.None => false,
                            IntelRequestKind.FriendlyPosition => session.AnswersFriendlyPosition,
                            _ => session.AnswersTactical
                        };
                        if (serves) return RequestNames.Question(kind);
                    }

                    if (airfields != null && session.AnswersAirfield)
                    {
                        var kind = airfields.Classify(words);
                        if (kind != AirfieldRequestKind.None) return RequestNames.Question(kind);
                    }

                    return null;
                }

                var askedAt = DateTime.UtcNow;
                var confirmedNow = false;

                // An open question to this pilot on this radio: is this the answer?
                var openQuestion = unclear.Take(senderRawName, session.FrequencyHz, askedAt);
                if (openQuestion != null)
                {
                    // A new request is a new request, even with "correct" somewhere in it.
                    var answer = RequestNameFor(text) != null
                        ? ConfirmAnswer.Other
                        : UnclearRequests.Classify(text, config.ConfirmAffirmTriggers, config.ConfirmNegativeTriggers);

                    if (answer == ConfirmAnswer.Affirm)
                    {
                        Logger.Log($"[Confirm] {freqLabel}: \"{senderRawName}\" confirmed {openQuestion.CallName} - " +
                                   $"carrying out \"{openQuestion.Text}\".");
                        text = openQuestion.Text;
                        confirmedNow = true;
                    }
                    else if (answer == ConfirmAnswer.Negative)
                    {
                        Logger.Log($"[Confirm] {freqLabel}: \"{senderRawName}\" did not mean {openQuestion.CallName} - disregarded.");
                        Remember(senderRawName, session.FrequencyHz, text, TransmissionOutcome.Phrase, null);
                        roster.Remember(senderRawName, config.ConfirmDisregardReply);
                        CancelPendingAck(session, ackCts);
                        await TransmitAsync(session, SpokenToPilot(config.ConfirmDisregardReply));
                        return;
                    }
                    else if (roster.Classify(text, out _) == RosterRequestKind.SayAgain)
                    {
                        // "Say again" repeats the question below, so the question stays open.
                        unclear.Ask(senderRawName, session.FrequencyHz, openQuestion.Text, openQuestion.CallName, askedAt);
                    }
                    else
                    {
                        Logger.Debug($"[Confirm] {freqLabel}: no answer to the question about {openQuestion.CallName} - " +
                                     "dropped, handling the transmission as a new one.");
                    }
                }

                // No wake word for certain: was this for the bot? Asked after the open question above,
                // which "affirm" alone answers.
                if (withoutWakeWord && !confirmedNow)
                {
                    var why = KeyedRequest.Reason(text, session.WakeWords.Append(session.Callsign),
                        RequestNameFor(text),
                        config.ConfirmUnclearRequests && hearing?.Meant != null ? RequestNameFor(hearing.Meant) : null,
                        isPhrase: RadioCheck.Matches(config, text) || PhraseBook.TryMatch(text, phrases) != null ||
                                  roster.Classify(text, out _) is var asked && asked != RosterRequestKind.None &&
                                  (asked == RosterRequestKind.SayAgain || session.AnswersTactical));

                    if (why == null)
                    {
                        Logger.Log($"[Radio] {freqLabel}: no request from \"{senderRawName}\" and no callsign - not answered.");
                        return;
                    }

                    Logger.Log($"[Radio] {freqLabel}: answering \"{senderRawName}\" without the wake word ({why}).");
                    if (await OverRateLimitAsync()) return;
                }

                // Gemini was not sure of a request it heard, or heard no request but thinks one
                // was meant. Either way the bot asks, and carries nothing out until "affirm".
                if (!confirmedNow && hearing != null)
                {
                    var heardName = RequestNameFor(text);
                    var meantName = hearing.Meant != null && !string.Equals(hearing.Meant, text, StringComparison.OrdinalIgnoreCase)
                        ? RequestNameFor(hearing.Meant)
                        : null;

                    var action = UnclearRequests.Decide(config.ConfirmUnclearRequests, hearing.Certain, heardName != null, meantName != null);
                    if (action != UnclearAction.Proceed)
                    {
                        var askText = action == UnclearAction.AskAboutHeard ? text : hearing.Meant!;
                        var askName = action == UnclearAction.AskAboutHeard ? heardName! : meantName!;
                        var question = UnclearRequests.Question(config.ConfirmUnclearReply, askName);

                        unclear.Ask(senderRawName, session.FrequencyHz, askText, askName, askedAt);
                        Logger.Log($"[Confirm] {freqLabel}: " +
                                   (action == UnclearAction.AskAboutHeard
                                       ? $"not sure of \"{text}\""
                                       : $"no request in \"{text}\", but \"{hearing.Meant}\" was likely meant") +
                                   $" - asking whether {askName} was meant (answer within {UnclearRequests.AnswerWindow.TotalSeconds:0}s).");

                        Remember(senderRawName, session.FrequencyHz, rawTranscript, TransmissionOutcome.Unmatched, null);
                        roster.Remember(senderRawName, question);
                        CancelPendingAck(session, ackCts);
                        await TransmitAsync(session, SpokenToPilot(question));
                        return;
                    }
                }

                string? intelReply = null;

                // "Overlord, radio check." Answered on every radio regardless of its role - a
                // tower, an AWACS and a tanker all answer a radio check, and refusing one because
                // this frequency is "only for airfield requests" would be absurd. So this sits
                // above the role gating rather than inside it.
                //
                // An entry in phrases.json wins, though: somebody who wrote their own radio-check
                // text there meant it, and an upgrade must not silently start answering something
                // else. New installations no longer get that entry by default.
                if (RadioCheck.Matches(config, text) && PhraseBook.TryMatch(text, phrases) == null)
                {
                    var scope = intel != null
                        ? await intel.LookUpScopeStateAsync(senderRawName, text, senderCoalition)
                        : RadioCheck.ScopeState.Unknown;

                    intelReply = RadioCheck.Reply(config, scope);
                    Logger.Log($"[RadioCheck] {freqLabel}: triggered by \"{RadioCheck.MatchedTrigger(config, text)}\", " +
                               $"answered (scope: {scope}).");
                }

                // "Say again", and coming on or off station. None of these three touch DCS, which
                // is why they are answered here rather than through the intel service: a pilot
                // asking for a repeat most often does so when something else is already broken.
                //
                // "Say again" is answered on any radio - it only repeats what this pilot was last
                // told, whoever told them. Checking in and out gate the bot's unprompted calls,
                // which are a tactical service, so they stay on a radio that provides one.
                //
                // An entry in phrases.json wins, exactly as it does for the radio check: an
                // installation that already has "say again" or "check in" in there was answering
                // those before the bot could do it properly, and an upgrade must not silently
                // start saying something else. New installations no longer get those entries.
                var rememberThisReply = true;
                if (intelReply == null && PhraseBook.TryMatch(text, phrases) == null)
                {
                    var rosterKind = roster.Classify(text, out var rosterTrigger);

                    // "Say again taxi" is the airfield's own repeat, of the taxi instruction - not
                    // of whatever this pilot was told last, which may be a picture since.
                    if (rosterKind == RosterRequestKind.SayAgain && airfields != null && session.AnswersAirfield &&
                        airfields.Classify(text) == AirfieldRequestKind.SayAgainTaxi)
                        rosterKind = RosterRequestKind.None;

                    if (rosterKind == RosterRequestKind.SayAgain)
                    {
                        intelReply = roster.SayAgain(senderRawName);

                        // The repeat must not become the thing that gets repeated: a pilot who
                        // asks twice would otherwise be told "negative, nothing to repeat" the
                        // second time, having just been given a perfectly good answer.
                        rememberThisReply = false;
                        Interlocked.Increment(ref _sayAgainCount);

                        Logger.Log($"[Roster] {freqLabel}: say again, triggered by \"{rosterTrigger}\" - " +
                                   (roster.LastReply(senderRawName) == null
                                       ? "nothing on file for this pilot."
                                       : "last reply repeated."));
                    }
                    else if (rosterKind != RosterRequestKind.None && session.AnswersTactical)
                    {
                        intelReply = rosterKind == RosterRequestKind.CheckIn
                            ? roster.CheckIn(senderRawName)
                            : roster.CheckOut(senderRawName);

                        // Going off station stops the unprompted calls outright rather than
                        // leaving a watch sweeping for an aircraft whose pilot has said goodbye.
                        // Done here and not inside the roster, which knows nothing about circles.
                        if (rosterKind == RosterRequestKind.CheckOut && threatCircles != null)
                        {
                            threatCircles.Cancel(senderRawName, session.FrequencyHz);
                            Logger.Debug($"[Roster] Any threat circle for \"{senderRawName}\" on this radio was dropped as well.");
                        }

                        Logger.Log($"[Roster] {freqLabel}: {rosterKind}, triggered by \"{rosterTrigger}\" " +
                                   $"({roster.Count} pilot(s) on file).");
                    }
                }

                if (intelReply == null && intel != null)
                {
                    var kind = intel.Classify(text, out var matchedTrigger);

                    // Which role this radio needs depends on what was asked. "Where is Springfield
                    // 2-1" is answered by the friendly-position role, everything else here by the
                    // tactical one - a squadron frequency may well have the first and not the second.
                    var radioServesIt = kind switch
                    {
                        IntelRequestKind.None => false,
                        IntelRequestKind.FriendlyPosition => session.AnswersFriendlyPosition,
                        _ => session.AnswersTactical
                    };

                    if (!radioServesIt) kind = IntelRequestKind.None;

                    if (kind is IntelRequestKind.ThreatCircleStart or IntelRequestKind.ThreatCircleCancel && threatCircles != null)
                    {
                        // Standing watch rather than a one-off answer: the reply here is just the
                        // confirmation, the actual warnings arrive later from the sweep loop.
                        intelReply = kind == IntelRequestKind.ThreatCircleStart
                            ? await threatCircles.StartAsync(senderRawName, senderName, session.FrequencyHz, senderCoalition, text)
                            : threatCircles.Cancel(senderRawName, session.FrequencyHz);

                        // Asking for a standing watch is a pilot putting themselves on station.
                        // Without this, a server with the check-in gate on would accept the
                        // request and then never make the warning it exists to make.
                        if (kind == IntelRequestKind.ThreatCircleStart)
                            roster.MarkOnStation(senderRawName);

                        Logger.Log($"[Intel] {freqLabel}: {kind} handled, triggered by \"{matchedTrigger}\" " +
                                   $"({threatCircles.ActiveCount} threat circle(s) active).");
                    }
                    else if (kind != IntelRequestKind.None)
                    {
                        var intelResult = await intel.AnswerAsync(kind, text, senderRawName, senderCoalition);
                        if (intelResult.Handled)
                        {
                            // "Bogey dope. Bogey, BRAA ..." - the pilot hears what was understood.
                            intelReply = RequestNames.WithReadBack(config.ReadBackRequests, RequestNames.ReadBack(kind), intelResult.Reply);
                            // The trigger that fired is logged on purpose: when the bot answers
                            // the wrong request, this line plus the [STT] line above it are the
                            // whole diagnosis.
                            Logger.Log($"[Intel] {freqLabel}: {kind} request, triggered by \"{matchedTrigger}\", " +
                                       $"answered from mission data ({intelResult.Detail}).");
                        }
                    }
                }

                // Airfield conditions, same principle: real weather and the runway the wind
                // actually favours, rather than something a language model made up. Checked after
                // the tactical requests, because a call naming both is more likely about threats.
                if (intelReply == null && airfields != null && session.AnswersAirfield)
                {
                    var airfieldKind = airfields.Classify(text, out var airfieldTrigger);
                    if (airfieldKind != AirfieldRequestKind.None)
                    {
                        var airfieldResult = await airfields.AnswerAsync(airfieldKind, text, senderRawName, senderCoalition);
                        if (airfieldResult.Handled)
                        {
                            intelReply = RequestNames.WithReadBack(config.ReadBackRequests, RequestNames.ReadBack(airfieldKind), airfieldResult.Reply);
                            Logger.Log($"[Airfield] {freqLabel}: {airfieldKind}, triggered by \"{airfieldTrigger}\", " +
                                       $"answered ({airfieldResult.Diagnostics}).");
                        }
                    }
                }

                // Called the wrong frequency? A real controller doesn't refuse, they hand you off.
                // Only when exactly one other radio serves it - with two towers configured there
                // is no single right answer, and naming one would be a guess dressed as an
                // instruction.
                if (intelReply == null && !string.IsNullOrWhiteSpace(config.WrongChannelReply))
                {
                    RadioCapability? wanted = null;

                    var wrongChannelKind = intel?.Classify(text) ?? IntelRequestKind.None;

                    if (wrongChannelKind == IntelRequestKind.FriendlyPosition && !session.AnswersFriendlyPosition)
                        wanted = RadioCapability.FriendlyPosition;
                    else if (wrongChannelKind != IntelRequestKind.None && !session.AnswersTactical)
                        wanted = RadioCapability.Tactical;
                    else if (airfields != null && !session.AnswersAirfield &&
                             airfields.Classify(text) != AirfieldRequestKind.None)
                        wanted = RadioCapability.Airfield;

                    if (wanted != null)
                    {
                        var handoff = RadioRoles.FindHandoff(radioRoles, session.FrequencyHz, wanted.Value);
                        if (handoff != null)
                        {
                            intelReply = RadioRoles.BuildHandoffReply(config.WrongChannelReply, handoff, config.DcsIntelSlowSpeech);
                            Logger.Log($"[Radio] {freqLabel}: {wanted} request on a radio that doesn't serve it - " +
                                       $"handing off to \"{handoff.Callsign}\" on {handoff.FrequencyHz / 1_000_000:0.000} MHz.");
                        }
                        else
                        {
                            Logger.Log($"[Radio] {freqLabel}: {wanted} request on a radio that doesn't serve it, " +
                                       "and no single other radio does - falling through to phrases/Gemini.");
                        }
                    }
                }

                // Fixed phrases (phrases.json) take priority over the Gemini-generated reply -
                // e.g. for a consistent radio-check text instead of a freshly worded reply every time.
                var phraseMatch = intelReply == null ? PhraseBook.TryMatch(text, phrases) : null;
                string reply;
                if (intelReply != null)
                {
                    reply = intelReply;
                }
                else if (phraseMatch != null)
                {
                    reply = phraseMatch;
                    Logger.Log("[Phrase Match] Known trigger detected, using the configured reply instead of the Gemini reply.");
                }
                else if (config.RestrictToKnownPhrases)
                {
                    // No known trigger -> don't use a freely generated Gemini reply, use the
                    // fixed fallback reply instead. This makes the bot respond only to configured phrases.
                    reply = config.FallbackResponse;
                    Logger.Log("[Phrase Match] No known trigger detected, using FallbackResponse.");
                }
                else if (geminiReply == null)
                {
                    // Whisper transcribes and nothing more, so there is no freely worded answer to
                    // reach for. Same outcome as RestrictToKnownPhrases, different reason - logged
                    // separately, because "the bot keeps saying the fallback" has two causes and
                    // they are fixed in different places.
                    reply = config.FallbackResponse;
                    Logger.Log("[Phrase Match] No known trigger, and this engine writes no free replies - using FallbackResponse.");
                }
                else
                {
                    reply = geminiReply;
                }

                // Fixed reply format: "<SenderName>, this is <Callsign>... <Reply>" - the ellipsis
                // acts as a short speaking pause before the actual reply, like real radio traffic.
                // Uses this radio's own callsign (falls back to the global BotCallsign if the
                // radio didn't set its own - see session.Callsign resolution above).
                var callsignPrefix = string.IsNullOrWhiteSpace(senderName)
                    ? $"This is {session.Callsign}..."
                    : $"{senderName}, this is {session.Callsign}...";
                // Which bucket this transmission falls into. A recognised call is the outcome
                // everything aims at; a fixed phrase is a lesser one; anything else means the
                // bot guessed or gave up, and those are the ones worth counting.
                Remember(senderRawName, session.FrequencyHz, rawTranscript,
                    intelReply != null ? TransmissionOutcome.Call
                    : phraseMatch != null ? TransmissionOutcome.Phrase
                    : TransmissionOutcome.Unmatched,
                    null);

                var addressedReply = $"{callsignPrefix} {reply}";
                Logger.Log($"[Reply] {freqLabel}: \"{addressedReply}\"");

                // On file for "say again". The bare reply, without the callsign prefix: repeating
                // "Punch one one, this is Overlord" in front of it a second time is not what the
                // pilot asked for. Everything goes in here, not only tactical answers - the calls
                // most often missed are the long ones, and the longest is the ATIS.
                if (rememberThisReply) roster.Remember(senderRawName, reply);

                // Separate, TTS-only version: hyphens in callsigns ("1-1") get read out loud or
                // misheard as "dash"/"minus" by most TTS voices - replacing them with a comma
                // (a natural short pause, not vocalized) makes "Titan 1-1" sound like "Titan
                // one, one" instead. Logging above still shows the original, readable form.
                var spokenSenderName = ForSpeech(senderName);
                var spokenCallsign = ForSpeech(session.Callsign);
                var spokenPrefix = string.IsNullOrWhiteSpace(senderName)
                    ? $"This is {spokenCallsign}..."
                    : $"{spokenSenderName}, this is {spokenCallsign}...";
                var spokenReply = $"{spokenPrefix} {PilotNames.InSpeech(reply, senderName)}";

                // The reply is ready, so the pilot doesn't need a "standby" anymore. If the
                // acknowledgement is already being transmitted, cancelling doesn't interrupt it -
                // TransmitAsync serializes per radio, so the reply simply follows right after it.
                CancelPendingAck(session, ackCts);

                // The bot must not hear its own reply, relayed back over the same frequency: it
                // would find the wake word in it and answer itself, for ever. TransmitAsync takes
                // care of that, and of serializing against a possible standby acknowledgement on
                // the same radio.
                await TransmitAsync(session, spokenReply);
            }
            catch (Exception ex)
            {
                // IMPORTANT: an error here (Gemini API, ExternalAudio.exe, etc.) must never let
                // the calling task die unobserved. The listener is long since waiting for the next
                // wake word, so this radio stays responsive regardless.
                Logger.Log($"[Error] {freqLabel}: failed to process the recording: {ex}");
            }
            finally
            {
                // Covers every remaining path (Gemini/TTS error, empty reply, ...): a pending
                // acknowledgement must never outlive the request it belongs to.
                CancelPendingAck(session, ackCts);
            }
        }

        // Works out and speaks the answer on its own, whatever happens meanwhile. A second look
        // first asks whether the missed wake word may have been there after all.
        void StartRequest(RadioSession session, ListenEvent request, bool secondLook = false) => _ = Task.Run(async () =>
        {
            try
            {
                if (secondLook)
                {
                    var near = HotwordVariants.NearMiss(session.WakeWords, request.Heard);
                    if (near == null && session.SecondLook?.Hears(request.Audio) != true) return;

                    Logger.Log($"[Hotword] {session.FrequencyHz / 1_000_000:0.000} MHz: second look at \"{request.SpeakerName}\" - " +
                               (near != null ? $"\"{near}\" may have been" : "this may have been") +
                               $" \"{session.WakeWords[0]}\", the transcript decides.");
                }

                await FinalizeRecordingAsync(session, request);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Shutting down while a request was being worked on.
            }
            catch (Exception ex)
            {
                Logger.Log($"[Error] {session.FrequencyHz / 1_000_000:0.000} MHz: request handling failed - {ex.Message}");
                Logger.Debug(ex.ToString());
            }
        }, CancellationToken.None);

        // What a radio's listener reports: a wake word, a finished request, a transmission without
        // one. Never awaits the reply. The receive loop must not, or packets would pile up in the
        // socket buffer; the watchdog must not either - it is what ends every transmission on every
        // radio, and used to stand still for as long as one pilot's answer took to work out and
        // speak, which is most of the time on a busy evening.
        void HandleListenEvents(RadioSession session, IReadOnlyList<ListenEvent> events)
        {
            foreach (var heard in events)
            {
                var freqLabel = $"{session.FrequencyHz / 1_000_000:0.000} MHz";
                switch (heard.Kind)
                {
                    case ListenEventKind.Detected:
                        var callsign = ParseCallsign(heard.SpeakerName, config.PlayerNameCallsignSeparator);
                        Logger.Log($"[Hotword Detected] {freqLabel}: starting recording " +
                                   $"(sender: \"{heard.SpeakerName}\" -> callsign \"{callsign}\", coalition: {CoalitionLabel(heard.Coalition)})" +
                                   (heard.AtTheEnd ? " - recognized as the transmission ended." : "..."));

                        // Start the standby-acknowledgement timer from here, i.e. from the moment the
                        // wake word was heard - that's when the pilot starts waiting for an answer.
                        if (config.AckEnabled)
                            ScheduleAck(session, heard.SpeakerId, callsign);
                        break;

                    case ListenEventKind.Finished:
                        if (heard.ByTimeout)
                            Logger.Log($"[Watchdog] {freqLabel}: no further audio packets received - ending the recording.");

                        StartRequest(session, heard);
                        break;

                    case ListenEventKind.Missed:
                        ReportMiss(session, heard, config.SaveRecordings);
                        if (heard.Audio.Length >= ShortestTransmissionBytes &&
                            (session.AnswersWithoutWakeWord || (config.HotwordSecondLook && _voskModel != null)))
                            StartRequest(session, heard, secondLook: !session.AnswersWithoutWakeWord);
                        break;
                }
            }
        }

        // One transmission's worth of trouble must cost a log line, never the receive loop.
        srs.OnAudioReceived += (pcm, freq, speaker) =>
        {
            try
            {
                var key = (long)Math.Round(freq);
                if (!sessions.TryGetValue(key, out var session)) return; // audio on an unmonitored frequency - ignore

                // The bot's own reply coming back on the same frequency.
                if (!srs.IsPilot(speaker.Guid, session.TransmittingSince)) return;

                HandleListenEvents(session,
                    session.Listener.Hear(speaker.Guid, speaker.Name ?? "", speaker.Coalition, pcm, DateTime.UtcNow));
            }
            catch (Exception ex)
            {
                Logger.Log($"[Error] {freq / 1_000_000:0.000} MHz: audio handling failed - {ex.Message}");
                Logger.Debug(ex.ToString());
            }
        };

        // Watchdog: notices that a pilot has released the key. SRS says nothing about it, the
        // packets just stop - so this is what ends nearly every transmission and every recording.
        var nextPrune = DateTime.UtcNow.AddHours(1);

        _ = Task.Run(async () =>
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(100, stoppingToken);

                    // Piggy-backing on the watchdog rather than starting another timer: it
                    // already ticks, and this needs to happen about once an hour, not exactly.
                    if (DateTime.UtcNow >= nextPrune)
                    {
                        nextPrune = DateTime.UtcNow.AddHours(1);
                        PruneOwnFiles(config);

                        // Otherwise the limiter keeps a record for every name that ever connected.
                        var forgotten = rateLimiter.Prune(DateTime.UtcNow);
                        if (forgotten > 0)
                            Logger.Debug($"[Rate limit] Forgot {forgotten} pilot(s) who stopped transmitting.");
                    }
                    foreach (var session in sessions.Values)
                        HandleListenEvents(session, session.Listener.Tick(DateTime.UtcNow));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // Even an unexpected error here must not permanently stop the watchdog loop -
                    // otherwise timeout detection would never work again from this point on.
                    Logger.Log($"[Watchdog] Unexpected error: {ex}");
                }
            }
        }, stoppingToken);

        // The live unit stream: two DCS-gRPC subscriptions that keep the air picture current.
        if (intel?.LivePicture is { } livePicture)
        {
            Logger.Log($"[Intel] Live unit stream starting (moving aircraft every {Math.Clamp(config.DcsIntelLiveUnitPollSeconds, 1, 10)} s) - " +
                       "replies read the mission per request until it is ready.");
            _ = Task.Run(() => livePicture.RunAsync(stoppingToken), stoppingToken);
        }

        // Threat circles: sweeps run independently of any transmission, and a warning is the one
        // case where the bot starts talking on its own initiative.
        if (threatCircles != null)
        {
            _ = Task.Run(() => threatCircles.RunAsync(async alert =>
            {
                var key = (long)Math.Round(alert.Circle.FrequencyHz);
                if (!sessions.TryGetValue(key, out var session))
                    return; // the radio the circle belongs to is no longer configured

                // The one place the check-in gate actually bites: this is the bot's only
                // unprompted transmission. Off by default, so nobody loses a warning by not
                // knowing the phrase.
                if (!roster.MayBeCalledUnprompted(alert.Circle.RawPlayerName))
                {
                    Logger.Debug($"[ThreatCircle] Warning for \"{alert.Circle.PilotCallsign}\" held back - " +
                                 "they have not checked in and DcsIntelCheckInGatesCalls is true.");
                    return;
                }

                // Don't cut into a pilot's transmission. Bounded wait, so a recording that never
                // finalizes can't hold the warning back indefinitely - a threat call is
                // time-critical and late is worse than slightly overlapping.
                var waitUntil = DateTime.UtcNow.AddSeconds(10);
                while (session.IsRecording && DateTime.UtcNow < waitUntil)
                    await Task.Delay(200, stoppingToken);

                var spokenPilot = ForSpeech(alert.Circle.PilotCallsign);
                var spokenCallsign = ForSpeech(session.Callsign);
                var prefix = string.IsNullOrWhiteSpace(spokenPilot)
                    ? $"This is {spokenCallsign}..."
                    : $"{spokenPilot}, this is {spokenCallsign}...";

                Logger.Log($"[ThreatCircle] {session.FrequencyHz / 1_000_000:0.000} MHz -> " +
                           $"\"{alert.Circle.PilotCallsign}\": {alert.SpokenText}");

                await TransmitAsync(session, $"{prefix} {PilotNames.InSpeech(alert.SpokenText, alert.Circle.PilotCallsign)}", stoppingToken);
            }, stoppingToken), stoppingToken);

            // Splash calls need to know when an aircraft is lost: DCS-gRPC's kill, crash and dead
            // events, on a subscription of their own (see DcsCombatEvents).
            if (config.DcsIntelThreatCircleSplashCalls)
                _ = Task.Run(() => threatCircles.WatchLossesAsync(stoppingToken), stoppingToken);
        }

        // The F10 menu: the same calls, reachable without being understood. Two loops, because the
        // two halves fail independently - a menu nobody clicks is harmless, a click nobody hears is
        // the bug this feature exists to prevent.
        if (menus != null && intel != null)
        {
            // Group name to DCS group id: the menu is addressed by name, on-screen text by id, and
            // only the sweep sees both. Written by the sweep, read by the click handler.
            var menuGroupIds = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);

            // Which radio answers an F10 request? The pilot never tuned one, so the bot picks the
            // radio whose role covers the call - the same rule WrongChannelReply uses when a spoken
            // request lands on the wrong frequency. With two radios serving it, the first is taken:
            // on the radio it would be refused as ambiguous, but here refusing would mean a menu
            // entry that does nothing, which is worse than answering on one of two right places.
            RadioSession? RadioFor(CallDefinition call) =>
                sessions.Values.FirstOrDefault(s => call.Capability switch
                {
                    RadioCapability.Tactical => s.AnswersTactical,
                    RadioCapability.Airfield => s.AnswersAirfield,
                    _ => true,
                });

            // What the menu should hold for one flight right now. Deliberately cheap: everything
            // here is either config or already in memory, so a sweep costs one gRPC call for the
            // player list and nothing per group.
            CallContext ContextFor(string groupName, bool nearAirfield) => new()
            {
                TacticalAvailable = sessions.Values.Any(radio => radio.AnswersTactical),
                AirfieldAvailable = airfields != null && sessions.Values.Any(radio => radio.AnswersAirfield),
                // Threat circles are in the catalogue but not in the menu yet - see
                // CallCatalog.MenuOffers - so there is nothing for these two to change here.
                ThreatCircleSupported = false,
                ThreatCircleActive = false,
                NearAirfield = nearAirfield,

                // Left false deliberately. Knowing it would mean a contact query per sweep per
                // coalition, and the only thing it buys is moving the bogey dope above the threat
                // check - which are already next to each other. Not worth the traffic.
                HostilesNearby = false,

                GroundTargets = config.DcsTargetEnabled,
            };

            _ = Task.Run(async () =>
            {
                var every = TimeSpan.FromSeconds(Math.Max(5, config.F10MenuRefreshSeconds));

                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        var channel = DcsGrpcChannels.For(config.DcsGrpcAddress);
                        var headers = DcsGrpcChannels.HeadersFor(config.DcsGrpcApiKey);

                        // Only to decide whether the airfield calls come first. A failure here is
                        // not worth skipping the sweep for - the menu is still correct, just
                        // ordered as if everybody were airborne.
                        var fields = new List<(double, double)>();
                        if (airfields != null)
                        {
                            try
                            {
                                fields = (await airfields.ListAirfieldsAsync(stoppingToken))
                                    .Select(a => (a.Lat, a.Lon))
                                    .ToList();
                            }
                            catch (Exception ex)
                            {
                                Logger.Debug($"[Menu] Could not read the airfields for ordering: {ex.Message}");
                            }
                        }

                        var plans = new Dictionary<string, List<DcsMenu.Entry>>(StringComparer.OrdinalIgnoreCase);
                        var groups = await menus.ListPlayerGroupsAsync(
                            channel, headers, fields, (int)Math.Ceiling(config.DcsAirfieldAtFieldNm), stoppingToken);

                        foreach (var group in groups)
                            plans[group.Name] = DcsMenu.Plan(ContextFor(group.Name, group.NearAirfield));

                        lock (menuGroupIds)
                        {
                            foreach (var group in groups) menuGroupIds[group.Name] = group.Id;
                        }

                        var result = await menus.SyncAsync(channel, headers, plans, stoppingToken);

                        if (!result.Ok)
                            Logger.Log($"[Menu] {result.Error}");
                        else if (result.GroupsWritten > 0 || result.GroupsRemoved > 0 || result.GroupsSkipped > 0)
                            Logger.Log($"[Menu] {result.GroupsWritten} written, {result.GroupsRemoved} removed" +
                                       (result.GroupsSkipped > 0
                                           ? $", {result.GroupsSkipped} skipped (cap {Math.Max(1, config.F10MenuMaxGroups)})"
                                           : "") + ".");
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        // A mission change, a paused server, a dropped connection. The menus that
                        // existed belong to a mission that may be gone, so the bookkeeping has to go
                        // with it or the next sweep skips exactly the groups that need rebuilding.
                        menus.Forget();
                        Logger.Debug($"[Menu] Sweep failed, will try again: {ex.Message}");
                    }

                    try { await Task.Delay(every, stoppingToken); }
                    catch (OperationCanceledException) { break; }
                }
            }, stoppingToken);

            _ = Task.Run(async () =>
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        var channel = DcsGrpcChannels.For(config.DcsGrpcAddress);
                        var headers = DcsGrpcChannels.HeadersFor(config.DcsGrpcApiKey);

                        await foreach (var (groupName, groupId, callId) in
                                       menus.StreamClicksAsync(channel, headers, stoppingToken))
                        {
                            var call = CallCatalog.ById(callId);
                            if (call == null) continue; // somebody else's menu, not ours

                            var session = RadioFor(call);
                            if (session == null)
                            {
                                Logger.Log($"[Menu] \"{call.Id}\" from group \"{groupName}\" - no radio serves it.");
                                continue;
                            }

                            // One click at a time, in its own task: answering can take seconds
                            // (a gRPC round trip plus a transmission), and holding the stream
                            // open behind it would queue up everybody else's clicks.
                            var clicked = call;
                            var name = groupName;
                            var id = groupId;
                            var radio = session;
                            _ = Task.Run(() => AnswerMenuCallAsync(clicked, name, id, radio, stoppingToken), stoppingToken);
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        Logger.Debug($"[Menu] Event stream dropped, reconnecting: {ex.Message}");
                        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
                        catch (OperationCanceledException) { break; }
                    }
                }
            }, stoppingToken);
                }

        // Answers one F10 click and sends the reply the way F10ReplyMode asks for. A request typed
        // into the chat comes through here too: it names the same call and carries the same group,
        // plus the player's name and side, which an F10 click does not have.
        async Task AnswerMenuCallAsync(CallDefinition call, string groupName, uint groupId,
            RadioSession session, CancellationToken token,
            string rawPlayerName = "", int requesterCoalition = 0, string logTag = "Menu", string? echoPilot = null)
        {
            string? reply = null;

            // A click is attributed to a group, always; a chat request from a spectator has none,
            // and an empty name must not be passed on as if it were one.
            var knownGroup = string.IsNullOrWhiteSpace(groupName) ? null : groupName;
            var coalition = requesterCoalition is 1 or 2 ? requesterCoalition : config.Coalition;
            var who = knownGroup ?? rawPlayerName;

            try
            {
                if (call.Kind == CallKind.RadioCheck)
                {
                    // Deliberately the plain reply, not the one that reports radar contact: that
                    // variant exists to tell a pilot whether their SRS name was matched, and an F10
                    // request never went through name matching at all.
                    reply = config.RadioCheckReply;
                }
                else if (call.Capability == RadioCapability.Airfield && airfields != null)
                {
                    var kind = DcsAirfieldService.KindFor(call.Kind);
                    if (kind == AirfieldRequestKind.None) kind = AirfieldRequestKind.RunwayInUse;

                    // No transcript to name an airfield in, so this is the pure position-based
                    // path - which is the one the airfield lookup prefers anyway. The group DCS
                    // attributed the click to is what identifies the pilot; without it there is
                    // no SRS name and no transcript either, and the lookup cannot locate them.
                    var result = await airfields.AnswerAsync(kind, "", rawPlayerName, coalition, token,
                        knownGroupName: knownGroup);
                    reply = result.Handled ? result.Reply : config.DcsAirfieldUnavailableReply;
                }
                else if (intel != null)
                {
                    var kind = call.Kind switch
                    {
                        CallKind.BogeyDope => IntelRequestKind.BogeyDope,
                        CallKind.Picture => IntelRequestKind.Picture,
                        CallKind.ThreatCheck => IntelRequestKind.Threat,
                        CallKind.AlphaCheck => IntelRequestKind.AlphaCheck,
                        CallKind.GroundTargetNearMe or CallKind.GroundTargetOnRoute => IntelRequestKind.GroundTarget,
                        _ => IntelRequestKind.None,
                    };

                    // No transcript to read "on my route" from: the entry says where to look.
                    TargetSearch? targetSearch = call.Kind switch
                    {
                        CallKind.GroundTargetNearMe => TargetSearch.NearMe,
                        CallKind.GroundTargetOnRoute => TargetSearch.Route,
                        _ => null,
                    };

                    if (kind != IntelRequestKind.None)
                    {
                        // No transcript and no SRS name: the group DCS attributed the click to is
                        // what identifies the pilot, and it cannot be wrong the way a matched name
                        // can. This path gets BRAA where a spoken call sometimes falls back to the
                        // bullseye.
                        var result = await intel.AnswerAsync(kind, "", rawPlayerName, coalition, token,
                            knownGroupName: knownGroup, targetSearch: targetSearch);
                        reply = result.Handled ? result.Reply : config.DcsIntelUnavailableReply;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[{logTag}] \"{call.Id}\" from \"{who}\" failed: {ex.Message}");
                reply = config.DcsIntelUnavailableReply;
            }

            if (string.IsNullOrWhiteSpace(reply)) return;

            var mode = (config.F10ReplyMode ?? "Both").Trim();
            var overRadio = !mode.Equals("Text", StringComparison.OrdinalIgnoreCase);
            var onScreen = !mode.Equals("Radio", StringComparison.OrdinalIgnoreCase);

            Logger.Log($"[{logTag}] \"{call.Id}\" from \"{who}\" -> " +
                       $"{session.FrequencyHz / 1_000_000:0.000} MHz ({mode}): {reply}");

            if (overRadio)
            {
                // The pilot's half first. A click is silent on the frequency, so without this the
                // other pilots hear an answer to a question nobody asked - which reads as a call
                // to somebody else. Skipped when no second voice was found: both halves in one
                // voice sounds like the controller talking to themselves.
                if (config.F10EchoEnabled && session.EchoVoice != null)
                {
                    var echo = PilotEcho.Build(session.Callsign, echoPilot ?? groupName, call.EchoPhrase);

                    if (echo.Length > 0)
                        await TransmitAsync(session, PilotNames.InSpeech(echo, session.Callsign, echoPilot ?? groupName), token, voiceOverride: session.EchoVoice);
                }

                // Figures as in an answer to a spoken request: callsigns digit by digit, distances whole.
                await TransmitAsync(session, $"This is {ForSpeech(session.Callsign)}... {PilotNames.InSpeech(reply, echoPilot ?? groupName)}", token);
            }

            // Needs the group's id to address; a spectator typing into the chat has no group.
            if (onScreen && menus != null && groupId != 0)
            {
                try
                {
                    await menus.ShowTextToGroupAsync(
                        DcsGrpcChannels.For(config.DcsGrpcAddress),
                        DcsGrpcChannels.HeadersFor(config.DcsGrpcApiKey),
                        groupId, $"{session.Callsign}: {reply}", token);
                }
                catch (Exception ex)
                {
                    // The radio half may well have gone out fine, so this is a note rather than a
                    // failure - and if it didn't, the log line above already recorded the attempt.
                    Logger.Debug($"[{logTag}] On-screen reply to group {groupId} failed: {ex.Message}");
                }
            }
        }

        // One request typed into the DCS chat ("@Overlord picture"), filed by the server hook - see
        // ChatBridge. Answered like an F10 click, on the radio the player addressed when that radio
        // serves the call, otherwise on the first one that does - which is what a click gets too.
        async Task AnswerChatRequestAsync(ChatRequest request, CancellationToken token)
        {
            var label = $"\"{request.Player}\" ({request.Callsign}: \"{request.Text}\")";

            // The same rule as on the radio: the opposing coalition is not served. A spectator is.
            if (config.RestrictToOwnCoalition && request.Side is 1 or 2 && request.Side != config.Coalition)
            {
                Logger.Log($"[Chat] {label} ignored - {CoalitionLabel(request.Side)} coalition, " +
                           $"the bot is {CoalitionLabel(config.Coalition)}.");
                return;
            }

            // Typing is cheaper than talking, so the limit matters here at least as much.
            if (rateLimiter.Check(request.Player, DateTime.UtcNow) != RateLimiter.Verdict.Allow)
            {
                Logger.Log($"[Chat] {label} ignored - over the rate limit.");
                return;
            }

            var named = sessions.Values
                .Where(s => string.Equals(s.Callsign, request.Callsign, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var matched = ChatBridge.MatchCall(request.Text);

            // The threat circle is not an F10 entry - it carries a radius, and it is kept per pilot
            // under their name, which a click does not have. The chat has both: "threat circle 40"
            // names the radius, and the player's name is in the request. So it is answered here,
            // with the same classifier and the same service as the spoken call.
            if (matched == null && intel != null && threatCircles != null)
            {
                var circleKind = intel.Classify(request.Text, out var circleTrigger);
                if (circleKind is IntelRequestKind.ThreatCircleStart or IntelRequestKind.ThreatCircleCancel)
                {
                    var session = named.FirstOrDefault(s => s.AnswersTactical)
                                  ?? sessions.Values.FirstOrDefault(s => s.AnswersTactical);
                    if (session == null)
                    {
                        Logger.Log($"[Chat] {label} - no radio answers tactical requests, so no threat circle.");
                        return;
                    }

                    var pilot = PilotNames.DisplayCallsign(request.Player, config.PlayerNameCallsignSeparator);
                    var side = request.Side is 1 or 2 ? request.Side : config.Coalition;

                    string circleReply;
                    if (circleKind == IntelRequestKind.ThreatCircleStart)
                    {
                        circleReply = await threatCircles.StartAsync(request.Player, pilot, session.FrequencyHz, side,
                            request.Text, token);

                        // Same as on the radio: asking for a standing watch puts the pilot on station.
                        roster.MarkOnStation(request.Player);
                    }
                    else
                    {
                        circleReply = threatCircles.Cancel(request.Player, session.FrequencyHz);
                    }

                    Logger.Log($"[Chat] {label} -> {circleKind} (\"{circleTrigger}\") on " +
                               $"{session.FrequencyHz / 1_000_000:0.000} MHz: {circleReply}");

                    // The pilot's half first, as after a menu click - the frequency did not hear
                    // the request either.
                    if (config.F10EchoEnabled && session.EchoVoice != null)
                    {
                        var echo = PilotEcho.Build(session.Callsign, pilot, request.Text);
                        if (echo.Length > 0)
                            await TransmitAsync(session, PilotNames.InSpeech(echo, session.Callsign, pilot), token, voiceOverride: session.EchoVoice);
                    }

                    var circleOpening = string.IsNullOrWhiteSpace(pilot)
                        ? $"This is {ForSpeech(session.Callsign)}..."
                        : $"{ForSpeech(pilot)}, this is {ForSpeech(session.Callsign)}...";
                    await TransmitAsync(session, $"{circleOpening} {PilotNames.InSpeech(circleReply, pilot)}", token);
                    return;
                }
            }

            if (matched == null)
            {
                // Silence would leave the pilot wondering whether anything arrived at all; the
                // fallback reply at least says it did. On the radio they addressed, if it exists.
                var anyRadio = named.FirstOrDefault() ?? sessions.Values.FirstOrDefault();
                Logger.Log($"[Chat] {label} is not a call the bot answers from the chat - replying with FallbackResponse.");

                if (anyRadio != null && !string.IsNullOrWhiteSpace(config.FallbackResponse))
                {
                    var pilot = PilotNames.DisplayCallsign(request.Player, config.PlayerNameCallsignSeparator);
                    var opening = string.IsNullOrWhiteSpace(pilot)
                        ? $"This is {ForSpeech(anyRadio.Callsign)}..."
                        : $"{ForSpeech(pilot)}, this is {ForSpeech(anyRadio.Callsign)}...";
                    await TransmitAsync(anyRadio, $"{opening} {PilotNames.InSpeech(config.FallbackResponse, pilot)}", token);
                }

                return;
            }

            CallDefinition call = matched;

            bool Serves(RadioSession radio) => call.Capability switch
            {
                RadioCapability.Tactical => radio.AnswersTactical,
                RadioCapability.Airfield => radio.AnswersAirfield,
                _ => true,
            };

            var answering = named.FirstOrDefault(Serves) ?? sessions.Values.FirstOrDefault(Serves);
            if (answering == null)
            {
                Logger.Log($"[Chat] {label} - no radio serves \"{call.Id}\".");
                return;
            }

            Logger.Log($"[Chat] {label} -> \"{call.Id}\" on {answering.FrequencyHz / 1_000_000:0.000} MHz" +
                       (string.IsNullOrWhiteSpace(request.Group)
                           ? ", no group (a spectator cannot be located)."
                           : $", group \"{request.Group}\"."));

            await AnswerMenuCallAsync(call, request.Group, request.GroupId, answering, token,
                rawPlayerName: request.Player, requesterCoalition: request.Side, logTag: "Chat",
                echoPilot: PilotNames.DisplayCallsign(request.Player, config.PlayerNameCallsignSeparator));
        }

        var radioSummary = string.Join(", ", radioConfigs.Select(r => $"{r.FrequencyHz / 1_000_000:0.000} MHz ({r.Modulation})"));
        Logger.Log($"Connecting to SRS server {config.SrsHost}:{config.SrsPort}, monitoring: {radioSummary} ...");
        // Greeting a pilot who tunes in. Subscribed before connecting, so the first SYNC - which
        // carries everybody already on the server - is not missed.
        var greetings = new TuneInGreeting.State();
        if (config.TuneInGreetingEnabled)
        {
            var greetingGap = TimeSpan.FromSeconds(Math.Max(5, config.TuneInGreetingGapSeconds));

            // Deliberately NOT subscribed to OnClientDisconnected any more. Forgetting a client on
            // disconnect sounded tidy and was the bug: SRS issues a new ClientGuid on every
            // reconnect, and in DCS a slot change, a respawn or a brief client blip is a
            // reconnect - so the same pilot was greeted over and over during one mission. The
            // memory is keyed on the pilot's name now and is capped instead of pruned.
            srs.OnClientRadiosChanged += client =>
            {
                // Fire and forget: this runs on the TCP receive loop, and blocking it to speak would
                // stall the client list for everybody.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        foreach (var frequency in client.Frequencies)
                        {
                            var key = (long)Math.Round(frequency);
                            if (!sessions.TryGetValue(key, out var session)) continue;

                            // Same rule as everywhere else: the opposing coalition is not served.
                            if (config.RestrictToOwnCoalition && client.Coalition != 0 &&
                                client.Coalition != config.Coalition) continue;

                            if (!greetings.ShouldGreet(client.ClientGuid, client.Name,
                                    config.PlayerNameCallsignSeparator, frequency, DateTime.UtcNow, greetingGap))
                                continue;

                            var text = TuneInGreeting.Build(
                                PilotNames.DisplayCallsign(client.Name, config.PlayerNameCallsignSeparator),
                                session.Callsign,
                                radioRoles.Where(r => r.Tactical).Select(r => (r.FrequencyHz, r.Callsign)),
                                config, session.WakeWord);

                            if (string.IsNullOrWhiteSpace(text)) continue;

                            Logger.Log($"[Greeting] {frequency / 1_000_000:0.000} MHz: \"{client.Name}\" tuned in - " +
                                       $"greeting sent ({greetings.Sent} so far this session).");

                            // Goes through the same transmit path as a reply, so it queues behind
                            // whatever that radio is already saying rather than talking over it.
                            await TransmitAsync(session, text, stoppingToken);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        // Shutting down mid-greeting is not worth a line.
                    }
                    catch (Exception ex)
                    {
                        Logger.Log($"[Greeting] Failed: {ex.Message}");
                    }
                }, stoppingToken);
            };

            Logger.Log($"Tune-in greeting active: once per pilot per frequency, " +
                       $"at most one every {config.TuneInGreetingGapSeconds:0} seconds per frequency.");
        }

        // The tower that notices takeoffs and landings (TowerCalls). Who is tuned to what comes from
        // SRS, the events from DCS-gRPC. The SRS half is subscribed here, before connecting, for the
        // same reason as the greeting: the first SYNC lists everybody who is already on.
        var towerRadios = sessions.Values
            .Select(s => new TowerCalls.Radio(s.FrequencyHz, s.Callsign, s.AnswersAirfield, s.AnswersTactical))
            .ToList();
        var towerCallsOn = config.TowerCallsEnabled && config.DcsGrpcEnabled && towerRadios.Any(r => r.Airfield);

        if (config.TowerCallsEnabled && !towerCallsOn)
            Logger.Log(config.DcsGrpcEnabled
                ? "[Tower] TowerCallsEnabled is true, but no radio answers airfield requests - there is no tower to speak."
                : "[Tower] TowerCallsEnabled is true, but DcsGrpcEnabled is false - takeoffs and landings come from DCS-gRPC.");

        if (towerCallsOn)
        {
            var srsClients = new System.Collections.Concurrent.ConcurrentDictionary<string, TuneInGreeting.ClientRadios>(StringComparer.Ordinal);
            srs.OnClientRadiosChanged += client => srsClients[client.ClientGuid] = client;
            srs.OnClientDisconnected += guid => srsClients.TryRemove(guid, out _);

            var towerState = new TowerCalls.State();

            // Says one call, if the pilot is listening. The check is made now, not when the event
            // arrived: for a landing that is the moment after the delay, when it matters.
            async Task TowerCallAsync(TowerCalls.FlightEvent flight, TowerCalls.Radio tower, CancellationToken token)
            {
                if (!sessions.TryGetValue((long)Math.Round(tower.FrequencyHz), out var session)) return;

                if (!TowerCalls.IsTunedTo(srsClients.Values, flight.PlayerName, tower.FrequencyHz,
                        config.PlayerNameCallsignSeparator))
                {
                    Logger.Debug($"[Tower] \"{flight.PlayerName}\" {(flight.Kind == TowerCalls.Kind.Departure ? "took off from" : "landed at")} " +
                                 $"{flight.AirbaseName}, but is not on {tower.Callsign}'s frequency in SRS - nothing said.");
                    return;
                }

                var handoff = flight.Kind == TowerCalls.Kind.Departure
                    ? RadioRoles.FindHandoff(radioRoles, tower.FrequencyHz, RadioCapability.Tactical)
                    : null;
                var text = TowerCalls.Build(flight.Kind,
                    PilotNames.DisplayCallsign(flight.PlayerName, config.PlayerNameCallsignSeparator),
                    session.Callsign, handoff, config);
                if (string.IsNullOrWhiteSpace(text)) return;

                Logger.Log($"[Tower] {tower.FrequencyHz / 1_000_000:0.000} MHz: \"{flight.PlayerName}\" " +
                           $"{(flight.Kind == TowerCalls.Kind.Departure ? "took off from" : "landed at")} {flight.AirbaseName} - call sent.");

                // The same transmit path as a reply: it queues behind whatever that radio is saying.
                await TransmitAsync(session, text, token);
            }

            _ = Task.Run(async () =>
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        var channel = DcsGrpcChannels.For(config.DcsGrpcAddress);
                        var headers = DcsGrpcChannels.HeadersFor(config.DcsGrpcApiKey);

                        await foreach (var flight in DcsFlightEvents.StreamAsync(channel, headers, stoppingToken))
                        {
                            // AI traffic, and the other side when the bot keeps to its own.
                            if (flight.PlayerName.Length == 0) continue;
                            if (config.RestrictToOwnCoalition && flight.Coalition != 0 &&
                                flight.Coalition != config.Coalition) continue;

                            var tower = TowerCalls.TowerFor(flight.AirbaseName, flight.AirbaseDisplayName,
                                flight.IsAirdrome, towerRadios, config.TowerPlanCallsignSuffix);
                            if (tower == null)
                            {
                                Logger.Debug($"[Tower] No tower for {flight.AirbaseName} - nothing said to \"{flight.PlayerName}\".");
                                continue;
                            }

                            var key = TowerCalls.PilotKey(flight.PlayerName);
                            var seen = flight;

                            if (flight.Kind == TowerCalls.Kind.Departure)
                            {
                                if (!towerState.ShouldCallDeparture(key, DateTime.UtcNow)) continue;
                                _ = Task.Run(() => TowerCallAsync(seen, tower, stoppingToken), stoppingToken);
                            }
                            else
                            {
                                // The welcome waits, so a touch-and-go can still cancel it.
                                var landedAt = towerState.Landed(key, DateTime.UtcNow);
                                _ = Task.Run(async () =>
                                {
                                    await Task.Delay(TowerCalls.ArrivalDelay, stoppingToken);
                                    if (towerState.ShouldWelcome(key, landedAt, DateTime.UtcNow))
                                        await TowerCallAsync(seen, tower, stoppingToken);
                                }, stoppingToken);
                            }
                        }
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception ex)
                    {
                        Logger.Debug($"[Tower] Event stream dropped, reconnecting: {ex.Message}");
                        try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
                        catch (OperationCanceledException) { break; }
                    }
                }
            }, stoppingToken);

            Logger.Log($"[Tower] Tower calls active on {towerRadios.Count(r => r.Airfield)} airfield radio(s): " +
                       "after takeoff and landing, to human pilots tuned to the tower.");
        }

        await srs.ConnectAsync(stoppingToken);
        Logger.Log("Connected. Waiting for hotword...");

        // Tell the pilots which frequencies exist. Deliberately after the SRS connection rather than
        // before: announcing frequencies the bot then fails to monitor would be worse than silence.
        //
        // Not awaited into the startup path either - an F10 marker is not worth delaying the first
        // transmission for, and a mission that is still loading would make this the slowest step in
        // the whole start. It logs its own outcome.
        if (config.AnnounceFrequenciesEnabled && airfields != null)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    var found = await airfields.ListAirfieldsAsync(stoppingToken);

                    // Which tower serves which airfield: the radio closest to it, among those that
                    // answer airfield requests. With one tower per airfield that is the obvious
                    // pairing; with a single tower for everything, every airfield maps to it.
                    var towerByAirfield = TowerFrequencyByAirfield(found, sessions.Values, config.TowerPlanCallsignSuffix);

                    var announced = sessions.Values
                        .Select(r => (r.FrequencyHz, r.Callsign, Airfield: r.AnswersAirfield))
                        .OrderBy(r => r.FrequencyHz)
                        .ToList();

                    var result = await FrequencyAnnouncer.AnnounceAsync(
                        config, found, towerByAirfield, announced, stoppingToken);

                    if (result.Ok)
                        Logger.Log($"[Announce] {result.MarkersPlaced} F10 marker(s) placed" +
                                   $"{(result.MessageSent ? ", on-screen message sent" : "")}" +
                                   $" ({found.Count} airfield(s) in the mission).");
                    else
                        Logger.Log($"[Announce] {result.Error}");
                }
                catch (OperationCanceledException)
                {
                    // Shutting down during the announcement is not worth a line.
                }
                catch (Exception ex)
                {
                    Logger.Log($"[Announce] Failed: {ex.Message}");
                }
            }, stoppingToken);
        }

        // Requests typed into the DCS chat, filed by the server hook. Started after the SRS
        // connection, like everything else that transmits: a request answered into a radio that is
        // not connected yet is a request lost.
        if (config.ChatBridgeEnabled)
        {
            // The folder the hook really writes to - the operator may have picked its Saved Games
            // folder or the Hooks folder the hook was copied to. See ChatBridge.ResolveFolder.
            var bridgeFolder = ChatBridge.ResolveFolder(config.ChatBridgeFolder);

            if (bridgeFolder.Length == 0)
            {
                Logger.Log("[Chat] ChatBridgeEnabled is true, but ChatBridgeFolder is empty - " +
                           "requests typed into the chat are not picked up.");
            }
            else
            {
                var bridgeCallsigns = ChatBridge.CallsignsFor(config);
                var bridgeMaxAge = TimeSpan.FromSeconds(Math.Max(2, config.ChatBridgeMaxAgeSeconds));

                if (!string.Equals(bridgeFolder, (config.ChatBridgeFolder ?? "").Trim().TrimEnd('\\', '/'),
                        StringComparison.OrdinalIgnoreCase))
                    Logger.Log($"[Chat] ChatBridgeFolder is {config.ChatBridgeFolder} - using {bridgeFolder}, " +
                               "the folder the hook writes to.");

                Logger.Log($"[Chat] Picking up chat requests from {bridgeFolder} - addressed as " +
                           $"{string.Join(", ", bridgeCallsigns.Select(c => "@" + c))}, " +
                           $"dropped when older than {bridgeMaxAge.TotalSeconds:0}s.");

                _ = Task.Run(async () =>
                {
                    var nextBeat = DateTime.MinValue;
                    string? lastBeatError = null;

                    // What the players' radio wheels should grey out (WheelState): written when it
                    // changes, so a threat circle started or cancelled shows within a second.
                    string? lastWheelState = null;
                    string? lastWheelError = null;

                    while (!stoppingToken.IsCancellationRequested)
                    {
                        try
                        {
                            var now = DateTime.UtcNow;

                            // The heartbeat first: it is what tells the hook the bot is running.
                            // Logged when it starts failing and when it recovers, not on every beat.
                            if (now >= nextBeat)
                            {
                                var beatError = ChatBridge.WriteCallsigns(bridgeFolder, bridgeCallsigns);

                                if (beatError != null && beatError != lastBeatError)
                                    Logger.Log($"[Chat] Cannot write {ChatBridge.CallsignFileName} in {bridgeFolder}: {beatError} - " +
                                               "the hook treats the bot as stopped and hides nothing.");
                                else if (beatError == null && lastBeatError != null)
                                    Logger.Log($"[Chat] {ChatBridge.CallsignFileName} is being written again.");

                                lastBeatError = beatError;
                                nextBeat = now + ChatBridge.HeartbeatInterval;
                            }

                            var anyTactical = sessions.Values.Any(radio => radio.AnswersTactical);
                            var wheelState = ChatBridge.WheelStateContent(
                                anyTactical,
                                airfields != null && sessions.Values.Any(radio => radio.AnswersAirfield),
                                anyTactical && config.DcsTargetEnabled,
                                threatCircles?.PlayersWithCircle());
                            if (wheelState != lastWheelState)
                            {
                                var wheelError = ChatBridge.WriteWheelState(bridgeFolder, wheelState);
                                if (wheelError == null) lastWheelState = wheelState;
                                else if (wheelError != lastWheelError)
                                    Logger.Log($"[Chat] Cannot write {ChatBridge.WheelStateFileName} in {bridgeFolder}: {wheelError} - " +
                                               "the players' radio wheels grey nothing out.");
                                lastWheelError = wheelError;
                            }

                            var batch = ChatBridge.Collect(bridgeFolder, now, bridgeMaxAge);

                            foreach (var file in batch.Stale)
                                Logger.Log($"[Chat] Dropped {file}: older than {bridgeMaxAge.TotalSeconds:0}s when the bot got to it.");

                            foreach (var file in batch.Broken)
                                Logger.Log($"[Chat] Dropped {file}: not a request file.");

                            // One task per request, like the F10 clicks: answering takes seconds,
                            // and the next pilot's request should not wait behind it. TransmitAsync
                            // keeps two answers on one radio from talking over each other.
                            foreach (var request in batch.Fresh)
                            {
                                var current = request;
                                _ = Task.Run(async () =>
                                {
                                    try
                                    {
                                        await AnswerChatRequestAsync(current, stoppingToken);
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        // Shutting down mid-answer is not worth a line.
                                    }
                                    catch (Exception ex)
                                    {
                                        Logger.Log($"[Chat] Answering \"{current.Player}\" failed: {ex.Message}");
                                    }
                                }, stoppingToken);
                            }
                        }
                        catch (Exception ex)
                        {
                            Logger.Debug($"[Chat] Looking into {bridgeFolder} failed, will try again: {ex.Message}");
                        }

                        try { await Task.Delay(ChatBridge.PollInterval, stoppingToken); }
                        catch (OperationCanceledException) { break; }
                    }
                }, stoppingToken);
            }
        }

        DiscordNotifier.Notify(
            $"✅ **{config.BotCallsign}** bot started and connected to SRS `{config.SrsHost}:{config.SrsPort}`, monitoring: {radioSummary}.");

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown path (service stop / Ctrl+C) - nothing to do here, cleanup happens in StopAsync.
        }
    }

    /// <summary>
    /// Where recordings go when SaveRecordings is on: next to the executable, so the service and
    /// the console app agree on one place regardless of working directory.
    /// </summary>
    private static string RecordingsDirectory => Path.Combine(AppContext.BaseDirectory, "recordings");

    /// <summary>
    /// Keeps the bot's own folders from growing until somebody notices. Run at startup and then
    /// hourly - both are things that only accumulate, so there is no hurry, and doing it rarely
    /// keeps it off the audio path entirely.
    /// </summary>
    private static void PruneOwnFiles(AppConfig config)
    {
        // Recordings only exist when they were asked for, but a folder left behind from an
        // earlier session should still be tidied.
        FileRetention.Prune(RecordingsDirectory, "*.wav",
            config.RecordingRetentionDays, config.RecordingRetentionMaxMb,
            alwaysKeepNewest: 0, label: "recording");

        // Never the newest few logs: the one being written to lives in this folder.
        FileRetention.Prune(Path.Combine(AppContext.BaseDirectory, "logs"), "*.log",
            config.LogRetentionDays, config.LogRetentionMaxMb,
            alwaysKeepNewest: 3, label: "log file");
    }

    /// <summary>
    /// Writes one transmission's audio to recordings\ as a WAV file. Best-effort by design: a
    /// full disk or a locked folder must never interfere with the radio work, so failures are
    /// logged at debug level and otherwise ignored.
    /// </summary>
    private static void SaveRecording(byte[] pcm48k, string tag, double frequencyHz, string senderName)
    {
        if (pcm48k.Length < 2) return;

        try
        {
            Directory.CreateDirectory(RecordingsDirectory);

            var safeSender = string.Join("_", (senderName ?? "unknown")
                .Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
            if (safeSender.Length == 0) safeSender = "unknown";
            if (safeSender.Length > 40) safeSender = safeSender[..40];

            var name = FormattableString.Invariant($"{DateTime.Now:yyyy-MM-dd_HH-mm-ss.fff}_{frequencyHz / 1_000_000:0.000}MHz_{tag}_{safeSender}.wav");
            File.WriteAllBytes(Path.Combine(RecordingsDirectory, name), WavUtils.WrapPcm16AsWav(pcm48k));
            Logger.Debug($"[Recording] Saved {name} ({pcm48k.Length / 2 / 48000.0:0.0}s).");
        }
        catch (Exception ex)
        {
            Logger.Debug($"[Recording] Could not save a recording: {ex.Message}");
        }
    }

    /// <summary>Anything shorter is a click of the key, not worth saving or transcribing: 0.4 s.</summary>
    private const int ShortestTransmissionBytes = 48000 * 2 * 4 / 10;

    /// <summary>
    /// A transmission without the wake word. Nearly all of them are pilots talking to each other, so
    /// only one that sounded like the wake word is worth a line - that one is a pilot wondering why
    /// nobody answers. With SaveRecordings on, all of them are kept for --test-hotword.
    /// </summary>
    private static void ReportMiss(RadioSession session, ListenEvent missed, bool save)
    {
        var freqLabel = $"{session.FrequencyHz / 1_000_000:0.000} MHz";

        // Where the transmit key is enough, a missed wake word costs nobody an answer.
        var near = session.AnswersWithoutWakeWord ? null : HotwordVariants.NearMiss(session.WakeWords, missed.Heard);
        if (near != null && session.NearMisses.TryAdd(near, true))
            Logger.Log($"[Hotword] {freqLabel}: \"{missed.SpeakerName}\" was heard saying \"{near}\", which is close to " +
                       $"\"{session.WakeWords[0]}\" but not accepted. If that was a call, add it under " +
                       "\"Also accept as the wake word\" (CH4/CH5).");
        else if (Logger.IsDebugEnabled)
            Logger.Debug($"[Hotword] {freqLabel}: no wake word from \"{missed.SpeakerName}\", heard \"{missed.Heard}\".");

        if (save && missed.Audio.Length >= ShortestTransmissionBytes)
            SaveRecording(missed.Audio, "missed", session.FrequencyHz, missed.SpeakerName);
    }

    /// <summary>Says at startup when the model has no word for a wake word - see <see cref="WakeWordVocabulary"/>.</summary>
    private void ReportWakeWordVocabulary(string keyword, IReadOnlyList<string> acceptedPhrases)
    {
        var check = WakeWordVocabulary.Check(acceptedPhrases, word => VoskHotwordDetector.Knows(_voskModel!, word));
        var unknown = string.Join(", ", check.Unknown.Select(w => $"\"{w}\""));

        switch (check.Verdict)
        {
            case WakeWordVocabulary.Verdict.InTwo:
                Logger.Log($"[Hotword] The speech model has no word {unknown}; \"{keyword}\" will be recognized as \"{check.HeardAs}\".");
                break;

            case WakeWordVocabulary.Verdict.Unknown:
                Logger.Log($"[Hotword] WARNING: the speech model has no word {unknown}, so \"{keyword}\" can never be recognized as " +
                           "written. Choose a wake word made of ordinary English words, or add the spelling the model " +
                           "produces instead under \"Also accept as the wake word\" (CH4/CH5).");
                break;
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        Logger.Log("Shutting down...");

        ReportSpeechQuality();

        var callsign = _config?.BotCallsign ?? "Bot";
        DiscordNotifier.Notify($"🛑 **{callsign}** bot is shutting down.");

        if (_srs != null)
            await _srs.DisposeAsync();

        _voskModel?.Dispose();

        await base.StopAsync(cancellationToken);

        // Close the shared gRPC connections before the process goes away, so the server sees a
        // clean disconnect rather than a dropped socket.
        DcsGrpcChannels.DisposeAll();

        // Last thing: make sure the shutdown lines themselves are on disk, not just in the OS
        // cache - a service stop can be followed immediately by the process going away.
        Logger.Flush();
    }
}
