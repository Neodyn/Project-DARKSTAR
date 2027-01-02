namespace Darkstar;

/// <summary>
/// A tower that notices what happens on its airfield: when a pilot takes off, it says "airborne"
/// and hands them to the tactical radio; when they land, it welcomes them back. Nobody has to ask.
///
/// WHERE IT COMES FROM: DCS raises a takeoff and a landing event for every aircraft, with the
/// airbase it happened at, and DCS-gRPC streams them (<c>MissionService.StreamEvents</c>, the same
/// stream the F10 menu already reads). This class decides what to do with one; the stream itself is
/// <see cref="DcsFlightEvents"/>, the transmission the bot's.
///
/// WHO SPEAKS: the tower of that airfield - a radio answering airfield requests whose callsign is
/// the airfield's ("Batumi Tower", as the tower generator on CH4 names them). With no such radio,
/// a single airfield radio serves every airfield ("Tower"); with several and none named for the
/// field, nobody does, because picking one would be a guess.
///
/// WHEN IT STAYS SILENT - and the rules are strict on purpose, for the same reason as the tune-in
/// greeting: SRS has no unicast, every word reaches everybody on the frequency.
/// <list type="bullet">
/// <item>Only for human pilots - an AI flight taking off is nobody's business on the radio.</item>
/// <item>Only when SRS shows that pilot tuned to the tower's frequency. A call to somebody already
/// on the AWACS frequency is heard by everybody but them. A pilot whose SRS name cannot be matched
/// to their DCS name counts as not tuned: in doubt, silent.</item>
/// <item>Not for the other coalition when the bot keeps to its own.</item>
/// <item>A touch-and-go is not a landing: the welcome waits a few seconds and is dropped if the
/// pilot is airborne again, and the takeoff right after a landing is not called either.</item>
/// <item>Each pilot at most once per kind of call within <see cref="RepeatGap"/> - a bounced
/// landing raises several landing events.</item>
/// </list>
/// </summary>
public static class TowerCalls
{
    /// <summary>A takeoff or a landing.</summary>
    public enum Kind { Departure, Arrival }

    /// <summary>One event as the tower sees it - everything needed is in the DCS event itself.</summary>
    /// <param name="PlayerName">The DCS player name; empty for an AI aircraft.</param>
    /// <param name="Coalition">1 red, 2 blue, 0 unknown - SRS's numbering, as everywhere in the bot.</param>
    /// <param name="AirbaseName">The airbase as DCS names it ("Batumi"); empty when there was none.</param>
    /// <param name="AirbaseDisplayName">The prettier name, when DCS has one.</param>
    /// <param name="IsAirdrome">False for a FARP, a helipad or a ship.</param>
    public sealed record FlightEvent(Kind Kind, string PlayerName, int Coalition, string AirbaseName,
        string AirbaseDisplayName, bool IsAirdrome);

    /// <summary>A radio as the tower calls need it.</summary>
    public sealed record Radio(double FrequencyHz, string Callsign, bool Airfield, bool Tactical);

    /// <summary>How long the welcome waits, so a touch-and-go can cancel it.</summary>
    public static readonly TimeSpan ArrivalDelay = TimeSpan.FromSeconds(8);

    /// <summary>A takeoff this soon after a landing is the same circuit, not a departure.</summary>
    public static readonly TimeSpan TouchAndGoWindow = TimeSpan.FromSeconds(90);

    /// <summary>The same call to the same pilot again within this is a bounce or a duplicate event.</summary>
    public static readonly TimeSpan RepeatGap = TimeSpan.FromSeconds(60);

    /// <summary>
    /// The tower that speaks for an airbase, or null. See the class summary for the order.
    /// </summary>
    public static Radio? TowerFor(string airbaseName, string airbaseDisplayName, bool isAirdrome,
        IReadOnlyList<Radio> radios, string? callsignSuffix)
    {
        if (string.IsNullOrWhiteSpace(airbaseName)) return null;

        var towers = radios.Where(r => r.Airfield).ToList();
        if (towers.Count == 0) return null;

        // The airfield's own tower: named the way the generator names it. Compared with the
        // spacing and case of a hand-typed callsign not mattering.
        // The whole name first: of two airfields that shorten to the same callsign, each has its own.
        var airbase = new Airfield { Name = airbaseName, DisplayName = airbaseDisplayName };
        var whole = PilotNames.CanonicalKey(TowerPlan.CallsignFor(airbase, callsignSuffix, wholeName: true));
        var expected = PilotNames.CanonicalKey(TowerPlan.CallsignFor(airbase, callsignSuffix));
        var named = towers.Where(r => PilotNames.CanonicalKey(r.Callsign) == whole).ToList();
        if (named.Count == 0) named = towers.Where(r => PilotNames.CanonicalKey(r.Callsign) == expected).ToList();
        if (named.Count == 1) return named[0];
        if (named.Count > 1) return null;   // two radios claiming one airfield - not ours to choose

        // One tower for everything - but only at a real airfield. A generic "Tower" welcoming a
        // helicopter back to a FARP, or a pilot onto a carrier, would be the wrong voice entirely.
        return towers.Count == 1 && isAirdrome ? towers[0] : null;
    }

    /// <summary>
    /// Whether SRS shows this pilot tuned to the frequency. Matched by name, which is all the two
    /// worlds share: the DCS player name and the SRS name are normally the same string, and where a
    /// squadron writes "CALLSIGN | handle" either half is enough. No match is no.
    /// </summary>
    public static bool IsTunedTo(IEnumerable<TuneInGreeting.ClientRadios> clients, string playerName,
        double frequencyHz, string? separator)
    {
        var wanted = PilotNames.Split(playerName, separator);
        var wantedFull = PilotNames.CanonicalKey(wanted.Raw);
        var wantedHandle = PilotNames.CanonicalKey(wanted.Handle);
        if (wantedFull.Length == 0) return false;

        foreach (var client in clients)
        {
            var parts = PilotNames.Split(client.Name, separator);
            var same = PilotNames.CanonicalKey(parts.Raw) == wantedFull
                       || (wantedHandle.Length > 0 && PilotNames.CanonicalKey(parts.Handle) == wantedHandle);
            if (!same) continue;

            if (client.Frequencies.Any(f => Math.Round(f) == Math.Round(frequencyHz))) return true;
        }
        return false;
    }

    /// <summary>
    /// The sentence. <c>{pilot}</c>, <c>{tower}</c> and, for a departure, <c>{handoff}</c> -
    /// "Contact Overlord on two five one decimal zero." when exactly one other radio answers
    /// tactical requests, nothing otherwise. Empty template = that call is switched off.
    /// </summary>
    public static string Build(Kind kind, string? pilotName, string towerCallsign, RadioRoles.Handler? handoff,
        AppConfig config)
    {
        var template = kind == Kind.Departure ? config.TowerDepartureText : config.TowerArrivalText;
        if (string.IsNullOrWhiteSpace(template)) return "";

        var handoffText = handoff == null
            ? ""
            : $"Contact {PilotNames.ForSpeech(handoff.Callsign)} on " +
              RadioRoles.SpeakFrequency(handoff.FrequencyHz, config.DcsIntelSlowSpeech) + ".";

        var text = template
            .Replace("{pilot}", PilotNames.ForSpeech(pilotName), StringComparison.OrdinalIgnoreCase)
            .Replace("{tower}", PilotNames.ForSpeech(towerCallsign), StringComparison.OrdinalIgnoreCase)
            .Replace("{handoff}", handoffText, StringComparison.OrdinalIgnoreCase);

        return TuneInGreeting.Tidy(text);
    }

    /// <summary>
    /// What has been called for whom, so bounces, duplicates and touch-and-goes stay quiet. One
    /// instance per bot run; thread-safe, since events and the delayed welcomes run concurrently.
    /// </summary>
    public sealed class State
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, DateTime> _lastLanding = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> _lastTakeoff = new(StringComparer.Ordinal);
        private readonly Dictionary<(string, Kind), DateTime> _lastCall = new();

        /// <summary>Pilots remembered at most; the oldest are dropped. A server never gets near it.</summary>
        public const int MaxRemembered = 500;

        /// <summary>
        /// A landing happened. Returns its time stamp, which the delayed welcome hands back to
        /// <see cref="ShouldWelcome"/> to find out whether the pilot took off again meanwhile.
        /// </summary>
        public DateTime Landed(string pilotKey, DateTime nowUtc)
        {
            lock (_gate)
            {
                Trim(_lastLanding);
                _lastLanding[pilotKey] = nowUtc;
                return nowUtc;
            }
        }

        /// <summary>
        /// After <see cref="ArrivalDelay"/>: whether the welcome for the landing at
        /// <paramref name="landedAtUtc"/> should still go out.
        /// </summary>
        public bool ShouldWelcome(string pilotKey, DateTime landedAtUtc, DateTime nowUtc)
        {
            lock (_gate)
            {
                // Airborne again since: a touch-and-go. Or a later landing will welcome instead.
                if (_lastTakeoff.TryGetValue(pilotKey, out var off) && off >= landedAtUtc) return false;
                if (_lastLanding.TryGetValue(pilotKey, out var last) && last > landedAtUtc) return false;
                return Allow(pilotKey, Kind.Arrival, nowUtc);
            }
        }

        /// <summary>A takeoff happened. Whether to call it - not after a landing a moment ago.</summary>
        public bool ShouldCallDeparture(string pilotKey, DateTime nowUtc)
        {
            lock (_gate)
            {
                Trim(_lastTakeoff);
                _lastTakeoff[pilotKey] = nowUtc;

                if (_lastLanding.TryGetValue(pilotKey, out var landed) && nowUtc - landed < TouchAndGoWindow)
                    return false;
                return Allow(pilotKey, Kind.Departure, nowUtc);
            }
        }

        private bool Allow(string pilotKey, Kind kind, DateTime nowUtc)
        {
            if (_lastCall.TryGetValue((pilotKey, kind), out var last) && nowUtc - last < RepeatGap) return false;

            if (_lastCall.Count >= MaxRemembered * 2)
            {
                var oldest = _lastCall.OrderBy(e => e.Value).First().Key;
                _lastCall.Remove(oldest);
            }
            _lastCall[(pilotKey, kind)] = nowUtc;
            return true;
        }

        private static void Trim(Dictionary<string, DateTime> times)
        {
            if (times.Count < MaxRemembered) return;
            var oldest = times.OrderBy(e => e.Value).First().Key;
            times.Remove(oldest);
        }
    }

    /// <summary>The key a pilot is remembered by: the same name in any spelling is the same pilot.</summary>
    public static string PilotKey(string playerName) => PilotNames.CanonicalKey(playerName);
}
