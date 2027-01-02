using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Darkstar;

/// <summary>One monitored radio: a frequency, its modulation, and optionally its own wake word/callsign.</summary>
public sealed class RadioConfig
{
    /// <summary>Frequency in Hz, e.g. 251000000 for 251.000 MHz.</summary>
    public double FrequencyHz { get; set; } = 251_000_000;

    /// <summary>"AM" or "FM".</summary>
    public string Modulation { get; set; } = "AM";

    /// <summary>
    /// Wake word for this specific radio (Vosk keyword). Leave empty to use the global
    /// VoskKeyword - for a tower the TowerKeyword - for this radio instead. Lets different radios respond to different callsigns,
    /// e.g. "Overlord" on the AWACS frequency and "Texaco" on the tanker frequency.
    /// </summary>
    public string Keyword { get; set; } = "";

    /// <summary>
    /// Further spellings that also count as this radio's wake word - see
    /// <see cref="AppConfig.VoskKeywordVariants"/> for what they are for and how to find them.
    ///
    /// Inheritance follows the word, not the radio: a radio using the global wake word also uses
    /// the global variants, while a radio with its own <see cref="Keyword"/> starts from nothing.
    /// Otherwise a tanker on "Texaco" would begin answering to "oberlord" because that variant was
    /// configured globally for the AWACS - which is close to impossible to spot in a log.
    /// </summary>
    public List<string> KeywordVariants { get; set; } = new();

    /// <summary>
    /// The transmit key is enough on this radio: a transmission without the wake word is
    /// transcribed as well, and answered when it holds a request the bot knows, a fixed phrase or
    /// the callsign - see <see cref="KeyedRequest"/>.
    ///
    /// For a frequency of the bot's own. The wake word goes through a small offline model, and no
    /// spelling list makes up for a voice it cannot follow; the transcription engine is far better
    /// and gets the last word here. Off by default because of what it costs: with Gemini, every
    /// transmission on the frequency goes to Google and counts against the quota, other people's
    /// conversations included.
    /// </summary>
    public bool AnswerWithoutWakeWord { get; set; }

    /// <summary>
    /// Callsign this radio identifies itself with in replies. Leave empty to use the global
    /// BotCallsign for this radio instead. Usually matches Keyword above (the wake word and the
    /// callsign are typically the same word).
    /// </summary>
    public string Callsign { get; set; } = "";

    /// <summary>
    /// TTS voice for this radio's replies. Leave empty to use the global <c>VoiceName</c>,
    /// for a tower <c>TowerVoiceName</c>.
    ///
    /// This is what makes several radios sound like several people rather than one bot on three
    /// frequencies: the AWACS, the tanker and the tower each get their own voice. The name has to
    /// match exactly what DCS-SR-ExternalAudio.exe reports - the config editor lists them on CH4,
    /// and a name it doesn't know fails silently, with nothing but no audio to show for it.
    /// </summary>
    public string Voice { get; set; } = "";

    /// <summary>
    /// Whether this radio answers tactical requests - bogey dope, picture, threat check and the
    /// threat circle.
    ///
    /// null (the default) means "whatever DcsIntelEnabled says", which is how every existing
    /// configuration behaved before this setting existed. true and false decide it for this radio
    /// alone, letting one frequency be the AWACS and another the tower - the way a real radio
    /// plan splits them up. The global switch is still the master: false there means off
    /// everywhere, whatever a radio asks for.
    /// </summary>
    public bool? AnswerTacticalRequests { get; set; }

    /// <summary>
    /// Whether this radio answers airfield requests - "runway in use" and ATIS.
    /// Same three-way meaning as <see cref="AnswerTacticalRequests"/>.
    /// </summary>
    public bool? AnswerAirfieldRequests { get; set; }

    /// <summary>
    /// Whether this radio tells pilots where other players are.
    /// Same three-way meaning as <see cref="AnswerTacticalRequests"/>.
    ///
    /// Its own setting rather than part of the tactical role, because it is a different kind of
    /// decision: the tactical replies are about the enemy, this one is about the people on your own
    /// side. A server may well want it on one squadron frequency and nowhere else.
    /// </summary>
    public bool? AnswerFriendlyPositionRequests { get; set; }

    /// <summary>Resolves a three-way radio setting against the global master switch.</summary>
    public static bool Answers(bool? perRadio, bool globallyEnabled) => globallyEnabled && (perRadio ?? true);

    /// <summary>How this radio's role reads in the startup log.</summary>
    public string DescribeRole(bool tacticalGloballyOn, bool airfieldGloballyOn,
        bool friendlyGloballyOn = false)
    {
        var parts = new List<string>();
        if (Answers(AnswerTacticalRequests, tacticalGloballyOn)) parts.Add("tactical");
        if (Answers(AnswerAirfieldRequests, airfieldGloballyOn)) parts.Add("airfield");
        if (Answers(AnswerFriendlyPositionRequests, friendlyGloballyOn)) parts.Add("friendly positions");
        return parts.Count == 0 ? "phrases/Gemini only" : string.Join(" + ", parts);
    }
}

public sealed class AppConfig
{
    /// <summary>
    /// Global logging kill switch. When false, NOTHING is logged anymore (neither console nor
    /// file) - saves I/O and some CPU time. Should stay on for normal operation, relevant e.g.
    /// for performance-critical continuous operation where every saved I/O counts.
    /// </summary>
    public bool LoggingEnabled { get; set; } = true;

    /// <summary>
    /// When true: also shows verbose/raw log messages on the console (every UDP packet,
    /// raw TCP JSON lines, volume readings, ...). When false (default), the console stays
    /// compact and only shows the essential events - the full details are still ALWAYS
    /// written to the log file under logs/, regardless of this setting.
    /// </summary>
    public bool DebugLogging { get; set; } = false;

    /// <summary>
    /// Master switch for Discord status notifications (bot started, SRS connection lost/
    /// restored, shutdown). Default false - notifications are entirely opt-in. When true,
    /// DiscordWebhookUrl must also be set to a valid webhook URL.
    /// </summary>
    public bool DiscordEnabled { get; set; } = false;

    /// <summary>
    /// Discord webhook URL for status notifications. Only used when DiscordEnabled is true.
    /// Create one in Discord under a channel's Settings -> Integrations -> Webhooks -> New Webhook.
    /// </summary>
    public string DiscordWebhookUrl { get; set; } = "";

    public string SrsHost { get; set; } = "127.0.0.1";
    public int SrsPort { get; set; } = 5002;

    /// <summary>
    /// Legacy single-frequency setting. Still supported for backward compatibility - if
    /// "Radios" below is left empty, the bot builds a single-radio list from FrequencyHz +
    /// Modulation automatically. Once you add entries to "Radios", these two fields are ignored.
    /// </summary>
    public double FrequencyHz { get; set; } = 251_000_000;

    /// <summary>See FrequencyHz - legacy single-radio fallback, ignored once "Radios" has entries.</summary>
    public string Modulation { get; set; } = "AM";

    /// <summary>
    /// The radios (frequency + modulation pairs) the bot monitors simultaneously. Each one gets
    /// its own independent hotword detector, recording state, and reply channel - a hotword said
    /// on one frequency doesn't affect the others. Leave empty to fall back to the legacy single
    /// FrequencyHz/Modulation fields above. Keyword/Callsign are optional per radio (fall back to
    /// VoskKeyword/BotCallsign below if left empty). Example with two radios, each with its own identity:
    /// "Radios": [ { "FrequencyHz": 251000000, "Modulation": "AM", "Keyword": "Overlord", "Callsign": "Overlord" },
    ///             { "FrequencyHz": 127500000, "Modulation": "AM", "Keyword": "Texaco", "Callsign": "Texaco" } ]
    /// </summary>
    public List<RadioConfig> Radios { get; set; } = new();

    public string ClientName { get; set; } = "DARKSTAR";

    /// <summary>Callsign the bot uses to identify itself in its replies, e.g. "Overlord".</summary>
    public string BotCallsign { get; set; } = "Overlord";

    /// <summary>
    /// Separator used to parse the pilot's callsign out of their SRS player name, e.g. with the
    /// default "|": a player named "Enfield 1-1 | maverick" is addressed as "Enfield 1-1" in
    /// replies - the part after the separator (typically the player's real name/handle) is
    /// ignored entirely. If the separator isn't found in a given player's name, the full name is
    /// used as-is, so players not following this naming convention still get addressed normally.
    /// </summary>
    public string PlayerNameCallsignSeparator { get; set; } = "|";

    /// <summary>
    /// Master switch for the DCS-gRPC connection (real mission data - bogey dope, picture,
    /// bullseye calls, etc.). Default false - not used yet by the reply pipeline itself, this is
    /// currently only wired up for the GUI's connection test. Enable once you actually start
    /// building features on top of it.
    /// </summary>
    public bool DcsGrpcEnabled { get; set; } = false;

    /// <summary>Address of the DCS-gRPC server, e.g. "http://127.0.0.1:50051". Must include the http:// scheme.</summary>
    public string DcsGrpcAddress { get; set; } = "http://127.0.0.1:50051";

    /// <summary>
    /// The DCS installation on this machine, for the taxi networks DCS keeps under
    /// Mods\terrains\&lt;map&gt;\AirfieldsTaxiways (see TaxiNetwork). Empty = found automatically: what
    /// the chat bridge hook reported, then the registry, Steam and the usual folders (DcsInstall).
    /// Set it when the bot runs as a service and finds nothing, or to pick one of several copies.
    /// </summary>
    public string DcsInstallFolder { get; set; } = "";

    /// <summary>Only needed if DCS-gRPC has authentication enabled on the server (GRPC.authorization_required). Leave empty otherwise.</summary>
    public string DcsGrpcApiKey { get; set; } = "";

    /// <summary>
    /// Lets the bot answer tactical requests ("bogey dope", "picture", "threat") from live
    /// mission data instead of from phrases.json/Gemini. Requires DcsGrpcEnabled and a running
    /// DCS-gRPC server. Default false.
    /// </summary>
    public bool DcsIntelEnabled { get; set; } = false;

    /// <summary>
    /// Name (as in the mission editor) of the unit whose sensors decide what the bot may report -
    /// typically an AI AWACS. Only contacts that unit's group actually detects are reported.
    /// Leave empty to always use plain mission data instead ("god's eye": every hostile aircraft,
    /// detected or not). NOTE: DCS only fills the detection table for AI-controlled units, so a
    /// player-flown AWACS reports nothing - the bot then falls back to mission data as well.
    /// </summary>
    public string DcsIntelAwacsUnitName { get; set; } = "";

    /// <summary>
    /// Where hostile contacts may come from. One of:
    ///
    ///   "AwacsThenMissionData" (default) - use the AWACS unit's sensors, but fall back to plain
    ///       mission data when no unit is configured, the unit doesn't exist, the call fails, or
    ///       its detection table is empty. Never silently reports a clean picture, at the price of
    ///       quietly giving god's-eye information while the AWACS sees nothing.
    ///
    ///   "AwacsOnly" - report strictly what the configured unit detects; "detects nothing" is
    ///       answered as a clean picture. God's eye is never used. Needs DcsIntelAwacsUnitName to
    ///       be set, and note that DCS only fills the detection table for AI-controlled units - a
    ///       player-flown AWACS will always look blind in this mode.
    ///
    ///   "MissionDataOnly" - always use plain mission data and ignore DcsIntelAwacsUnitName.
    ///
    /// Anything else is treated as the default, with a warning in the log.
    /// </summary>
    public string DcsIntelContactSource { get; set; } = "AwacsThenMissionData";

    /// <summary>Contacts further away than this (in nautical miles) are not reported. 0 disables the limit.</summary>
    public double DcsIntelMaxRangeNm { get; set; } = 120;

    /// <summary>How many hostile groups a "picture" call reports at most before summarizing the rest.</summary>
    public int DcsIntelMaxGroups { get; set; } = 3;

    /// <summary>
    /// Report magnetic bearings (what the pilot reads on their instruments) instead of true
    /// bearings. Uses the map's magnetic declination from DCS-gRPC.
    /// </summary>
    public bool DcsIntelMagneticBearings { get; set; } = true;

    /// <summary>Include hostile helicopters, not just fixed-wing aircraft.</summary>
    public bool DcsIntelIncludeHelicopters { get; set; } = true;

    /// <summary>
    /// Keep every aircraft's position current with DCS-gRPC's unit stream (MissionService.StreamUnits)
    /// instead of reading the hostile side group by group for every request and threat circle sweep.
    /// Answers come without waiting for the mission; while the stream starts up or is down, the bot
    /// reads per request as before. Not used with DcsIntelContactSource=AwacsOnly.
    /// </summary>
    public bool DcsIntelLiveUnitStream { get; set; } = true;

    /// <summary>
    /// How often DCS-gRPC looks at the moving aircraft for the stream, 1 to 10 s. Parked ones are
    /// looked at less often, at least every 10 s. Lower is fresher and more work for the DCS server.
    /// </summary>
    public int DcsIntelLiveUnitPollSeconds { get; set; } = 2;

    /// <summary>
    /// Name the contact's aircraft/helicopter type in replies ("type MiG-29"). DCS type ids carry
    /// variant suffixes that are meaningless on the radio ("F-16C_50"), so everything from the
    /// first underscore on is dropped before speaking. In a picture call, a group flying more
    /// than one type is announced as "mixed, lead &lt;type&gt;".
    /// </summary>
    public bool DcsIntelSayContactType { get; set; } = true;

    /// <summary>
    /// Paces the spoken tactical replies so the numbers stay intelligible: bearings get a comma
    /// between their digits (every TTS engine pauses briefly at a comma, instead of running
    /// "zeroninerzero" together), and ranges, altitudes and counts are spelled out as words
    /// ("thirty five miles" rather than a rattled-off "35"). Turn it off for the terser,
    /// faster-sounding phrasing.
    /// </summary>
    public bool DcsIntelSlowSpeech { get; set; } = true;

    /// <summary>Per-call timeout in seconds for the DCS-gRPC queries behind a tactical reply.</summary>
    public int DcsIntelTimeoutSeconds { get; set; } = 5;

    /// <summary>Phrases (case-insensitive, matched anywhere in the transmission) that request the nearest hostile contact with full BRAA.</summary>
    public List<string> DcsIntelBogeyDopeTriggers { get; set; } = new()
    {
        "bogey dope", "bogie dope", "bogey dobe", "boogie dope", "nearest bandit", "closest contact"
    };

    /// <summary>Phrases that request an overview of the hostile air picture.</summary>
    public List<string> DcsIntelPictureTriggers { get; set; } = new()
    {
        "picture", "request picture", "say picture"
    };

    /// <summary>Phrases that request a short "anything near me?" answer.</summary>
    public List<string> DcsIntelThreatTriggers { get; set; } = new()
    {
        // "thread" is what a transcriber reliably hears for "threat" - same vowel, and "thread"
        // is the commoner English word, so the language model prefers it. Shipped as variants
        // for the same reason "boogie dope" is: the pilot said it correctly and should not have
        // to say it twice. Reported from a live mission, not guessed at.
        "threat check", "any threats", "threats",
        "thread check", "any threads", "threads"
    };

    /// <summary>
    /// Phrases that ask what sits at a named point: "declare bullseye zero three zero for four
    /// five". The answer is hostile, friendly, furball, neutral or clean.
    /// </summary>
    public List<string> DcsIntelDeclareTriggers { get; set; } = new()
    {
        "declare"
    };

    /// <summary>
    /// Phrases that report a radar warning on a bearing: "spike two seven zero". The answer names
    /// what is out there, including "buddy spike" when it is one of our own.
    /// </summary>
    public List<string> DcsIntelSpikeTriggers { get; set; } = new()
    {
        "spike", "spiked", "nails"
    };

    /// <summary>
    /// Phrases that ask for a steer to the nearest airfield: "vector to nearest", "divert".
    /// Answered with bearing, range and the field's elevation - never a TACAN channel or a tower
    /// frequency, because DCS-gRPC does not expose those and inventing them is worse than
    /// leaving them out.
    /// </summary>
    public List<string> DcsAirfieldVectorTriggers { get; set; } = new()
    {
        "vector to nearest", "nearest airfield", "closest airfield", "divert", "vector home"
    };

    /// <summary>
    /// Phrases that force positions to be given from the bullseye even when the bot could give
    /// BRAA from the pilot's own aircraft (e.g. "bogey dope bullseye").
    /// </summary>
    public List<string> DcsIntelBullseyeTriggers { get; set; } = new() { "bullseye" };

    /// <summary>How many airfields a divert call offers. One is the answer; three gives a choice.</summary>
    public int DcsAirfieldVectorCount { get; set; } = 2;

    /// <summary>
    /// Phrases a pilot uses to come on station, and to leave it. Checking in is a courtesy on a
    /// real net; here it also decides who gets spoken to unprompted, if
    /// <see cref="DcsIntelCheckInGatesCalls"/> is on.
    /// </summary>
    public List<string> DcsIntelCheckInTriggers { get; set; } = new()
    {
        "check in", "checking in", "on station"
    };

    /// <summary>Phrases a pilot uses to go off station.</summary>
    public List<string> DcsIntelCheckOutTriggers { get; set; } = new()
    {
        "check out", "checking out", "off station", "returning to base"
    };

    /// <summary>
    /// When true, the bot only makes unprompted calls - threat circle warnings - to pilots who
    /// have checked in. Off by default: a pilot who never learns the phrase would otherwise lose
    /// a warning they used to get, and silently.
    /// </summary>
    public bool DcsIntelCheckInGatesCalls { get; set; } = false;

    /// <summary>Phrases that ask for the last reply again.</summary>
    public List<string> DcsIntelSayAgainTriggers { get; set; } = new()
    {
        "say again", "repeat last", "repeat that"
    };

    /// <summary>What a pilot hears when they check in.</summary>
    public string DcsIntelCheckInReply { get; set; } = "{pilot}, radar contact, cleared into the area.";

    /// <summary>What a pilot hears when they check out.</summary>
    public string DcsIntelCheckOutReply { get; set; } = "{pilot}, radar service terminated, good day.";

    /// <summary>What a pilot hears when there is nothing to repeat.</summary>
    public string DcsIntelNothingToRepeatReply { get; set; } = "Negative, nothing to repeat.";

    /// <summary>
    /// Lets a pilot request a standing threat watch ("Overlord, threat circle forty miles"): the
    /// bot then keeps checking a circle of that radius around the pilot's own aircraft - it moves
    /// with them - and warns them on the same frequency as soon as a hostile aircraft or
    /// helicopter enters it. Each contact is reported at most once per circle.
    /// </summary>
    public bool DcsIntelThreatCircleEnabled { get; set; } = true;

    /// <summary>Radius used when the pilot doesn't name one in the request, in nautical miles.</summary>
    public double DcsIntelThreatCircleDefaultRadiusNm { get; set; } = 40;

    /// <summary>Upper limit for a requested radius, in nautical miles.</summary>
    public double DcsIntelThreatCircleMaxRadiusNm { get; set; } = 150;

    /// <summary>
    /// Seconds between two sweeps of all active circles. Every sweep costs one set of DCS-gRPC
    /// queries per circle, so don't set this too low on a busy server.
    /// </summary>
    public int DcsIntelThreatCirclePollSeconds { get; set; } = 15;

    /// <summary>A circle ends automatically after this many minutes, so a forgotten one can't run forever.</summary>
    public int DcsIntelThreatCircleDurationMinutes { get; set; } = 30;

    /// <summary>How many pilots can have a circle running at the same time.</summary>
    public int DcsIntelThreatCircleMaxActive { get; set; } = 8;

    /// <summary>
    /// How many warnings one sweep may transmit per circle. A whole package entering at once
    /// would otherwise occupy the frequency; the remaining contacts are reported on the
    /// following sweeps instead of being dropped.
    /// </summary>
    public int DcsIntelThreatCircleMaxAlertsPerSweep { get; set; } = 2;

    /// <summary>
    /// "Merged": said when a hostile jet comes within <see cref="DcsIntelThreatCircleMergedRangeNm"/>
    /// of a pilot with a circle. Once per contact, at most every 30 seconds, never for helicopters.
    /// </summary>
    public bool DcsIntelThreatCircleMergedCalls { get; set; } = true;

    /// <summary>How close a hostile jet has to be for "merged" - the same visual arena. 0.5 to 10 NM.</summary>
    public double DcsIntelThreatCircleMergedRangeNm { get; set; } = 3;

    /// <summary>
    /// "Faded": said when a contact the pilot was warned about has been off the scope for
    /// <see cref="DcsIntelThreatCircleFadedSeconds"/>. Radar contact lost - not a kill.
    /// </summary>
    public bool DcsIntelThreatCircleFadedCalls { get; set; } = true;

    /// <summary>How long a contact must be gone before it is called faded. 10 to 600 s.</summary>
    public int DcsIntelThreatCircleFadedSeconds { get; set; } = 30;

    /// <summary>
    /// "Splash one MiG-29": said when a contact the pilot was warned about is destroyed, and
    /// "Good kill, splash one ..." when the pilot shot down a hostile aircraft themselves. From
    /// DCS-gRPC's kill, crash and dead events.
    /// </summary>
    public bool DcsIntelThreatCircleSplashCalls { get; set; } = true;

    /// <summary>
    /// With a hostile jet this close, the circle is swept every
    /// <see cref="DcsIntelThreatCircleClosePollSeconds"/> instead of every
    /// <see cref="DcsIntelThreatCirclePollSeconds"/> - otherwise a merge falls between two sweeps.
    /// </summary>
    public double DcsIntelThreatCircleCloseRangeNm { get; set; } = 10;

    /// <summary>Seconds between sweeps while a jet is inside the close range. 2 to 60.</summary>
    public int DcsIntelThreatCircleClosePollSeconds { get; set; } = 3;

    /// <summary>Phrases that start a threat circle. A number in the same transmission sets the radius.</summary>
    public List<string> DcsIntelThreatCircleTriggers { get; set; } = new()
    {
        "threat circle", "threat ring", "set threat circle",
        "thread circle", "thread ring", "set thread circle"
    };

    /// <summary>Phrases that cancel the pilot's own threat circle. Checked before the start triggers.</summary>
    public List<string> DcsIntelThreatCircleCancelTriggers { get; set; } = new()
    {
        "cancel threat circle", "stop threat circle", "threat circle off", "cancel threat ring",
        "cancel thread circle", "stop thread circle", "thread circle off", "cancel thread ring"
    };

    /// <summary>Spoken when a circle could not be set up because the pilot's aircraft wasn't found.</summary>
    public string DcsIntelThreatCircleNoPilotReply { get; set; } =
        "Unable to set the threat circle, cannot locate your aircraft.";

    /// <summary>Spoken when the maximum number of simultaneous circles is already in use.</summary>
    public string DcsIntelThreatCircleBusyReply { get; set; } =
        "Unable, too many threat circles active at the moment.";

    /// <summary>Spoken when a circle was cancelled.</summary>
    public string DcsIntelThreatCircleCancelledReply { get; set; } = "Threat circle cancelled.";

    /// <summary>Spoken when a cancel request comes in but nothing is running for that pilot.</summary>
    public string DcsIntelThreatCircleNoneActiveReply { get; set; } = "No threat circle active for you.";

    /// <summary>
    /// Phrases that ask for the pilot's own position from the bullseye. Deliberately does NOT
    /// include the bare word "bullseye", which already means "give me the answer in bullseye
    /// format" via DcsIntelBullseyeTriggers - the two would fight over the same transmission.
    /// </summary>
    public List<string> DcsIntelAlphaCheckTriggers { get; set; } = new()
    {
        "alpha check", "position check", "say my position"
    };

    /// <summary>
    /// Reply when the bot cannot work out where the pilot is - it has no unit for them, so there
    /// is no position to give. The same situation a "no contact" radio check reports.
    /// </summary>
    public string DcsIntelNoPositionReply { get; set; } = "Negative, no radar contact on you.";

    // ----- Friendly position ("where is Springfield 2-1?") ----------------------------------

    /// <summary>
    /// Whether the bot tells one pilot where another one is.
    ///
    /// OFF BY DEFAULT ON PURPOSE. On a PvP server a bot that reads out any player's position on
    /// request changes how the server plays, and that is the owner's call rather than something to
    /// enable on their behalf. Only human players in the caller's own coalition are ever reported,
    /// and a caller whose coalition is unknown is refused outright - see <see cref="FriendlyPosition"/>.
    /// </summary>
    public bool DcsIntelFriendlyPositionEnabled { get; set; } = false;

    /// <summary>
    /// Phrases asking where a friendly is. Whatever follows the phrase is taken as the aircraft
    /// being asked about, so these read naturally at the front of that: "where is Springfield 2-1".
    /// </summary>
    public List<string> DcsIntelFriendlyPositionTriggers { get; set; } = new()
    {
        "where is", "where's", "position of", "say position of", "posit on", "locate"
    };

    /// <summary>
    /// Reply when the named pilot could not be found. <c>{pilot}</c> is replaced with the name as
    /// the caller said it - repeating it back is what tells them it was a name problem rather than
    /// the aircraft being gone.
    /// </summary>
    public string DcsIntelFriendlyNotFoundReply { get; set; } = "Negative, no contact on {pilot}.";

    /// <summary>
    /// Reply when the request named nobody at all ("Overlord, where is he?"). A different
    /// situation from a name that can't be found, and a different answer.
    /// </summary>
    public string DcsIntelFriendlyNoNameReply { get; set; } = "Say again, which aircraft?";

    /// <summary>
    /// Reply when the caller's own coalition is unknown, so the request is refused. Reached by a
    /// spectator, or by somebody not in the SRS client list.
    /// </summary>
    public string DcsIntelFriendlyNoCoalitionReply { get; set; } =
        "Negative, unable to identify your coalition.";

    /// <summary>
    /// Whether the friendly's own heading is included, which is what a pilot trying to rejoin
    /// actually needs - where they are is only half of it.
    /// </summary>
    public bool DcsIntelFriendlySayHeading { get; set; } = true;

    // ----- High value ground targets ("high value target near waypoint three") ----------------

    /// <summary>
    /// Whether the bot names a ground target with its coordinates, near the pilot, near a waypoint
    /// of their flight plan, or along it.
    ///
    /// OFF BY DEFAULT ON PURPOSE. DCS-gRPC sees every unit, not what anybody has scouted, so this
    /// tells pilots exactly what the mission maker decides they may know: groups and static objects
    /// whose names start with one of <see cref="DcsTargetNamePrefixes"/>, and - with
    /// <see cref="DcsTargetIncludeSamSites"/> - SAM sites. Never aircraft: those are the threat
    /// circle's and the picture's. See <see cref="GroundTargets"/>.
    /// </summary>
    public bool DcsTargetEnabled { get; set; } = false;

    /// <summary>
    /// Phrases asking for a target. "Near waypoint three" or "steerpoint three" in the same call
    /// looks near that waypoint, <see cref="DcsTargetRouteTriggers"/> along the whole flight plan,
    /// anything else near the pilot.
    /// </summary>
    public List<string> DcsTargetTriggers { get; set; } = new()
    {
        "high value target", "hvt", "ground target", "target near", "sam site near"
    };

    /// <summary>Phrases in the same call that ask along the flight plan instead of near the pilot.</summary>
    public List<string> DcsTargetRouteTriggers { get; set; } = new()
    {
        "on my route", "along my route", "on route", "on my flight plan"
    };

    /// <summary>
    /// Names the mission maker marks targets with: a ground group or static object whose name
    /// starts with one of these (any case) can be asked for. Empty: only SAM sites.
    /// </summary>
    public List<string> DcsTargetNamePrefixes { get; set; } = new() { "HVT-", "HVT_", "HVT " };

    /// <summary>
    /// Whether SAM sites count as targets without being marked: any ground group with a launcher of
    /// a known SAM system (<see cref="GroundTargets.SamSystems"/>, plus <see cref="DcsTargetExtraSamTypes"/>).
    /// The one target reported is the one with the longest reach - the most dangerous.
    /// </summary>
    public bool DcsTargetIncludeSamSites { get; set; } = true;

    /// <summary>
    /// SAM launchers the built-in list does not know - units from asset packs. Each entry
    /// "DCS type name=NATO name=reach in NM", e.g. "CHAP_TorM2=SA-15C=8". The reach decides which
    /// of several targets is reported.
    /// </summary>
    public List<string> DcsTargetExtraSamTypes { get; set; } = new();

    /// <summary>How far from the pilot "near me" looks, in NM.</summary>
    public double DcsTargetNearMeRadiusNm { get; set; } = 30;

    /// <summary>How far from a waypoint "near waypoint three" and "on my route" look, in NM.</summary>
    public double DcsTargetNearWaypointRadiusNm { get; set; } = 10;

    /// <summary>
    /// The coordinate format per aircraft type, each "DCS type=DMS|DDM|MGRS". Types not listed get
    /// <see cref="DcsTargetDefaultCoordinateFormat"/>.
    /// </summary>
    public List<string> DcsTargetCoordinateFormats { get; set; } = new()
    {
        "A-10A=MGRS", "A-10C=MGRS", "A-10C_2=MGRS", "AH-64D_BLK_II=MGRS", "OH58D=MGRS", "SA342M=MGRS",
        "F-16C_50=DDM", "FA-18C_hornet=DDM", "F-15ESE=DDM", "F-14B=DDM", "F-14A-135-GR=DDM",
        "AV8BNA=DMS", "M-2000C=DDM", "JF-17=DDM", "Ka-50=DMS", "Ka-50_3=DMS", "Mi-24P=DMS"
    };

    /// <summary>DMS, DDM or MGRS for aircraft types not in <see cref="DcsTargetCoordinateFormats"/>.</summary>
    public string DcsTargetDefaultCoordinateFormat { get; set; } = "DDM";

    /// <summary>Whether the coordinates also go on screen for the asking flight, to read them off rather than copy them down.</summary>
    public bool DcsTargetSendText { get; set; } = true;

    /// <summary>Whether a read-only F10 map mark goes on the target, for the asking flight only. Replaced by their next one.</summary>
    public bool DcsTargetMarkOnMap { get; set; } = true;

    /// <summary>Reply when no target is known in the area asked about.</summary>
    public string DcsTargetNoneReply { get; set; } = "Negative, no high value ground targets known there.";

    /// <summary>
    /// Reply when the flight plan is needed but could not be read - no route for the pilot's group,
    /// or Eval refused by the DCS-gRPC server (the route comes from the mission through it).
    /// </summary>
    public string DcsTargetNoRouteReply { get; set; } = "Unable, your flight plan is not available.";

    // ----- One tower per airfield, and telling the pilots about it --------------------------

    /// <summary>
    /// Which frequencies generated towers get: "VHF" or "UHF", the airfield's own in DCS from the
    /// airfield charts (<see cref="AirfieldChartBook"/>) - the ones on every kneeboard - or
    /// "Invented", numbered from <see cref="TowerPlanBaseMHz"/>. Where that one is taken or
    /// missing, the airfield's own frequency in the other band comes next, then an invented one.
    /// </summary>
    public string TowerPlanFrequencies { get; set; } = "VHF";

    /// <summary>
    /// Lowest invented frequency of the generated tower plan, in MHz. The towers are numbered upwards
    /// from here in steps of <see cref="TowerPlanStepMHz"/>.
    ///
    /// Pick a range your mission does not already use for something else, and leave
    /// <see cref="AnnounceFrequenciesEnabled"/> on, because this is the only place the pilots can
    /// learn an invented frequency.
    /// </summary>
    public double TowerPlanBaseMHz { get; set; } = 133.000;

    /// <summary>Spacing between generated tower frequencies, in MHz.</summary>
    public double TowerPlanStepMHz { get; set; } = 0.500;

    /// <summary>Modulation for generated towers. Airfield traffic is AM in practice.</summary>
    public string TowerPlanModulation { get; set; } = "AM";

    /// <summary>
    /// Appended to the airfield name to form the callsign, e.g. "Batumi" + " Tower". Empty uses the
    /// bare airfield name.
    /// </summary>
    public string TowerPlanCallsignSuffix { get; set; } = "Tower";

    /// <summary>
    /// Whether the bot writes its frequencies into the running mission at startup - F10 map markers
    /// and one on-screen message.
    ///
    /// On by default, unlike the other things that reach into a mission: the generated tower
    /// frequencies exist nowhere else, so without this the bot is a radio service nobody can find.
    /// It writes marks and one text message and nothing else; both are switchable below.
    /// </summary>
    public bool AnnounceFrequenciesEnabled { get; set; } = true;

    /// <summary>One F10 marker per airfield, naming the tower that serves it. The durable half.</summary>
    public bool AnnounceFrequenciesMarkers { get; set; } = true;

    /// <summary>One on-screen message at startup, for whoever is already flying. The transient half.</summary>
    public bool AnnounceFrequenciesMessage { get; set; } = true;

    /// <summary>How long that message stays on screen, in seconds.</summary>
    public int AnnounceFrequenciesMessageSeconds { get; set; } = 20;

    // ----- Greeting a pilot who tunes in ----------------------------------------------------

    /// <summary>
    /// Whether the bot says hello when a pilot tunes onto one of its frequencies, naming the channel
    /// and where the tactical radio is.
    ///
    /// Off by default, and the reason is worth knowing: SRS has no unicast, so this goes to EVERYONE
    /// on the frequency. It is throttled hard (once per client per frequency for the whole session,
    /// plus a minimum gap per frequency), but on a busy server it is still the bot talking without
    /// being asked. Turn it on when the generated tower frequencies are new to your pilots, and off
    /// again once they know them.
    /// </summary>
    public bool TuneInGreetingEnabled { get; set; } = false;

    /// <summary>
    /// What to say. <c>{pilot}</c> is the caller's name, <c>{callsign}</c> the channel they reached,
    /// <c>{tactical}</c> the radios that answer tactical requests - the Overlord frequencies - and
    /// <c>{wakeword}</c> what to say on this channel: "my callsign" where that is the wake word.
    /// An empty placeholder leaves no gap or dangling punctuation behind.
    /// </summary>
    public string TuneInGreetingText { get; set; } =
        "{pilot}, {callsign}. {tactical} Say {wakeword} to be heard.";

    /// <summary>
    /// Minimum seconds between greetings on the same frequency, so a flight of four checking in
    /// together hears one and not four.
    /// </summary>
    public double TuneInGreetingGapSeconds { get; set; } = 90;

    // ----- Tower calls on takeoff and landing ---------------------------------------------------

    /// <summary>
    /// Whether the tower speaks up by itself when a pilot takes off or lands at its airfield:
    /// "airborne, contact Overlord" and "welcome back". Needs DCS-gRPC (the takeoff and landing
    /// events come from there) and a radio answering airfield requests - see TowerCalls for which
    /// tower speaks and the rules that keep it quiet (human pilots only, only when SRS shows them
    /// on the tower's frequency, no welcome for a touch-and-go).
    ///
    /// Off by default for the same reason as the tune-in greeting: SRS has no unicast, and this is
    /// the bot talking without being asked.
    /// </summary>
    public bool TowerCallsEnabled { get; set; } = false;

    /// <summary>
    /// What the tower says when a pilot is airborne. <c>{pilot}</c>, <c>{tower}</c>, and
    /// <c>{handoff}</c> - "Contact Overlord on two five one decimal zero." when exactly one radio
    /// answers tactical requests, nothing otherwise. Empty = no departure calls.
    /// </summary>
    public string TowerDepartureText { get; set; } = "{pilot}, {tower}, airborne. {handoff} Good day.";

    /// <summary>
    /// What the tower says a few seconds after a pilot has landed (not after a touch-and-go).
    /// <c>{pilot}</c> and <c>{tower}</c>. Empty = no welcome.
    /// </summary>
    public string TowerArrivalText { get; set; } = "{pilot}, {tower}, welcome back. Vacate the runway when able, taxi to parking.";

    // ----- Rate limiting --------------------------------------------------------------------

    /// <summary>
    /// How many requests one pilot may make inside <see cref="RateLimitWindowSeconds"/>. Zero or
    /// less switches the limit off.
    ///
    /// Every transmission costs a Gemini call and occupies the frequency while the reply is spoken,
    /// so one pilot repeating the wake word - bored, annoyed that they were misheard, or with a
    /// stuck transmit key feeding cockpit noise - can exhaust the quota for everybody and keep the
    /// channel busy at the same time. Six in two minutes is generous for real radio work and still
    /// catches that.
    /// </summary>
    public int RateLimitMaxRequests { get; set; } = 6;

    /// <summary>
    /// Length of the sliding window the requests are counted in. A window rather than a pause after
    /// each request, so a pilot asking three things in quick succession and then flying for ten
    /// minutes is never held up.
    /// </summary>
    public double RateLimitWindowSeconds { get; set; } = 120;

    /// <summary>
    /// Said once when a pilot goes over the limit. <c>{pilot}</c> and <c>{seconds}</c> are filled
    /// in. Further transmissions while they are still over it get no reply at all - being told
    /// repeatedly would occupy exactly the frequency the limit is meant to protect.
    ///
    /// Empty means never say anything, which is not recommended: a bot that silently stops
    /// answering is indistinguishable from a broken one, and the pilot's next move is to transmit
    /// more.
    /// </summary>
    public string RateLimitReply { get; set; } = "{pilot}, standby, working other traffic.";

    // ----- Radio check ----------------------------------------------------------------------

    /// <summary>
    /// Answers "radio check" on every radio, whatever else that radio is configured for. A radio
    /// check is the most basic thing a radio does, so it is deliberately NOT tied to the tactical
    /// or airfield role, and it works without DCS-gRPC at all.
    ///
    /// With mission data available it also says whether the bot can actually see the pilot on
    /// scope, which is the quickest way for a pilot to find out that their SRS name and their DCS
    /// name don't match - the failure that otherwise silently turns BRAA calls into bullseye calls.
    /// </summary>
    public bool RadioCheckEnabled { get; set; } = true;

    /// <summary>Phrases that count as a radio check.</summary>
    public List<string> RadioCheckTriggers { get; set; } = new()
    {
        "radio check", "comm check", "how do you read", "how do you hear me"
    };

    /// <summary>Reply when there is no mission data to say anything about radar contact.</summary>
    public string RadioCheckReply { get; set; } = "Loud and clear.";

    /// <summary>Reply when the pilot was found in the mission data - the bot has them on scope.</summary>
    public string RadioCheckReplyWithContact { get; set; } = "Loud and clear, contact.";

    /// <summary>
    /// Reply when the pilot could NOT be found in the mission data. Worth saying out loud: it
    /// means tactical replies will fall back to bullseye for this pilot.
    /// </summary>
    public string RadioCheckReplyNoContact { get; set; } = "Loud and clear, but no radar contact on you.";

    /// <summary>Reply when no hostile aircraft match the filters.</summary>
    public string DcsIntelNoContactsReply { get; set; } = "Picture clean.";

    /// <summary>Reply when a declare arrives without a point the bot can read.</summary>
    public string DcsIntelDeclareNoPointReply { get; set; } = "Say declare with bullseye bearing and range.";

    /// <summary>Reply when a spike arrives without a bearing.</summary>
    public string DcsIntelSpikeNoBearingReply { get; set; } = "Say your spike bearing.";

    /// <summary>Reply when a divert call finds no airfield within range.</summary>
    public string DcsAirfieldNoVectorReply { get; set; } = "Negative, no airfield in range.";

    /// <summary>
    /// What the bot says when it could not make out the transmission at all - no speech in the
    /// audio, or nothing the transcriber could turn into words.
    ///
    /// This exists because the alternative is worse: without it the bot falls through to whatever
    /// the phrase list or a guessed transcript produces, which means answering a request nobody
    /// made. Asking for a repeat is what a real controller does.
    /// </summary>
    public string UnintelligibleReply { get; set; } = "Say again, your last was unreadable.";

    // ----- Understanding requests: hints, asking back, read-back ------------------------------

    /// <summary>
    /// Tells the transcriber, with every transmission, which names it is likely to hear right now:
    /// the bot's own callsigns, the pilots on SRS and - with airfield replies on - the mission's
    /// airfields. Names only, never a request phrase (see SpeechHints). Works with Gemini and
    /// Whisper alike; vocabulary.json is passed along either way.
    /// </summary>
    public bool SpeechMissionHints { get; set; } = true;

    /// <summary>
    /// Ask back instead of guessing. With Gemini, a transmission that reads like a request but
    /// was not clearly audible - or one that does not contain a request Gemini thinks was meant -
    /// is answered with <see cref="ConfirmUnclearReply"/>, and carried out only once the pilot
    /// answers with one of <see cref="ConfirmAffirmTriggers"/> within 30 seconds.
    /// No effect with Whisper, which does not say how sure it is.
    /// </summary>
    public bool ConfirmUnclearRequests { get; set; } = true;

    /// <summary>The question. {call} = the request in words, e.g. "bogey dope".</summary>
    public string ConfirmUnclearReply { get; set; } = "Say again, did you request {call}?";

    /// <summary>Words that answer the question with yes. The pilot still says the wake word first: "Overlord, affirm".</summary>
    public List<string> ConfirmAffirmTriggers { get; set; } = new() { "affirm", "affirmative", "correct", "that's correct", "yes" };

    /// <summary>Words that answer it with no.</summary>
    public List<string> ConfirmNegativeTriggers { get; set; } = new() { "negative", "disregard", "no" };

    /// <summary>The reply to a "negative".</summary>
    public string ConfirmDisregardReply { get; set; } = "Copy, disregard.";

    /// <summary>
    /// Starts an answer from mission data with what was understood: "Bogey dope. Bogey, BRAA ...".
    /// A pilot who hears the wrong request named knows at once that they were misheard. Answers
    /// that already start with it ("Alpha check, bullseye ...") are left as they are.
    /// </summary>
    public bool ReadBackRequests { get; set; } = true;

    /// <summary>
    /// Corrects the transcript before anything reads it: radio words the transcriber spells its own
    /// way ("bogie", "bulls eye", "A T I S"), and words within a letter or two of a callsign in play
    /// ("Mobeus" for "Mobius", "dark star" for "Darkstar"). Request words are never changed into
    /// anything. corrections.json, the operator's own list, applies either way.
    /// </summary>
    public bool CorrectTranscripts { get; set; } = true;

    /// <summary>
    /// What the bot says when a request arrives on a radio that doesn't handle it, while another
    /// configured radio does - the pilot asking the AWACS for the runway in use, say.
    ///
    /// Rather than refusing, it hands them off the way a real controller would. Placeholders:
    /// {callsign} = the other radio's callsign, {frequency} = its frequency in MHz. Left empty,
    /// the request just falls through to the phrase list as any other transmission would.
    /// </summary>
    public string WrongChannelReply { get; set; } = "Contact {callsign} on {frequency}.";

    /// <summary>Reply when the mission data could not be read (DCS-gRPC down, mission not running, call failed).</summary>
    public string DcsIntelUnavailableReply { get; set; } = "Negative, no tactical data available at this time.";

    // ----- Airfield information: runway in use and ATIS -------------------------------------

    /// <summary>
    /// Answers "runway in use" and ATIS calls from live weather and runway data. Needs
    /// DcsGrpcEnabled.
    ///
    /// One prerequisite that isn't ours to set: the runway headings come from
    /// Airbase.getRunways(), which DCS-gRPC only exposes through its Eval method - and Eval is
    /// disabled on the server by default. Without "evalEnabled = true" in the DCS-gRPC server
    /// configuration, the weather part still works and the runway is reported as unknown. The bot
    /// says so in the log once, with the setting to change.
    ///
    /// The only Lua this bot ever runs is a fixed, read-only snippet built into DcsAirfieldService
    /// that asks for all airfields' runways at once. Nothing a pilot says is ever passed to it.
    /// </summary>
    public bool DcsAirfieldEnabled { get; set; } = false;

    /// <summary>Phrases that ask for the runway in use only.</summary>
    public List<string> DcsAirfieldRunwayTriggers { get; set; } = new()
    {
        "runway in use", "active runway", "runway request", "which runway"
    };

    /// <summary>Phrases that ask for the full weather report. Checked before the runway triggers.</summary>
    public List<string> DcsAirfieldAtisTriggers { get; set; } = new()
    {
        "atis", "weather", "airfield information", "field conditions"
    };

    /// <summary>
    /// Which unit the altimeter setting is read in: "Both" (QNH in hectopascals plus the altimeter
    /// setting in inches), "Hectopascals", or "InchesHg".
    /// </summary>
    public PressureUnit DcsAirfieldPressureUnit { get; set; } = PressureUnit.Both;

    /// <summary>
    /// How close to an airfield's centre counts as being AT it. Inside this, the pilot's own
    /// position decides which airfield the request is about, even if the transcript contained
    /// something that looked like a different airfield's name.
    ///
    /// This is the setting that makes "Overlord, active runway for Punch 1-1" work from the ramp
    /// without anyone having to pronounce "Mineralnye Vody" well enough for a transcriber. 5 NM
    /// comfortably covers a parked aircraft, taxiing, and the circuit.
    /// </summary>
    public double DcsAirfieldAtFieldNm { get; set; } = 5.0;

    /// <summary>
    /// How far away the nearest airfield may be before the bot stops assuming it is the one meant.
    /// Beyond this it asks which airfield instead of naming one hundreds of miles away as though
    /// the pilot were there.
    /// </summary>
    public double DcsAirfieldMaxDistanceNm { get; set; } = 60.0;

    /// <summary>Reply when no airfield was named and the requesting pilot couldn't be located.</summary>
    public string DcsAirfieldUnknownReply { get; set; } = "Say the airfield you want conditions for.";

    /// <summary>Reply when the airfield data couldn't be read at all.</summary>
    public string DcsAirfieldUnavailableReply { get; set; } = "Negative, no airfield data available at this time.";

    /// <summary>
    /// Answer taxi requests: "request taxi" to the holding point of the runway in use, "taxi to
    /// parking" to the nearest free stand, "say again taxi" for the last instruction once more.
    /// Rides on <see cref="DcsAirfieldEnabled"/> and the airfield role of a radio, like the runway
    /// call. The route comes from DCS's own taxiway networks (the .rn4 files of the map, read on
    /// this machine); without them the instruction is still given, without the route.
    /// </summary>
    public bool DcsTaxiEnabled { get; set; } = true;

    /// <summary>
    /// Say the letter of the holding point - "taxi to holding point Alpha, runway two seven" - where
    /// the airfield charts settle which one it is (<see cref="TaxiSigns"/>). Where they do not, or
    /// there is no chart, the instruction names the runway only, as without this.
    /// </summary>
    public bool DcsTaxiSayHoldingPoint { get; set; } = true;

    /// <summary>Phrases that ask for taxi to the runway. Checked after the parking and say-again phrases.</summary>
    public List<string> DcsTaxiRequestTriggers { get; set; } = new()
    {
        "request taxi", "ready to taxi", "taxi to runway", "taxi clearance"
    };

    /// <summary>Phrases that ask for the way to a stand after landing.</summary>
    public List<string> DcsTaxiParkingTriggers { get; set; } = new()
    {
        "taxi to parking", "taxi to the ramp", "taxi to ramp", "request parking"
    };

    /// <summary>
    /// Phrases that ask for the last taxi instruction again. Checked before the general "say again",
    /// which repeats whatever was said last - possibly something else entirely.
    /// </summary>
    public List<string> DcsTaxiSayAgainTriggers { get; set; } = new()
    {
        "say again taxi", "repeat taxi"
    };

    /// <summary>Reply when a taxi request comes from an aircraft in the air, or on the ground away from any airfield.</summary>
    public string DcsTaxiNotOnFieldReply { get; set; } = "Negative, taxi instructions are for aircraft on the ground at an airfield.";

    /// <summary>Reply when the requesting aircraft could not be found, so there is nowhere to taxi from.</summary>
    public string DcsTaxiNoAircraftReply { get; set; } = "Unable to find your aircraft, say your callsign.";

    /// <summary>Reply to "say again taxi" with nothing on file for that pilot.</summary>
    public string DcsTaxiNothingToRepeatReply { get; set; } = "Negative, no taxi instructions on file for you.";

    /// <summary>
    /// Offer the bot's calls in the DCS F10 menu as well as over the radio. Needs
    /// <see cref="DcsGrpcEnabled"/>; nothing is installed on any pilot's machine.
    ///
    /// The way through when speech recognition fails for reasons a pilot cannot fix in the air - an
    /// accent, a noisy cockpit, a wake word that did not register. A menu entry is understood
    /// perfectly every time.
    /// </summary>
    public bool F10MenuEnabled { get; set; } = false;

    /// <summary>
    /// The entry every Darkstar command hangs under in the F10 menu. One root means one removal
    /// clears the lot, which is what keeps a slot change from leaving a second stale menu behind.
    /// </summary>
    public string F10MenuRootName { get; set; } = "Darkstar";

    /// <summary>
    /// How an answer to an F10 request comes back. <c>Radio</c> transmits it over SRS exactly like a
    /// spoken call; <c>Text</c> puts it on screen for that flight only; <c>Both</c> does each.
    ///
    /// This exists because "the radio does not work" covers two different faults. If speech
    /// recognition is the problem, the radio still carries the answer and <c>Radio</c> is right. If
    /// SRS itself is silent, an answer sent only over SRS is an answer nobody hears - and that is
    /// precisely the situation somebody reaches for the menu in.
    /// </summary>
    public string F10ReplyMode { get; set; } = "Both";

    /// <summary>
    /// How many flights may hold a menu at once. A full server would otherwise mean a menu per
    /// flight, each costing gRPC calls whenever its situation changes. A group that already has one
    /// is never pushed out by the cap.
    /// </summary>
    public int F10MenuMaxGroups { get; set; } = 24;

    /// <summary>
    /// Seconds between menu sweeps. Each sweep rewrites only the menus whose content actually
    /// changed, so this is the delay before a pilot who just took off sees the tactical calls move
    /// to the top - not a fixed cost per tick.
    /// </summary>
    public int F10MenuRefreshSeconds { get; set; } = 20;

    /// <summary>
    /// How long an on-screen answer stays up, in seconds. Long enough to read a picture call twice;
    /// a bearing and a range read once is the thing people miss.
    /// </summary>
    public int F10TextSeconds { get; set; } = 20;

    /// <summary>
    /// Whether a menu click is read back in a second voice before the answer goes out.
    ///
    /// A spoken request is already audible to everybody on the frequency. A click is not, so
    /// without this the other pilots hear an answer to a question they never heard - which on a
    /// shared frequency reads as a call to somebody else. On by default, because the F10 menu is
    /// itself off by default: nobody's existing setup changes by upgrading.
    ///
    /// Only applies when the answer goes out over the radio at all - with
    /// <see cref="F10ReplyMode"/> set to <c>Text</c> there is nothing for a read-back to clarify.
    /// </summary>
    public bool F10EchoEnabled { get; set; } = true;

    /// <summary>
    /// The voice that speaks the pilot's half. Empty picks one automatically: a voice of a
    /// different gender from the radio's where the machine has one, otherwise simply a different
    /// voice. With only one voice installed the read-back switches itself off and says so once -
    /// both halves in the same voice would be worse than none.
    /// </summary>
    public string F10EchoVoice { get; set; } = "";

    /// <summary>
    /// Lets pilots type a request into the DCS chat - <c>@Overlord picture</c> - and have it answered
    /// over the radio like an F10 menu click. The way in for the radio wheel, and for anybody whose
    /// microphone is not working.
    ///
    /// Needs the server hook <c>dcs\Scripts\Hooks\Darkstar-ChatBridge.lua</c> in the Saved Games
    /// folder of the DCS server and <see cref="ChatBridgeFolder"/> pointing at the folder it writes
    /// to. Nothing is installed on any pilot's machine. Every call except the radio check also needs
    /// <see cref="DcsGrpcEnabled"/>, exactly as in the F10 menu.
    ///
    /// The hook hides such a line from everybody else; the pilot who typed it still sees it, because
    /// DCS shows a player's own chat before the server is asked. Off by default.
    /// </summary>
    public bool ChatBridgeEnabled { get; set; } = false;

    /// <summary>
    /// The folder the server hook and the bot share: <c>&lt;Saved Games of the DCS server&gt;\Darkstar\ChatBridge</c>.
    /// For a dedicated server started without <c>-w</c> that is usually
    /// <c>…\Saved Games\DCS.dcs_serverrelease\Darkstar\ChatBridge</c>.
    ///
    /// Not guessed, because the bot cannot tell which of several Saved Games folders belongs to the
    /// server that is running - and a wrong guess fails silently: the hook writes into one folder,
    /// the bot reads another, and the pilot hears nothing. The bot does warn at startup when the
    /// hook is not where this folder says it should be.
    /// </summary>
    public string ChatBridgeFolder { get; set; } = "";

    /// <summary>
    /// A request the bot gets to later than this, in seconds, is dropped instead of answered. Keeps a
    /// bot restarted after a crash from answering a minute's worth of requests in one burst, most of
    /// them from pilots who have long since asked again. Measured on the server's own clock - the
    /// clock of a pilot's PC is never involved.
    /// </summary>
    public int ChatBridgeMaxAgeSeconds { get; set; } = 15;



    /// <summary>
    /// Which engine turns a transmission into text. <c>"Gemini"</c> (the default, and what every
    /// existing installation keeps doing) sends the audio to Google and gets the transcript and a
    /// spoken-language reply back in one call. <c>"Whisper"</c> transcribes locally instead.
    ///
    /// Whisper only transcribes. With it selected, the answer comes from the mission data, the
    /// radio check, <c>phrases.json</c> and the fallback reply - everything in the chain except the
    /// freely generated last resort, which is the one thing that needs a language model. On a
    /// server running the tactical replies that is very little; on one that relies on free
    /// answers, it is the feature.
    /// </summary>
    public string SpeechEngine { get; set; } = "Gemini";

    /// <summary>
    /// The ggml Whisper model file, e.g. <c>models\ggml-small.en.bin</c>. Only read when
    /// <see cref="SpeechEngine"/> is Whisper. Checked at startup by
    /// <see cref="WhisperModelCheck"/>, which catches the half-finished download rather than
    /// letting the native library refuse it later.
    /// </summary>
    public string WhisperModelPath { get; set; } = "";

    /// <summary>
    /// The language Whisper should expect, as an ISO code, or <c>"auto"</c> to let it decide.
    /// Default <c>"en"</c> because radio phraseology is English whatever the crew speaks - and
    /// telling it so is what stops a German-accented call being transcribed as German.
    /// </summary>
    public string WhisperLanguage { get; set; } = "en";

    /// <summary>
    /// When true: the bot ONLY responds to phrases defined as triggers in phrases.json.
    /// Everything else gets "FallbackResponse" instead of a freely generated Gemini reply.
    /// When false: if no phrase matches, the Gemini-generated reply is used instead (free conversation).
    /// </summary>
    public bool RestrictToKnownPhrases { get; set; } = true;

    /// <summary>Fixed reply used when RestrictToKnownPhrases is active and none of the configured phrases match.</summary>
    public string FallbackResponse { get; set; } = "Sorry, cannot answer that for you.";

    /// <summary>
    /// Sends a short "message received, standby" acknowledgement when transcription + reply
    /// generation take longer than AckAfterSeconds, so the pilot knows their call was picked up
    /// instead of wondering whether the bot heard them at all. Default false (opt-in): it costs
    /// one extra transmission per slow request, which also blocks the frequency for a moment.
    /// </summary>
    public bool AckEnabled { get; set; } = false;

    /// <summary>
    /// How long (in seconds, measured from the moment the wake word was detected) the bot may
    /// stay silent before it sends the acknowledgement. Only ever sent while a reply is still
    /// being worked on - if the real reply is ready sooner, no acknowledgement is sent at all.
    /// The bot never talks over the pilot: if the pilot is still transmitting when this time is
    /// up, the acknowledgement goes out right after their transmission ends.
    /// </summary>
    public double AckAfterSeconds { get; set; } = 4.0;

    /// <summary>
    /// Text of the acknowledgement. Placeholders: {pilot} = the requesting pilot's callsign
    /// (parsed out of their SRS player name using PlayerNameCallsignSeparator, so "Enfield 1-1 |
    /// maverick" becomes "Enfield 1-1"), {callsign} = the replying radio's own callsign. If the
    /// pilot's name is unknown, "{pilot}, " is dropped from the text automatically.
    /// </summary>
    public string AckMessage { get; set; } = "{pilot}, this is {callsign}, message received, standby.";

    /// <summary>0 = Spectator, 1 = Red, 2 = Blue. The bot's own coalition.</summary>
    public int Coalition { get; set; } = 2;

    /// <summary>
    /// When true: the bot checks the requester's coalition (learned from the SRS client list)
    /// against its own Coalition setting. Requests from the opposing coalition are ignored
    /// entirely (no reply sent at all - realistic radio security behavior) instead of being
    /// answered like any other transmission. Requests from an unknown/spectator coalition are
    /// still answered normally. Default false - coalition is otherwise ignored.
    /// </summary>
    public bool RestrictToOwnCoalition { get; set; } = false;

    /// <summary>Only needed if the server requires EXTERNAL_AWACS_MODE with a password. Leave empty if not needed.</summary>
    public string ExternalAwacsPassword { get; set; } = "";

    /// <summary>
    /// Path to DCS-SR-ExternalAudio.exe, which ships with DCS-SimpleRadio-Standalone in its own
    /// "ExternalAudio" subfolder. The default below is the standard install location; the installer
    /// and the config editor's "Detect" button both look the real one up (see SrsPaths).
    /// </summary>
    public string ExternalAudioExePath { get; set; } = SrsPaths.DefaultExternalAudioExePath;

    /// <summary>
    /// Extra command-line arguments appended to every DCS-SR-ExternalAudio.exe call, for options
    /// this bot doesn't set itself. Whether your SRS build offers a speaking-rate option (and
    /// what it is called) depends on its version - run "DCS-SR-ExternalAudio.exe --help" to see
    /// the list, then put the flag here, e.g. "--speed=-1". Left empty by default; a wrong flag
    /// makes the tool refuse the call, which shows up in the log as an [ExternalAudio] error.
    /// </summary>
    public string ExternalAudioExtraArgs { get; set; } = "";

    /// <summary>Volume threshold for the placeholder hotword detector (0-32767). Only relevant as a fallback if VoskModelPath is left empty.</summary>
    public short HotwordEnergyThreshold { get; set; } = 2000;

    /// <summary>How many consecutive "loud" 20ms frames are needed before the hotword counts as detected. Only relevant for the volume fallback.</summary>
    public int HotwordConsecutiveFramesNeeded { get; set; } = 5;

    /// <summary>Path to the unpacked Vosk model folder (offline wake word detection, no account needed). Download: https://alphacephei.com/vosk/models</summary>
    public string VoskModelPath { get; set; } = "";

    /// <summary>Keyword the continuously transcribed text is checked against, e.g. "computer".</summary>
    public string VoskKeyword { get; set; } = "computer";

    /// <summary>
    /// Further spellings that also count as the wake word, for how the recognizer actually hears
    /// it rather than how it is spelled.
    ///
    /// The wake word runs through a small English model, and on a server where most pilots are not
    /// native English speakers "Overlord" arrives as "oberlord", "overload" or worse, so the bot
    /// simply stays silent. Listing what the model really produces fixes that without touching the
    /// model. Spacing needs no entry - "over lord" is always accepted.
    ///
    /// Empty by default on purpose: every variant accepted also raises the false-trigger rate, so
    /// this list is meant to be filled from measurements rather than guesses. Turn on
    /// <c>SaveRecordings</c>, fly a session, then run
    /// <c>Darkstar.exe --test-hotword recordings --suggest-variants</c>, which reads out what the
    /// model heard on the transmissions it missed and proposes the variants worth adding.
    ///
    /// A radio that sets its own <c>Keyword</c> does not inherit these - see
    /// <see cref="RadioConfig.KeywordVariants"/>.
    /// </summary>
    public List<string> VoskKeywordVariants { get; set; } = new();

    /// <summary>
    /// The wake word of the towers, for every radio that answers airfield requests and not tactical
    /// ones (<see cref="RadioIdentity.IsTower"/>) and sets no <c>Keyword</c> of its own. Another word
    /// than the AWACS's, so a pilot says who he is calling. Empty = the towers use
    /// <see cref="VoskKeyword"/>, as they did before this setting existed.
    ///
    /// "ATC" is heard letter by letter; what the model makes of that is accepted without an entry -
    /// see <see cref="HotwordVariants.SpokenAs"/>.
    /// </summary>
    public string TowerKeyword { get; set; } = "ATC";

    /// <summary>Further spellings of <see cref="TowerKeyword"/> - see <see cref="VoskKeywordVariants"/>.</summary>
    public List<string> TowerKeywordVariants { get; set; } = new();

    /// <summary>
    /// How the 48 kHz radio audio is reduced to the 16 kHz Vosk expects.
    ///
    /// "LowPass" (default) filters properly before throwing samples away, which keeps content
    /// above 8 kHz from folding down into the speech range and being mistaken for other sounds.
    /// "Average" is the old behaviour (average three samples, drop two) and exists to compare
    /// the two on the same recording - see the manual's chapter on wake word accuracy.
    /// </summary>
    public HotwordAudioFilter HotwordAudioFilter { get; set; } = HotwordAudioFilter.LowPass;

    /// <summary>
    /// Evens out how loud different pilots arrive before the wake word is looked for. Off by
    /// default: it helps quiet transmissions, but any automatic gain also lifts background
    /// noise, and noise lifted into speech range is what produces wake words nobody said. Turn
    /// it on only if quiet pilots are a real problem, and check the false-positive rate after.
    /// Never affects the audio that is transcribed or saved - only what the detector hears.
    /// </summary>
    public bool HotwordAutoGain { get; set; } = false;

    /// <summary>
    /// Goes over a transmission again when the wake word was not heard in it: listening for nothing
    /// but the wake word, and taking near misses ("overload") seriously. What that turns up is
    /// transcribed, and answered only if the transcript bears it out - so it costs a transcription
    /// now and then, not wrong answers.
    ///
    /// The restricted listening needs a small Vosk model; near misses are followed up with any.
    /// </summary>
    public bool HotwordSecondLook { get; set; } = true;

    /// <summary>
    /// Writes the audio of every transmission to "recordings\" as a WAV file, so wake word
    /// accuracy can be measured against real traffic instead of guessed at
    /// ("Darkstar.exe --test-hotword recordings"). Off by default - it writes roughly
    /// 100 KB per second of speech and never cleans up after itself.
    /// </summary>
    public bool SaveRecordings { get; set; } = false;

    /// <summary>
    /// Delete recordings older than this many days. 0 disables the age rule.
    /// Recordings are roughly 100 KB per second of speech, so a folder left alone on a busy
    /// server fills a disk eventually - which is why there is a limit at all.
    /// </summary>
    public double RecordingRetentionDays { get; set; } = 7;

    /// <summary>
    /// Keep the recordings folder below this many megabytes, deleting the oldest first.
    /// 0 disables the size rule. Applied after the age rule.
    /// </summary>
    public double RecordingRetentionMaxMb { get; set; } = 500;

    /// <summary>
    /// Delete log files older than this many days. 0 disables the age rule. One log is written
    /// per start, so this matters most on a machine that restarts the service often.
    /// </summary>
    public double LogRetentionDays { get; set; } = 30;

    /// <summary>
    /// Keep the logs folder below this many megabytes, oldest first. 0 disables the size rule.
    /// The newest few logs are never deleted regardless, so the one currently being written to is
    /// safe even from a budget somebody set too low.
    /// </summary>
    public double LogRetentionMaxMb { get; set; } = 200;

    /// <summary>How many consecutive "silent" 20ms frames end the recording (silence detection after the hotword).</summary>
    public int SilenceFramesToStopRecording { get; set; } = 50;

    /// <summary>API key for the Google Gemini API (speech-to-text + reply generation). https://aistudio.google.com/apikey</summary>
    public string GeminiApiKey { get; set; } = "";

    /// <summary>
    /// Gemini model used for transcription and reply generation. Flash-Lite variants usually
    /// have a significantly higher daily limit in the free tier than the large Flash models -
    /// if you still hit a 429/RESOURCE_EXHAUSTED quota error, check Google AI Studio under your
    /// project to see what currently applies to your account.
    /// </summary>
    public string GeminiModel { get; set; } = "gemini-3.5-flash-lite";

    /// <summary>
    /// Optional second Gemini model to try if GeminiModel keeps failing after all retries
    /// (e.g. its daily quota is exhausted). Leave empty to disable the fallback. Useful to set
    /// this to a different model than GeminiModel, e.g. a larger one with its own separate quota.
    /// </summary>
    public string GeminiFallbackModel { get; set; } = "";

    /// <summary>How many times to retry a Gemini call after a transient error (429/500/502/503/504) before giving up on that model.</summary>
    public int GeminiMaxRetries { get; set; } = 2;

    /// <summary>Delay in milliseconds between Gemini retry attempts.</summary>
    public int GeminiRetryDelayMs { get; set; } = 1000;

    /// <summary>
    /// Name of the TTS voice used for the reply output (Windows TTS voice name, e.g. "Microsoft David Desktop").
    /// Leave empty for the server's default voice. List available voices with
    /// "DCS-SR-ExternalAudio.exe --help". A name starting with "piper:" (e.g. "piper:en_US-joe-medium")
    /// speaks with Piper instead, from the "piper" folder beside this file - see PiperVoices.
    /// </summary>
    public string VoiceName { get; set; } = "";

    /// <summary>
    /// The voice of the towers that set none of their own, so a tower does not sound like the AWACS.
    /// Empty = <see cref="VoiceName"/>. Which radios count: <see cref="RadioIdentity.IsTower"/>.
    /// </summary>
    public string TowerVoiceName { get; set; } = "";

    /// <summary>
    /// Piper's speaking pace (its length scale): 1 = the voice's own pace, smaller = faster. A
    /// little brisker than a book reading, as on the radio. Clamped to 0.5-1.5.
    /// </summary>
    public double PiperLengthScale { get; set; } = 0.9;

    /// <summary>
    /// How many seconds of audio are always kept before a hotword detection and prepended to
    /// the recording on a match (pre-roll). Prevents the start of the actual message from being
    /// cut off because the hotword detection takes a bit of time before it triggers.
    /// </summary>
    public double PreRollSeconds { get; set; } = 2.0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    /// <summary>
    /// Returns the effective list of radios to monitor: "Radios" if it has entries, otherwise a
    /// single-item list built from the legacy FrequencyHz/Modulation fields. Always returns at
    /// least one entry.
    /// </summary>
    public List<RadioConfig> GetEffectiveRadios()
    {
        if (Radios.Count > 0) return Radios;
        return new List<RadioConfig> { new() { FrequencyHz = FrequencyHz, Modulation = Modulation } };
    }

    /// <summary>
    /// Writes this config back to configPath, backing up the previous version first (see
    /// BackupUtils). Used by the GUI editor when the user saves changes - the bot service itself
    /// never calls this directly (it only ever reads config.json, except for the automatic
    /// missing-field merge in MergeMissingFields above).
    /// </summary>
    public void Save(string configPath)
    {
        BackupUtils.BackupBeforeWrite(configPath);
        var json = JsonSerializer.Serialize(this, JsonOptions);
        File.WriteAllText(configPath, json);
    }

    /// <summary>
    /// This configuration as text, for comparing one against another.
    ///
    /// Two files holding the same settings can differ as text - different indentation, properties
    /// in a different order, one of them missing a field an update added. Serializing both from a
    /// loaded <see cref="AppConfig"/> with the same options removes all three differences, so what
    /// is left to differ is a value somebody changed. Used by <see cref="ConfigProfiles"/> to say
    /// whether a profile is still the one in effect.
    /// </summary>
    public string ToComparableJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>
    /// Reads a config.json without any of the side effects LoadOrCreateDefault has - no file is
    /// created, no missing fields are merged in, nothing is logged, nothing is backed up. For
    /// tools that only want to look at the settings, such as the --test-hotword runner.
    /// </summary>
    /// <exception cref="JsonException">The file isn't valid JSON.</exception>
    public static AppConfig? LoadReadOnly(string configPath)
    {
        if (!File.Exists(configPath))
            return null;

        return FromJson(File.ReadAllText(configPath));
    }

    /// <summary>
    /// Reads settings from text rather than from a file - for a config.json that is not on disk
    /// yet, such as one inside a backup that is about to be restored. Same options as every other
    /// read, so what passes here is what the bot will accept.
    /// </summary>
    /// <exception cref="JsonException">The text isn't valid JSON for a config.</exception>
    public static AppConfig? FromJson(string json) =>
        JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);

    /// <summary>
    /// Checks whether configPath exists. If not: creates a default configuration there and
    /// returns null (signal to Program.cs to exit). If the file exists: loads, validates, and
    /// returns it. Any problem found (broken JSON, unknown leftover fields, out-of-range values)
    /// is written to the log (console + logs/ file) so it's never silently swallowed.
    /// </summary>
    public static AppConfig? LoadOrCreateDefault(string configPath)
    {
        if (!File.Exists(configPath))
        {
            var defaultConfig = new AppConfig();
            var json = JsonSerializer.Serialize(defaultConfig, JsonOptions);
            File.WriteAllText(configPath, json);

            Logger.Log($"No configuration file was found.");
            Logger.Log($"A new file with default values was created: {Path.GetFullPath(configPath)}");
            Logger.Log("Please adjust the values in it to your environment (SRS server, frequency, path to DCS-SR-ExternalAudio.exe, ...) and restart the bot.");
            return null;
        }

        var text = File.ReadAllText(configPath);

        AppConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<AppConfig>(text, JsonOptions);
        }
        catch (JsonException ex)
        {
            // Without this try/catch, a syntax error in config.json (missing comma, stray
            // bracket, ...) would crash the whole process with an unhandled exception instead
            // of failing gracefully.
            Logger.Log($"ERROR: config.json has a JSON syntax error and could not be parsed: {ex.Message}");
            Logger.Log($"Please fix the syntax in {Path.GetFullPath(configPath)}, or delete the file so it gets recreated with default values.");
            return null;
        }

        if (config == null)
        {
            Logger.Log($"Could not read {configPath} (empty or 'null' content). Please check the file or delete it so it gets recreated with default values.");
            return null;
        }

        MergeMissingFields(configPath, text, config);
        ValidateValues(config, configPath);

        return config;
    }

    /// <summary>
    /// Compares the top-level fields present in the file against the current schema (the
    /// properties of this class). Missing fields (because the code now knows new options) are
    /// added back into the file with their default values - existing values remain unchanged,
    /// since "config" is already populated with the loaded values and we're just writing back
    /// this already-merged state. Fields present in the file but no longer used by the code
    /// (e.g. leftovers from a removed feature) are reported as a warning, not deleted - they're
    /// harmless, but worth knowing about so you can clean them up.
    /// </summary>
    private static void MergeMissingFields(string configPath, string originalText, AppConfig config)
    {
        using var doc = JsonDocument.Parse(originalText);
        var existingFieldNames = doc.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var allFieldNames = typeof(AppConfig)
            .GetProperties()
            .Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var newFieldNames = allFieldNames.Where(name => !existingFieldNames.Contains(name)).ToList();
        var obsoleteFieldNames = existingFieldNames.Where(name => !allFieldNames.Contains(name)).ToList();

        if (obsoleteFieldNames.Count > 0)
        {
            Logger.Log($"WARNING: config.json contains fields that are no longer used by the bot (safe to remove): {string.Join(", ", obsoleteFieldNames)}");
        }

        if (newFieldNames.Count == 0) return;

        BackupUtils.BackupBeforeWrite(configPath);

        var mergedJson = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(configPath, mergedJson);

        Logger.Log($"config.json was extended with new settings (using default values): {string.Join(", ", newFieldNames)}");
        Logger.Log("Your existing values were not changed. Adjust the new fields in config.json if needed.");
    }

    /// <summary>
    /// Every trigger phrase that also sits in vocabulary.json. That combination is a trap: the
    /// transcriber is told to snap anything that merely SOUNDS like a vocabulary term onto its
    /// exact spelling - which is the whole point of the hints - and it does that to unintelligible
    /// audio as well. A command phrase in the list therefore turns every mumble into that command,
    /// and since tactical requests are answered before phrases and Gemini, the wrong answer wins.
    ///
    /// Kept separate from ValidateValues because the vocabulary isn't part of config.json; the bot
    /// and the config editor both call this once they have loaded both files.
    /// </summary>
    public static List<string> FindVocabularyTriggerConflicts(AppConfig config, IEnumerable<string>? vocabulary) =>
        TriggerMatcher.FindVocabularyConflicts(vocabulary, RequestTriggers(config));

    /// <summary>
    /// Every phrase that makes the bot carry out a request. The list a hint for the transcriber
    /// must never contain (see SpeechHints) - and the list an answer to "did you request ...?"
    /// must not be mistaken for.
    /// </summary>
    public static List<string?> RequestTriggers(AppConfig config)
    {
        var allTriggers = new List<string?>();

        void Add(List<string>? triggers)
        {
            if (triggers != null) allTriggers.AddRange(triggers);
        }

        Add(config.DcsIntelBogeyDopeTriggers);
        Add(config.DcsIntelPictureTriggers);
        Add(config.DcsIntelThreatTriggers);
        Add(config.DcsIntelDeclareTriggers);
        Add(config.DcsIntelSpikeTriggers);
        Add(config.DcsAirfieldVectorTriggers);
        Add(config.DcsIntelCheckInTriggers);
        Add(config.DcsIntelCheckOutTriggers);
        Add(config.DcsIntelSayAgainTriggers);
        Add(config.DcsIntelBullseyeTriggers);
        Add(config.DcsIntelThreatCircleTriggers);
        Add(config.DcsIntelThreatCircleCancelTriggers);
        Add(config.DcsIntelAlphaCheckTriggers);
        Add(config.DcsAirfieldRunwayTriggers);
        Add(config.DcsAirfieldAtisTriggers);
        Add(config.DcsTaxiRequestTriggers);
        Add(config.DcsTaxiParkingTriggers);
        Add(config.DcsTaxiSayAgainTriggers);
        Add(config.RadioCheckTriggers);
        Add(config.DcsIntelFriendlyPositionTriggers);
        Add(config.DcsTargetTriggers);

        return allTriggers;
    }

    /// <summary>Logs the conflicts found by <see cref="FindVocabularyTriggerConflicts"/>, if any.</summary>
    public static void WarnAboutVocabularyTriggerConflicts(AppConfig config, IEnumerable<string>? vocabulary)
    {
        var conflicts = FindVocabularyTriggerConflicts(config, vocabulary);
        if (conflicts.Count == 0) return;

        Logger.Log($"WARNING: vocabulary.json contains {conflicts.Count} term(s) that are also trigger phrases: " +
                   string.Join(", ", conflicts.Select(c => $"\"{c}\"")));
        Logger.Log("  The transcriber is told to snap anything that sounds like a vocabulary term onto its exact");
        Logger.Log("  spelling, so those terms turn unclear transmissions into that request - the bot then answers");
        Logger.Log("  it instead of asking you to repeat. Remove them from vocabulary.json (CH7 Vocabulary);");
        Logger.Log("  keep only proper nouns there, such as callsigns, aircraft types and map names.");
    }

    /// <summary>
    /// Sanity-checks the loaded values and logs a warning for anything that looks wrong (out of
    /// range, missing required paths, etc.). This never changes the config or stops the bot -
    /// it just makes misconfiguration visible in the log instead of failing silently later
    /// (e.g. a bad SrsPort just leading to "connection refused" with no obvious cause).
    /// </summary>
    /// <remarks>
    /// The warnings carry the file's full path rather than the bare name "config.json". It costs
    /// a line's width, and it buys the one thing the bare name cannot say: which copy. An
    /// operator reading "config.json - GeminiApiKey is empty" next to a config.json that plainly
    /// has a key will doubt the bot, the JSON and the key before doubting the file - whereas the
    /// path makes a second copy obvious at a glance.
    /// </remarks>
    private static void ValidateValues(AppConfig config, string configPath) =>
        ValidateValues(config, message => Logger.Log($"WARNING: {Path.GetFullPath(configPath)} - {message}"));

    /// <summary>
    /// The checks themselves, with the destination of the warnings injected.
    ///
    /// Split out so the suite can assert WHICH warnings a configuration produces rather than that
    /// it produced some. That matters most for the ones that are conditional: warning about a
    /// missing Gemini key on a deliberately offline installation tells somebody who set it up
    /// correctly that it is broken, and the next thing they do is get a key they do not need.
    /// </summary>
    internal static void ValidateValues(AppConfig config, Action<string> warn)
    {
        void Warn(string message) => warn(message);

        // Only check the Discord settings at all if the feature is actually turned on - an
        // empty/invalid DiscordWebhookUrl is irrelevant noise while DiscordEnabled is false.
        if (config.DiscordEnabled)
        {
            if (string.IsNullOrWhiteSpace(config.DiscordWebhookUrl))
            {
                Warn("DiscordEnabled is true, but DiscordWebhookUrl is empty - notifications will not work. " +
                     "Either set a webhook URL or set DiscordEnabled back to false.");
            }
            else if (!config.DiscordWebhookUrl.StartsWith("https://discord.com/api/webhooks/", StringComparison.OrdinalIgnoreCase) &&
                     !config.DiscordWebhookUrl.StartsWith("https://discordapp.com/api/webhooks/", StringComparison.OrdinalIgnoreCase))
            {
                Warn($"DiscordWebhookUrl ('{config.DiscordWebhookUrl}') doesn't look like a Discord webhook URL " +
                     "(expected to start with https://discord.com/api/webhooks/) - notifications will likely fail.");
            }
        }

        if (string.IsNullOrWhiteSpace(config.SrsHost))
            Warn("SrsHost is empty.");

        if (config.SrsPort is < 1 or > 65535)
            Warn($"SrsPort ({config.SrsPort}) is not a valid port number (1-65535).");

        var effectiveRadios = config.GetEffectiveRadios();
        if (effectiveRadios.Count == 0)
        {
            Warn("No radios configured at all (neither FrequencyHz/Modulation nor Radios) - the bot has nothing to listen to.");
        }
        else
        {
            for (int i = 0; i < effectiveRadios.Count; i++)
            {
                var radio = effectiveRadios[i];
                var label = config.Radios.Count > 0 ? $"Radios[{i}]" : "FrequencyHz/Modulation";

                if (radio.FrequencyHz <= 0)
                    Warn($"{label}: FrequencyHz ({radio.FrequencyHz}) should be a positive number of Hz, e.g. 251000000 for 251.000 MHz.");

                if (!string.Equals(radio.Modulation, "AM", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(radio.Modulation, "FM", StringComparison.OrdinalIgnoreCase))
                    Warn($"{label}: Modulation ('{radio.Modulation}') should be \"AM\" or \"FM\".");
            }

            var duplicateFrequencies = effectiveRadios
                .GroupBy(r => r.FrequencyHz)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key);
            foreach (var freq in duplicateFrequencies)
                Warn($"Radios contains the frequency {freq} Hz more than once - only one entry per frequency is needed.");
        }

        if (config.Coalition is < 0 or > 2)
            Warn($"Coalition ({config.Coalition}) should be 0 (Spectator), 1 (Red), or 2 (Blue).");

        if (config.RestrictToOwnCoalition && config.Coalition == 0)
            Warn("RestrictToOwnCoalition is true, but Coalition is 0 (Spectator) - this would reject every requester, since nobody is on the Spectator coalition.");

        if (string.IsNullOrWhiteSpace(config.ClientName))
            Warn("ClientName is empty.");

        if (string.IsNullOrWhiteSpace(config.BotCallsign))
            Warn("BotCallsign is empty.");

        if (string.IsNullOrEmpty(config.PlayerNameCallsignSeparator))
            Warn("PlayerNameCallsignSeparator is empty - pilot names will never be shortened, the bot will always use the full raw SRS player name in replies.");

        if (config.DcsGrpcEnabled)
        {
            if (string.IsNullOrWhiteSpace(config.DcsGrpcAddress))
                Warn("DcsGrpcEnabled is true, but DcsGrpcAddress is empty.");
            else if (!config.DcsGrpcAddress.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                     !config.DcsGrpcAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                Warn($"DcsGrpcAddress ('{config.DcsGrpcAddress}') should include the scheme, e.g. \"http://127.0.0.1:50051\".");
        }

        if (string.IsNullOrWhiteSpace(config.ExternalAudioExePath))
            Warn("ExternalAudioExePath is empty - the bot won't be able to send any replies.");
        else if (!File.Exists(config.ExternalAudioExePath))
        {
            // Look the real one up so the warning can name it instead of just saying "wrong".
            var detected = SrsPaths.FindExternalAudioExe();
            Warn(detected is null
                ? $"ExternalAudioExePath ('{config.ExternalAudioExePath}') does not exist on disk, and no SRS installation was found in the usual places. Set it to your {SrsPaths.ExternalAudioExeName} (config editor, CH1 Connection, \"Detect\")."
                : $"ExternalAudioExePath ('{config.ExternalAudioExePath}') does not exist on disk - found one at '{detected}' instead.");
        }

        if (!string.IsNullOrWhiteSpace(config.VoskModelPath))
        {
            // Checking the folder's contents, not just that it exists: a folder that isn't a
            // Vosk model is what used to take the whole process down inside the native library.
            var model = VoskModelCheck.Check(config.VoskModelPath);
            if (!model.IsUsable)
            {
                Warn(model.Message);
                foreach (var hint in model.Hints)
                    Warn($"  {hint}");
            }
        }

        // A folder named by hand that holds no DCS: the taxi networks would silently be missing.
        if (!string.IsNullOrWhiteSpace(config.DcsInstallFolder) && !DcsInstall.LooksLikeDcs(config.DcsInstallFolder) &&
            !DcsInstall.LooksLikeDcs(Path.GetDirectoryName(config.DcsInstallFolder.Trim().TrimEnd('\\', '/'))))
            Warn($"DcsInstallFolder ('{config.DcsInstallFolder}') holds no DCS (no bin\\DCS.exe or bin\\DCS_server.exe) - " +
                 "the taxi networks cannot be read. Leave it empty to have it found automatically.");

        if (config.PiperLengthScale is < PiperVoices.MinLengthScale or > PiperVoices.MaxLengthScale)
            Warn($"PiperLengthScale ({config.PiperLengthScale}) is outside {PiperVoices.MinLengthScale}-{PiperVoices.MaxLengthScale} and will be clamped.");

        if (config.TowerCallsEnabled && !config.DcsGrpcEnabled)
            Warn("TowerCallsEnabled is on, but DcsGrpcEnabled is off - takeoffs and landings come from DCS-gRPC, so the tower will stay silent.");

        if (config.HotwordEnergyThreshold is < 0 or > 32767)
            Warn($"HotwordEnergyThreshold ({config.HotwordEnergyThreshold}) should be between 0 and 32767.");

        if (config.HotwordConsecutiveFramesNeeded <= 0)
            Warn($"HotwordConsecutiveFramesNeeded ({config.HotwordConsecutiveFramesNeeded}) should be greater than 0.");

        if (config.SilenceFramesToStopRecording <= 0)
            Warn($"SilenceFramesToStopRecording ({config.SilenceFramesToStopRecording}) should be greater than 0.");

        if (config.PreRollSeconds < 0)
            Warn($"PreRollSeconds ({config.PreRollSeconds}) should not be negative.");

        // Which engine is selected decides which half of this section applies. Warning about a
        // missing Gemini key on a deliberately offline installation is not a harmless extra line:
        // it tells somebody who set this up correctly that it is broken, and the next thing they
        // do is go and get a key they do not need.
        var usesWhisper = string.Equals(config.SpeechEngine?.Trim(), "Whisper", StringComparison.OrdinalIgnoreCase);

        if (!usesWhisper && !string.Equals(config.SpeechEngine?.Trim(), "Gemini", StringComparison.OrdinalIgnoreCase))
            Warn($"SpeechEngine is \"{config.SpeechEngine}\" - expected \"Gemini\" or \"Whisper\". Falling back to Gemini.");

        if (usesWhisper)
        {
            var model = WhisperModelCheck.Check(config.WhisperModelPath);
            if (!model.IsUsable)
                Warn($"SpeechEngine is \"Whisper\", but the model is not usable: {model.Message}");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(config.GeminiApiKey))
                Warn("GeminiApiKey is empty - transcription/reply generation will not work.");

            if (string.IsNullOrWhiteSpace(config.GeminiModel))
                Warn("GeminiModel is empty.");

            // Asking back is only half a feature without a way to say yes.
            if (config.ConfirmUnclearRequests)
            {
                if (config.ConfirmAffirmTriggers == null || config.ConfirmAffirmTriggers.All(string.IsNullOrWhiteSpace))
                    Warn("ConfirmUnclearRequests is on, but ConfirmAffirmTriggers is empty - the bot would ask back " +
                         "and never be able to hear the answer.");

                // An answer word that is also a request would be read as that request instead.
                var requestTriggers = RequestTriggers(config);
                var answerWords = (config.ConfirmAffirmTriggers ?? new List<string>())
                    .Concat(config.ConfirmNegativeTriggers ?? new List<string>());
                var clashes = TriggerMatcher.FindVocabularyConflicts(answerWords, requestTriggers);
                if (clashes.Count > 0)
                    Warn("ConfirmAffirmTriggers/ConfirmNegativeTriggers contain request phrases: " +
                         string.Join(", ", clashes.Select(c => $"\"{c}\"")) + " - an answer would be taken as that request.");
            }
        }

        if (config.GeminiMaxRetries < 0)
            Warn($"GeminiMaxRetries ({config.GeminiMaxRetries}) should not be negative.");

        if (config.GeminiRetryDelayMs < 0)
            Warn($"GeminiRetryDelayMs ({config.GeminiRetryDelayMs}) should not be negative.");

        if (string.IsNullOrWhiteSpace(config.FallbackResponse))
            Warn("FallbackResponse is empty.");

        if (config.DcsIntelEnabled)
        {
            if (config.DcsIntelLiveUnitStream && config.DcsIntelLiveUnitPollSeconds is < 1 or > 10)
                Warn($"DcsIntelLiveUnitPollSeconds ({config.DcsIntelLiveUnitPollSeconds}) is outside 1 to 10 s and will be clamped.");

            if (!config.DcsGrpcEnabled)
                Warn("DcsIntelEnabled is true but DcsGrpcEnabled is false - tactical requests (bogey dope/picture/threat) cannot be answered without DCS-gRPC.");

            var sourceMode = (config.DcsIntelContactSource ?? "").Trim();
            if (!string.Equals(sourceMode, "AwacsThenMissionData", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(sourceMode, "AwacsOnly", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(sourceMode, "MissionDataOnly", StringComparison.OrdinalIgnoreCase))
            {
                Warn($"DcsIntelContactSource (\"{config.DcsIntelContactSource}\") is not one of AwacsThenMissionData, AwacsOnly, MissionDataOnly - " +
                     "falling back to AwacsThenMissionData.");
            }
            else if (string.Equals(sourceMode, "AwacsOnly", StringComparison.OrdinalIgnoreCase)
                     && string.IsNullOrWhiteSpace(config.DcsIntelAwacsUnitName))
            {
                Warn("DcsIntelContactSource is AwacsOnly but DcsIntelAwacsUnitName is empty - tactical requests will be answered " +
                     "with \"no tactical data\" until a unit is named.");
            }

            if (config.DcsIntelMaxRangeNm < 0)
                Warn($"DcsIntelMaxRangeNm ({config.DcsIntelMaxRangeNm}) should not be negative (use 0 to disable the range limit).");

            if (config.DcsIntelMaxGroups <= 0)
                Warn($"DcsIntelMaxGroups ({config.DcsIntelMaxGroups}) should be at least 1.");

            if (config.DcsIntelTimeoutSeconds <= 0)
                Warn($"DcsIntelTimeoutSeconds ({config.DcsIntelTimeoutSeconds}) should be greater than 0.");

            if (config.DcsTargetEnabled)
            {
                if (config.DcsTargetNamePrefixes.All(string.IsNullOrWhiteSpace) && !config.DcsTargetIncludeSamSites)
                    Warn("DcsTargetEnabled is true, but there are no DcsTargetNamePrefixes and DcsTargetIncludeSamSites is false - " +
                         "nothing can ever be reported as a target.");
                if (config.DcsTargetNearMeRadiusNm <= 0 || config.DcsTargetNearWaypointRadiusNm <= 0)
                    Warn($"DcsTargetNearMeRadiusNm ({config.DcsTargetNearMeRadiusNm}) and DcsTargetNearWaypointRadiusNm " +
                         $"({config.DcsTargetNearWaypointRadiusNm}) should be greater than 0.");
                if (Coordinates.ParseFormat(config.DcsTargetDefaultCoordinateFormat) == null)
                    Warn($"DcsTargetDefaultCoordinateFormat ('{config.DcsTargetDefaultCoordinateFormat}') is not DMS, DDM or MGRS - DDM is used.");
                foreach (var entry in config.DcsTargetCoordinateFormats.Where(e => GroundTargets.ParseFormatEntry(e) == null))
                    Warn($"DcsTargetCoordinateFormats: '{entry}' is not \"DCS type=DMS|DDM|MGRS\" - ignored.");
                foreach (var entry in config.DcsTargetExtraSamTypes.Where(e => GroundTargets.ParseSamEntry(e) == null))
                    Warn($"DcsTargetExtraSamTypes: '{entry}' is not \"DCS type=NATO name=reach in NM\" - ignored.");
            }

            // A feature that is on globally but switched off on every radio answers nothing, and
            // nothing else would ever say so.
            var radios = config.GetEffectiveRadios();
            if (radios.Count > 0)
            {
                if (radios.All(r => r.AnswerTacticalRequests == false))
                    Warn("DcsIntelEnabled is true, but every radio has tactical requests switched off - " +
                         "no radio will answer bogey dope, picture or threat check (CH4 Radios).");

                if (config.DcsAirfieldEnabled && radios.All(r => r.AnswerAirfieldRequests == false))
                    Warn("DcsAirfieldEnabled is true, but every radio has airfield requests switched off - " +
                         "no radio will answer \"runway in use\" or ATIS (CH4 Radios).");
            }

            var triggerCount = (config.DcsIntelBogeyDopeTriggers?.Count ?? 0)
                             + (config.DcsIntelPictureTriggers?.Count ?? 0)
                             + (config.DcsIntelThreatTriggers?.Count ?? 0);
            if (triggerCount == 0)
                Warn("DcsIntelEnabled is true but no trigger phrases are configured - no transmission will ever be recognized as a tactical request.");

            if (config.DcsIntelThreatCircleEnabled)
            {
                if (config.DcsIntelThreatCircleDefaultRadiusNm <= 0)
                    Warn($"DcsIntelThreatCircleDefaultRadiusNm ({config.DcsIntelThreatCircleDefaultRadiusNm}) must be greater than 0.");

                if (config.DcsIntelThreatCircleMaxRadiusNm < config.DcsIntelThreatCircleDefaultRadiusNm)
                    Warn($"DcsIntelThreatCircleMaxRadiusNm ({config.DcsIntelThreatCircleMaxRadiusNm}) is smaller than the default radius " +
                         $"({config.DcsIntelThreatCircleDefaultRadiusNm}) - every circle will be clamped down to the maximum.");

                if (config.DcsIntelThreatCirclePollSeconds < 5)
                    Warn($"DcsIntelThreatCirclePollSeconds ({config.DcsIntelThreatCirclePollSeconds}) is below the 5 second minimum and will be raised to it.");

                if (config.DcsIntelThreatCircleDurationMinutes <= 0)
                    Warn($"DcsIntelThreatCircleDurationMinutes ({config.DcsIntelThreatCircleDurationMinutes}) must be greater than 0.");

                if (config.DcsIntelThreatCircleMergedCalls &&
                    (config.DcsIntelThreatCircleMergedRangeNm < 0.5 || config.DcsIntelThreatCircleMergedRangeNm > 10))
                    Warn($"DcsIntelThreatCircleMergedRangeNm ({config.DcsIntelThreatCircleMergedRangeNm}) is outside 0.5 to 10 NM and will be clamped.");

                if (config.DcsIntelThreatCircleFadedCalls &&
                    (config.DcsIntelThreatCircleFadedSeconds < 10 || config.DcsIntelThreatCircleFadedSeconds > 600))
                    Warn($"DcsIntelThreatCircleFadedSeconds ({config.DcsIntelThreatCircleFadedSeconds}) is outside 10 to 600 s and will be clamped.");

                if (config.DcsIntelThreatCircleMergedCalls &&
                    (config.DcsIntelThreatCircleClosePollSeconds < 2 || config.DcsIntelThreatCircleClosePollSeconds > 60))
                    Warn($"DcsIntelThreatCircleClosePollSeconds ({config.DcsIntelThreatCircleClosePollSeconds}) is outside 2 to 60 s and will be clamped.");

                if (config.DcsIntelThreatCircleMergedCalls &&
                    config.DcsIntelThreatCircleCloseRangeNm < config.DcsIntelThreatCircleMergedRangeNm)
                    Warn($"DcsIntelThreatCircleCloseRangeNm ({config.DcsIntelThreatCircleCloseRangeNm}) is smaller than the merged range " +
                         $"({config.DcsIntelThreatCircleMergedRangeNm}) - the faster sweeps would start too late to catch a merge; the merged range is used instead.");

                if ((config.DcsIntelThreatCircleTriggers?.Count ?? 0) == 0)
                    Warn("DcsIntelThreatCircleEnabled is true but no trigger phrases are configured - a threat circle can never be requested.");
            }
        }

        if (config.ChatBridgeEnabled)
        {
            if (string.IsNullOrWhiteSpace(config.ChatBridgeFolder))
            {
                Warn("ChatBridgeEnabled is true, but ChatBridgeFolder is empty - requests typed into the chat will not be picked up. " +
                     "Set it to <Saved Games of the DCS server>\\Darkstar\\ChatBridge.");
            }
            else
            {
                // The one mistake this feature cannot report any other way: hook and bot looking at
                // two different folders. Both run happily, and the pilot simply hears nothing.
                var problem = ChatBridge.FolderProblem(config.ChatBridgeFolder);
                if (problem != null)
                    Warn($"ChatBridgeFolder is {config.ChatBridgeFolder}: {problem}");
            }

            if (!config.DcsGrpcEnabled)
                Warn("ChatBridgeEnabled is true, but DcsGrpcEnabled is false - only the radio check can be answered from the chat; " +
                     "every other call needs mission data.");

            if (config.ChatBridgeMaxAgeSeconds < 2)
                Warn($"ChatBridgeMaxAgeSeconds ({config.ChatBridgeMaxAgeSeconds}) is below 2 and will be raised to 2.");
        }

        if (config.AckEnabled)
        {
            if (config.AckAfterSeconds <= 0)
                Warn($"AckAfterSeconds ({config.AckAfterSeconds}) must be greater than 0 - the acknowledgement would otherwise be sent before the pilot has even finished speaking.");

            if (string.IsNullOrWhiteSpace(config.AckMessage))
                Warn("AckEnabled is true but AckMessage is empty - no acknowledgement will be sent.");
        }
    }
}
