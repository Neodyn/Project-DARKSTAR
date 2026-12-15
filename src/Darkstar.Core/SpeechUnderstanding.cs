using System.Text.Json;
using System.Text.RegularExpressions;

namespace Darkstar;

// Everything between "the transcriber returned some words" and "the bot acts on them", kept apart
// from the Gemini and Whisper clients so the test suite runs the shipped code, not a copy of it.
//
// Two halves, deliberately separate:
//
//   HEARING BETTER - SpeechHints and TranscriptionPrompt tell the transcriber which names it is
//   likely to hear right now (the pilots on SRS, this mission's airfields, the bot's own callsigns).
//   Only proper nouns, never a request phrase: a request phrase in the hint list makes the
//   transcriber turn unclear audio INTO that request, which this project has already paid for once
//   (see AppConfig.WarnAboutVocabularyTriggerConflicts).
//
//   DECIDING SAFELY - Hearing carries what Gemini heard AND what it thinks was meant, and whether it
//   is sure. UnclearRequests decides from that whether to act or to ask back ("say again, did you
//   request bogey dope?"), and keeps the question open until the pilot answers "affirm". A guess is
//   never acted on; it is only ever asked about.

/// <summary>
/// The names the transcriber is told about for one transmission. Built fresh each time, because
/// who is on the frequency changes during a session and the vocabulary file does not.
/// </summary>
public static class SpeechHints
{
    /// <summary>
    /// Upper limit for the list. Gemini copes with more, but every term also costs a little
    /// attention, and a list the length of the server's player count plus every airfield on the
    /// map stops being a hint and starts being noise.
    /// </summary>
    public const int MaxTerms = 60;

    /// <summary>
    /// Whisper's prompt is the text it believes came before the recording, and it only keeps the
    /// last 224 tokens of it. A few hundred characters of names is well inside that.
    /// </summary>
    public const int MaxWhisperPromptChars = 600;

    /// <summary>
    /// The hint list for one transmission, most useful first: the bot's own callsigns, the pilot
    /// who is talking, the other pilots on SRS, the vocabulary file, the mission's airfields.
    /// </summary>
    /// <param name="vocabulary">vocabulary.json, taken as it is - its trigger conflicts are already warned about at startup.</param>
    /// <param name="ownCallsigns">The bot's callsign and each radio's own.</param>
    /// <param name="pilots">Callsigns of the pilots on SRS, the one transmitting first.</param>
    /// <param name="airfields">The airfields the running mission reports.</param>
    /// <param name="triggers">Every request phrase the bot reacts to. A mission name that is, or contains, one of them is left out.</param>
    public static IReadOnlyList<string> Build(
        IEnumerable<string>? vocabulary,
        IEnumerable<string>? ownCallsigns,
        IEnumerable<string>? pilots,
        IEnumerable<string>? airfields,
        IEnumerable<string?>? triggers)
    {
        var triggerList = (triggers ?? Array.Empty<string?>())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!.Trim())
            .ToList();

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(IEnumerable<string>? terms, bool fromMission)
        {
            if (terms == null) return;
            foreach (var raw in terms)
            {
                if (result.Count >= MaxTerms) return;

                var term = Tidy(raw);
                if (term.Length < 2 || !seen.Add(term)) continue;

                // A pilot called "Spike 1-1" is a real name - and telling the transcriber to snap
                // anything that sounds like it onto "Spike" is exactly the trigger bias this list
                // must never have. The vocabulary file is the user's own choice and is warned
                // about separately, so only the names taken from the mission are filtered here.
                if (fromMission && TriggerMatcher.FindMatch(term, triggerList) != null) continue;

                result.Add(term);
            }
        }

        Add(ownCallsigns, fromMission: true);
        Add(pilots, fromMission: true);
        Add(vocabulary, fromMission: false);
        Add(airfields, fromMission: true);

        return result;
    }

    /// <summary>
    /// The same names as text for Whisper's initial prompt. Whisper reads the prompt as the words
    /// spoken just before the recording, so a short sentence of names steers its spelling without
    /// telling it what anybody is going to ask for.
    /// </summary>
    public static string WhisperPrompt(IReadOnlyList<string>? hints)
    {
        if (hints == null || hints.Count == 0) return "";

        var text = "Radio traffic. Names: ";
        var first = true;
        foreach (var hint in hints)
        {
            var piece = (first ? "" : ", ") + hint;
            if (text.Length + piece.Length + 1 > MaxWhisperPromptChars) break;
            text += piece;
            first = false;
        }

        return first ? "" : text + ".";
    }

    /// <summary>A name as the transcriber should spell it: squadron tags off, spaces tidied.</summary>
    private static string Tidy(string? raw) => PilotNames.StripTags(raw).Trim(' ', ',', '.', ';', '|');
}

/// <summary>
/// One transmission as Gemini understood it. Transcript and reply as before; the three fields after
/// them are what makes asking back possible.
/// </summary>
/// <param name="Transcript">What was said, word for word, even when it is not a valid request.</param>
/// <param name="Reply">Gemini's own free reply, used only when nothing else answers.</param>
/// <param name="Certain">
/// Whether every word was clearly audible. Null when the model did not say - an older model, or one
/// that ignored the schema - which is treated as "sure", the way the bot behaved before.
/// </param>
/// <param name="Call">The request Gemini thinks was meant, as a <see cref="CallCatalog"/> id, or null for none.</param>
/// <param name="Meant">The transmission as the pilot most likely meant it, in the standard wording. Null when it adds nothing.</param>
public sealed record Hearing(string Transcript, string Reply, bool? Certain, string? Call, string? Meant)
{
    /// <summary>Nothing came back at all - the request failed, or the answer could not be read.</summary>
    public static Hearing Nothing { get; } = new("", "", null, null, null);

    /// <summary>
    /// Reads Gemini's JSON answer. Tolerant on purpose: a missing field is null, markdown fences are
    /// stripped, and an answer that is not JSON at all still yields its text as the reply.
    /// </summary>
    public static Hearing Parse(string? raw)
    {
        var cleaned = (raw ?? "").Trim();
        if (cleaned.Length == 0) return Nothing;

        // Gemini doesn't always keep to "no markdown" - strip ```json ... ``` fences.
        if (cleaned.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewline = cleaned.IndexOf('\n');
            var lastFence = cleaned.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewline >= 0 && lastFence > firstNewline)
                cleaned = cleaned[(firstNewline + 1)..lastFence].Trim();
        }

        try
        {
            using var doc = JsonDocument.Parse(cleaned);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new Hearing("", cleaned, null, null, null);

            static string? Text(JsonElement root, string name) =>
                root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString()?.Trim()
                    : null;

            bool? certain = root.TryGetProperty("certain", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? c.GetBoolean()
                : null;

            var call = Text(root, "call");
            if (string.IsNullOrWhiteSpace(call) || string.Equals(call, "none", StringComparison.OrdinalIgnoreCase)) call = null;

            var meant = Text(root, "meant");
            if (string.IsNullOrWhiteSpace(meant)) meant = null;

            return new Hearing(Text(root, "transcript") ?? "", Text(root, "reply") ?? "", certain, call, meant);
        }
        catch (JsonException)
        {
            return new Hearing("", cleaned, null, null, null);
        }
    }
}

/// <summary>
/// The instruction that goes to Gemini with the audio, and the answer shape it is held to.
/// </summary>
public static class TranscriptionPrompt
{
    /// <summary>
    /// The requests Gemini may name in "call": every voice request answered from mission data,
    /// by its catalogue id, plus "where is" and "none". The radio check, say again and checking in
    /// or out are left out - nothing about them is worth asking back for.
    /// </summary>
    public static IReadOnlyList<string> CallIds { get; } = CallCatalog.All
        .Where(c => c.Capability is RadioCapability.Tactical or RadioCapability.Airfield)
        .Where(c => c.Kind is not (CallKind.CheckIn or CallKind.CheckOut))
        .Select(c => c.Id)
        .Append(UnclearRequests.FriendlyPositionId)
        .Append("none")
        .ToList();

    public static string Build(IReadOnlyList<string>? hints, string? senderCoalitionLabel)
    {
        var hintText = hints == null || hints.Count == 0
            ? ""
            : "Names you are likely to hear (callsigns, airfields, aircraft) - if a word sounds like one of these, " +
              $"spell it exactly as given here: {string.Join(", ", hints)}. ";

        var coalitionText = string.IsNullOrWhiteSpace(senderCoalitionLabel)
            ? ""
            : $"The pilot transmitting is part of the {senderCoalitionLabel} coalition. ";

        var calls = string.Join(", ", CallCatalog.All
            .Where(c => CallIds.Contains(c.Id))
            .Select(c => $"{c.Id} (\"{c.EchoPhrase}\")"));

        return
            "This is a radio transmission from a pilot in a DCS flight simulator, to an AWACS or tower controller. " +
            hintText + coalitionText +
            "Fill in the JSON fields in this order. " +
            "\"transcript\": exactly what is said, word for word. Write what you hear even when it is not a valid " +
            "request or sounds wrong - never correct it towards a request here; corrections belong in \"meant\". " +
            "If no clear speech is audible, use an empty string. " +
            "\"certain\": true only if every word of the transmission was clearly audible; false if any part was " +
            "noisy, cut off or a guess. " +
            $"\"call\": the one request the pilot most likely meant, from this list: {calls}, " +
            $"{UnclearRequests.FriendlyPositionId} (\"where is <callsign>\"), or none when it is none of these. " +
            "\"meant\": the transmission as the pilot most likely meant it, using the standard wording of that request " +
            "and keeping every callsign, number and name; an empty string when call is none. " +
            "\"reply\": acting as a professional radio controller, a brief, clear reply in the style of a real radio " +
            "transmission, in English - only the message itself, no greeting, no callsign and no \"this is\", which are " +
            "added separately. If no clear speech is audible, \"I didn't catch that, please repeat.\".";
    }

    /// <summary>
    /// The response schema sent with the request, so the answer is JSON in exactly this shape
    /// rather than JSON most of the time. Built as plain dictionaries so the client can serialise
    /// it without knowing its shape. The order matters: the transcript is written first, before
    /// the model has committed to an opinion about what was meant.
    /// </summary>
    public static Dictionary<string, object> Schema()
    {
        var str = new Dictionary<string, object> { ["type"] = "STRING" };
        return new Dictionary<string, object>
        {
            ["type"] = "OBJECT",
            ["properties"] = new Dictionary<string, object>
            {
                ["transcript"] = str,
                ["certain"] = new Dictionary<string, object> { ["type"] = "BOOLEAN" },
                ["call"] = new Dictionary<string, object> { ["type"] = "STRING", ["format"] = "enum", ["enum"] = CallIds.ToArray() },
                ["meant"] = str,
                ["reply"] = str,
            },
            ["required"] = new[] { "transcript", "certain", "call", "meant", "reply" },
            ["propertyOrdering"] = new[] { "transcript", "certain", "call", "meant", "reply" },
        };
    }
}

/// <summary>What to do with a transmission once it is clear what was heard and what was meant.</summary>
public enum UnclearAction
{
    /// <summary>Carry on as always: answer what the transcript asks for, or reply freely.</summary>
    Proceed,

    /// <summary>The transcript is a request, but the transcriber was not sure of it. Ask whether that is what was meant.</summary>
    AskAboutHeard,

    /// <summary>The transcript is no request, but the transcriber thinks one was meant. Ask about that one.</summary>
    AskAboutMeant,
}

/// <summary>How a pilot answered "did you request ...?".</summary>
public enum ConfirmAnswer
{
    Affirm,
    Negative,

    /// <summary>Neither - most likely a new request. The question is dropped and the transmission handled as usual.</summary>
    Other,
}

/// <summary>A question the bot asked and is waiting for the answer to.</summary>
/// <param name="Text">The request to carry out on "affirm", in words the bot's own matching understands.</param>
/// <param name="CallName">How the question named it, for the log.</param>
public sealed record PendingConfirmation(string Pilot, double FrequencyHz, string Text, string CallName, DateTime ExpiresUtc);

/// <summary>
/// Asking back instead of guessing, and remembering the question until it is answered.
///
/// A real controller who is not sure does not answer the request they think they heard - they ask.
/// The bot now does the same: when Gemini says it was unsure of a transmission that reads like a
/// request, or thinks a request was meant that the words do not contain, the pilot hears "say again,
/// did you request bogey dope?" and nothing is carried out until they answer "affirm".
/// </summary>
public sealed class UnclearRequests
{
    /// <summary>"Where is &lt;callsign&gt;" has no catalogue entry (it needs a name, which a menu cannot supply), so it gets its own id here.</summary>
    public const string FriendlyPositionId = "friendly_position";

    /// <summary>
    /// How long a question stays open. Long enough to hear it and key the mike, short enough that a
    /// stray "affirm" to somebody else ten minutes later does not set off an old request.
    /// </summary>
    public static readonly TimeSpan AnswerWindow = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, PendingConfirmation> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    /// <summary>
    /// The decision, as a pure function of what is known.
    /// </summary>
    /// <param name="enabled">ConfirmUnclearRequests.</param>
    /// <param name="certain">Gemini's own verdict; null (not said) counts as sure.</param>
    /// <param name="heardIsRequest">The transcript, as it stands, triggers a request this radio answers.</param>
    /// <param name="meantIsRequest">Gemini's "meant" triggers a request this radio answers.</param>
    public static UnclearAction Decide(bool enabled, bool? certain, bool heardIsRequest, bool meantIsRequest)
    {
        if (!enabled) return UnclearAction.Proceed;
        if (heardIsRequest) return certain == false ? UnclearAction.AskAboutHeard : UnclearAction.Proceed;
        return meantIsRequest ? UnclearAction.AskAboutMeant : UnclearAction.Proceed;
    }

    /// <summary>Classifies an answer. Both or neither kind of word is not an answer.</summary>
    public static ConfirmAnswer Classify(string? text, IEnumerable<string>? affirm, IEnumerable<string>? negative)
    {
        var yes = TriggerMatcher.MatchesAny(text, affirm);
        var no = TriggerMatcher.MatchesAny(text, negative);
        return yes == no ? ConfirmAnswer.Other : yes ? ConfirmAnswer.Affirm : ConfirmAnswer.Negative;
    }

    /// <summary>The question, from the configured template. "{call}" becomes the request's name.</summary>
    public static string Question(string? template, string callName)
    {
        var text = string.IsNullOrWhiteSpace(template) ? new AppConfig().ConfirmUnclearReply : template;
        return text.Contains("{call}", StringComparison.Ordinal)
            ? text.Replace("{call}", callName, StringComparison.Ordinal)
            : $"{text.TrimEnd()} {callName}?";
    }

    /// <summary>Opens a question for this pilot on this radio, replacing any earlier one.</summary>
    public void Ask(string pilot, double frequencyHz, string text, string callName, DateTime nowUtc)
    {
        lock (_lock)
            _pending[Key(pilot, frequencyHz)] = new PendingConfirmation(pilot, frequencyHz, text, callName, nowUtc + AnswerWindow);
    }

    /// <summary>
    /// The open question for this pilot on this radio, if there is one and it has not run out -
    /// removed either way, because the next transmission answers it or replaces it.
    /// </summary>
    public PendingConfirmation? Take(string pilot, double frequencyHz, DateTime nowUtc)
    {
        lock (_lock)
        {
            var key = Key(pilot, frequencyHz);
            if (!_pending.Remove(key, out var pending)) return null;
            return pending.ExpiresUtc >= nowUtc ? pending : null;
        }
    }

    /// <summary>How many questions are open, for the log and the tests.</summary>
    public int Open(DateTime nowUtc)
    {
        lock (_lock) return _pending.Values.Count(p => p.ExpiresUtc >= nowUtc);
    }

    private static string Key(string pilot, double frequencyHz) => $"{pilot}|{frequencyHz:0}";
}

/// <summary>
/// The name of each request, twice: as it goes into "did you request ...?", and as the bot says it
/// at the start of an answer so the pilot hears what was understood.
/// </summary>
public static class RequestNames
{
    private static readonly Dictionary<IntelRequestKind, (string Question, string? ReadBack)> Intel = new()
    {
        [IntelRequestKind.BogeyDope] = ("bogey dope", "Bogey dope"),
        [IntelRequestKind.Picture] = ("picture", "Picture"),
        [IntelRequestKind.Threat] = ("threat check", "Threat check"),
        // A threat circle's own confirmation names it already ("Threat circle active, 40 miles").
        [IntelRequestKind.ThreatCircleStart] = ("a threat circle", null),
        [IntelRequestKind.ThreatCircleCancel] = ("to cancel your threat circle", null),
        [IntelRequestKind.Declare] = ("declare", "Declare"),
        [IntelRequestKind.Spike] = ("spike", "Spike"),
        [IntelRequestKind.AlphaCheck] = ("alpha check", "Alpha check"),
        // The answer names the aircraft, which is the part worth hearing back.
        [IntelRequestKind.FriendlyPosition] = ("the position of a friendly", null),
    };

    private static readonly Dictionary<AirfieldRequestKind, (string Question, string? ReadBack)> Airfield = new()
    {
        [AirfieldRequestKind.RunwayInUse] = ("runway in use", "Runway in use"),
        [AirfieldRequestKind.Atis] = ("the ATIS", "ATIS"),
        [AirfieldRequestKind.Divert] = ("vectors to the nearest airfield", "Divert"),
        // The instruction itself starts with "taxi", which says what was asked for.
        [AirfieldRequestKind.TaxiRequest] = ("taxi to the runway", null),
        [AirfieldRequestKind.TaxiToParking] = ("taxi to parking", null),
        [AirfieldRequestKind.SayAgainTaxi] = ("the taxi instructions again", null),
    };

    public static string? Question(IntelRequestKind kind) => Intel.TryGetValue(kind, out var n) ? n.Question : null;
    public static string? Question(AirfieldRequestKind kind) => Airfield.TryGetValue(kind, out var n) ? n.Question : null;
    public static string? ReadBack(IntelRequestKind kind) => Intel.TryGetValue(kind, out var n) ? n.ReadBack : null;
    public static string? ReadBack(AirfieldRequestKind kind) => Airfield.TryGetValue(kind, out var n) ? n.ReadBack : null;

    /// <summary>Every request kind that has names - for the test that holds this list to the enums.</summary>
    public static IEnumerable<IntelRequestKind> NamedIntelKinds => Intel.Keys;
    public static IEnumerable<AirfieldRequestKind> NamedAirfieldKinds => Airfield.Keys;

    /// <summary>
    /// Puts what was understood in front of the answer: "Bogey dope. Bogey, BRAA two seven zero ...".
    /// Left alone when the answer already starts with the whole name ("Alpha check, bullseye ...") -
    /// saying it twice is not a read-back, it is a stutter. Only the whole name counts: "Bogey, BRAA"
    /// does not say "bogey dope", and "Threat, bearing" does not say "threat check".
    /// </summary>
    public static string WithReadBack(bool enabled, string? label, string reply)
    {
        if (!enabled || string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(reply)) return reply;

        if (Regex.IsMatch(reply.TrimStart(), @"^" + Regex.Escape(label.Trim()) + @"\b", RegexOptions.IgnoreCase))
            return reply;

        return $"{label}. {reply}";
    }
}
