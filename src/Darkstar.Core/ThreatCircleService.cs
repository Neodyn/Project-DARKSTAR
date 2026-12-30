using System.Collections.Concurrent;

namespace Darkstar;

/// <summary>One standing threat watch around a pilot's aircraft.</summary>
public sealed class ThreatCircle
{
    /// <summary>The pilot's unmodified SRS name - used to find their aircraft on every sweep.</summary>
    public required string RawPlayerName { get; init; }

    /// <summary>The pilot's callsign as spoken on the radio ("Enfield 1-1").</summary>
    public required string PilotCallsign { get; init; }

    /// <summary>Frequency the warnings are transmitted on - the one the request came in on.</summary>
    public required double FrequencyHz { get; init; }

    public required int SenderCoalition { get; init; }
    public required double RadiusNm { get; init; }
    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
    public required DateTime ExpiresAt { get; init; }

    /// <summary>
    /// Units already reported to this pilot. Each contact is announced at most once for the life
    /// of the circle, so a contact loitering near the edge can't turn into a stream of warnings.
    /// </summary>
    public HashSet<string> AnnouncedUnits { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Consecutive sweeps in which the pilot could not be located (slot left, shot down, logged off).</summary>
    public int MissedPilotLookups { get; set; }

    /// <summary>The contacts warned about, followed until they fade or are splashed - see <see cref="ThreatCircleCalls"/>.</summary>
    public Dictionary<string, TrackedContact> Tracked { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Contacts this pilot was told "merged" for - once each.</summary>
    public HashSet<string> MergedUnits { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Contacts already called splashed - DCS sends a kill, a crash and a dead for one loss.</summary>
    public HashSet<string> SplashedUnits { get; } = new(StringComparer.OrdinalIgnoreCase);

    public DateTime LastMergedCallAt { get; set; } = DateTime.MinValue;

    /// <summary>The pilot's DCS unit name, from the last sweep - who "good kill" is for.</summary>
    public string? PilotUnitName { get; set; }

    /// <summary>When the watch loop sweeps this circle next: sooner with a jet close by.</summary>
    public DateTime NextSweepAt { get; set; } = DateTime.MinValue;

    /// <summary>Starts following a contact (or refreshes it).</summary>
    public void Track(ThreatContactReport contact, DateTime now)
    {
        if (!Tracked.TryGetValue(contact.UnitName, out var tracked))
            Tracked[contact.UnitName] = tracked = new TrackedContact { UnitName = contact.UnitName };
        tracked.Update(contact, now);
    }
}

/// <summary>A warning that is ready to be transmitted.</summary>
public sealed class ThreatCircleAlert
{
    public required ThreatCircle Circle { get; init; }
    /// <summary>The spoken text, without the "&lt;pilot&gt;, this is &lt;callsign&gt;" prefix the bot adds.</summary>
    public required string SpokenText { get; init; }
}

/// <summary>
/// Keeps the standing threat circles and sweeps them on a timer: whenever a hostile aircraft or
/// helicopter is inside a pilot's circle for the first time, the pilot gets a warning on the
/// frequency they requested the circle on. After that the circle stays with the engagement -
/// <b>merged</b>, <b>faded</b> and <b>splash</b>, decided by <see cref="ThreatCircleCalls"/>. With a
/// jet inside <c>DcsIntelThreatCircleCloseRangeNm</c> the circle is swept at the faster close-range
/// pace, or a merge would fall between two sweeps.
///
/// A circle ends when the pilot cancels it by radio, when its time limit runs out, or when the
/// pilot disappears from the mission (left the slot, logged off, was shot down) - checked by the
/// sweep itself, so nothing keeps running for an aircraft that no longer exists.
///
/// The service only produces the text; transmitting is left to the caller through the callback
/// passed to <see cref="RunAsync"/>, which keeps this class free of any radio/SRS dependency.
/// </summary>
public sealed class ThreatCircleService
{
    /// <summary>Consecutive failed pilot lookups before a circle is dropped (~3 sweeps of grace).</summary>
    private const int MaxMissedPilotLookups = 3;

    private readonly AppConfig _config;
    private readonly DcsIntelService _intel;

    /// <summary>Active circles, keyed by pilot name + frequency so one pilot can watch two radios.</summary>
    private readonly ConcurrentDictionary<string, ThreatCircle> _circles = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Aircraft lost in the mission, waiting for the watch loop to tell the circles.</summary>
    private readonly ConcurrentQueue<CombatEvent> _losses = new();

    /// <summary>How often the watch loop looks whether a circle is due, or a splash is to be said.</summary>
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    public ThreatCircleService(AppConfig config, DcsIntelService intel)
    {
        _config = config;
        _intel = intel;
    }

    public int ActiveCount => _circles.Count;

    /// <summary>
    /// The players with a circle running right now, by the raw name they were started under - for
    /// the radio wheel, which greys out "Off" for everybody else. Values of a concurrent
    /// dictionary are a snapshot, so the watch loop may change the circles while this reads.
    /// </summary>
    public IReadOnlyList<string> PlayersWithCircle()
    {
        var now = DateTime.UtcNow;
        return _circles.Values
            .Where(c => c.ExpiresAt > now)
            .Select(c => c.RawPlayerName)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Identifies a circle by pilot and frequency. Uses the canonical form of the name, so a
    /// pilot who rejoins with their squadron tag written differently - or with a stray space -
    /// can still cancel the circle they set up, instead of being told they have none.
    /// </summary>
    private static string KeyFor(string rawPlayerName, double frequencyHz) =>
        $"{PilotNames.CanonicalKey(rawPlayerName)}@{Math.Round(frequencyHz)}";

    /// <summary>
    /// Starts (or replaces) a pilot's threat circle and returns the spoken confirmation. Contacts
    /// that are already inside when the circle is set up are counted in the confirmation and
    /// marked as announced, so the pilot isn't buried under warnings a second later.
    /// </summary>
    public async Task<string> StartAsync(string rawPlayerName, string pilotCallsign, double frequencyHz,
        int senderCoalition, string transcript, CancellationToken cancellationToken = default)
    {
        var radiusNm = _intel.ParseRequestedRadiusNm(transcript);

        // Replacing one's own circle is always allowed; the limit is about how many different
        // pilots can be watched at once, since every circle costs a mission query per sweep.
        var key = KeyFor(rawPlayerName, frequencyHz);
        if (!_circles.ContainsKey(key) && _circles.Count >= Math.Max(1, _config.DcsIntelThreatCircleMaxActive))
            return _config.DcsIntelThreatCircleBusyReply;

        var scan = await _intel.ScanForThreatsAsync(rawPlayerName, senderCoalition, radiusNm, cancellationToken);

        if (!scan.DataAvailable)
            return _config.DcsIntelUnavailableReply;

        // A circle that follows the pilot needs the pilot's aircraft - without it there is no centre.
        if (!scan.PilotFound)
            return _config.DcsIntelThreatCircleNoPilotReply;

        var circle = new ThreatCircle
        {
            RawPlayerName = rawPlayerName,
            PilotCallsign = pilotCallsign,
            FrequencyHz = frequencyHz,
            SenderCoalition = senderCoalition,
            RadiusNm = radiusNm,
            ExpiresAt = DateTime.UtcNow.AddMinutes(Math.Max(1, _config.DcsIntelThreatCircleDurationMinutes))
        };

        // Counted in the confirmation, so not warned about again - but followed like any other, so
        // they can still merge, fade or be splashed.
        var startedAt = DateTime.UtcNow;
        circle.PilotUnitName = scan.PilotUnitName;
        foreach (var contact in scan.Contacts)
        {
            circle.AnnouncedUnits.Add(contact.UnitName);
            circle.Track(contact, startedAt);
        }

        _circles[key] = circle;

        Logger.Log($"[ThreatCircle] Active for \"{pilotCallsign}\" ({rawPlayerName}) on " +
                   $"{frequencyHz / 1_000_000:0.000} MHz: {radiusNm:0} NM, {scan.Contacts.Count} contact(s) already inside, " +
                   $"expires in {_config.DcsIntelThreatCircleDurationMinutes} min.");

        return _intel.FormatThreatCircleConfirmation(radiusNm, scan.Contacts.Count);
    }

    /// <summary>Cancels the pilot's circle on this frequency and returns the spoken confirmation.</summary>
    public string Cancel(string rawPlayerName, double frequencyHz)
    {
        if (_circles.TryRemove(KeyFor(rawPlayerName, frequencyHz), out var circle))
        {
            Logger.Log($"[ThreatCircle] Cancelled by \"{circle.PilotCallsign}\" on {frequencyHz / 1_000_000:0.000} MHz.");
            return _config.DcsIntelThreatCircleCancelledReply;
        }

        return _config.DcsIntelThreatCircleNoneActiveReply;
    }

    /// <summary>Drops every circle - used on shutdown and when the bot loses its SRS connection.</summary>
    public void Clear() => _circles.Clear();

    /// <summary>
    /// An aircraft lost in the mission, for the splash calls. Queued and said by the watch loop, on
    /// the same thread as the sweeps, so a circle's memory is never changed from two places at once.
    /// </summary>
    public void ReportLoss(CombatEvent loss)
    {
        if (!_circles.IsEmpty && loss.VictimIsAircraft)
            _losses.Enqueue(loss);
    }

    /// <summary>
    /// Reads the mission's kill, crash and dead events into <see cref="ReportLoss"/> until
    /// cancelled, reconnecting when the stream drops. Only worth running with splash calls on.
    /// </summary>
    public async Task WatchLossesAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var channel = DcsGrpcChannels.For(_config.DcsGrpcAddress);
                var headers = DcsGrpcChannels.HeadersFor(_config.DcsGrpcApiKey);

                await foreach (var loss in DcsCombatEvents.StreamAsync(channel, headers, stoppingToken))
                    ReportLoss(loss);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Logger.Debug($"[ThreatCircle] Event stream dropped, reconnecting: {ex.Message}");
                try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    /// <summary>
    /// Sweeps all active circles until cancelled. <paramref name="onAlert"/> is invoked for every
    /// call to make - warnings in range order, merged, faded, splash; the caller transmits it.
    /// </summary>
    public async Task RunAsync(Func<ThreatCircleAlert, Task> onAlert, CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(_config.DcsIntelThreatCirclePollSeconds, 5, 300));
        var closeInterval = TimeSpan.FromSeconds(Math.Clamp(_config.DcsIntelThreatCircleClosePollSeconds, 2, 60));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(Tick, stoppingToken);

                if (_circles.IsEmpty)
                {
                    _losses.Clear();
                    continue;
                }

                var rules = ThreatWatchRules.From(_config);
                await SaySplashesAsync(rules, onAlert, stoppingToken);

                foreach (var (key, circle) in _circles.ToArray())
                {
                    stoppingToken.ThrowIfCancellationRequested();

                    var now = DateTime.UtcNow;
                    if (now >= circle.ExpiresAt)
                    {
                        _circles.TryRemove(key, out _);
                        Logger.Log($"[ThreatCircle] Expired for \"{circle.PilotCallsign}\" after " +
                                   $"{_config.DcsIntelThreatCircleDurationMinutes} min.");
                        continue;
                    }

                    // The first sweep a whole interval after the circle was set up, like before.
                    if (circle.NextSweepAt == DateTime.MinValue)
                        circle.NextSweepAt = circle.CreatedAt + interval;
                    if (now < circle.NextSweepAt) continue;

                    var close = await SweepAsync(key, circle, rules, onAlert, stoppingToken);
                    circle.NextSweepAt = DateTime.UtcNow + (close ? closeInterval : interval);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                // A failing sweep must never kill the loop - the next one may well succeed
                // (mission reloading, server briefly unreachable, ...).
                Logger.Log($"[ThreatCircle] Sweep failed: {ex.Message}");
            }
        }
    }

    private async Task SaySplashesAsync(ThreatWatchRules rules, Func<ThreatCircleAlert, Task> onAlert,
        CancellationToken stoppingToken)
    {
        while (_losses.TryDequeue(out var loss))
        {
            foreach (var circle in _circles.Values)
            {
                var call = ThreatCircleCalls.Splash(circle, loss, rules);
                if (call == null) continue;

                stoppingToken.ThrowIfCancellationRequested();
                Logger.Log($"[ThreatCircle] \"{circle.PilotCallsign}\": {loss.VictimUnitName} ({loss.VictimType}) " +
                           $"{(call.Kind == ThreatWatchCallKind.GoodKill ? "shot down by them" : "destroyed")} - splash.");
                await onAlert(new ThreatCircleAlert { Circle = circle, SpokenText = _intel.FormatWatchCall(call) });
            }
        }
    }

    /// <summary>One sweep of one circle. True when a jet is close enough for the close-range pace.</summary>
    private async Task<bool> SweepAsync(string key, ThreatCircle circle, ThreatWatchRules rules,
        Func<ThreatCircleAlert, Task> onAlert, CancellationToken stoppingToken)
    {
        var scan = await _intel.ScanForThreatsAsync(circle.RawPlayerName, circle.SenderCoalition, circle.RadiusNm, stoppingToken);

        if (!scan.DataAvailable)
        {
            // Mission data temporarily unreadable - keep the circle, just skip this sweep.
            Logger.Debug($"[ThreatCircle] Sweep skipped for \"{circle.PilotCallsign}\": {scan.Error}");
            return false;
        }

        if (!scan.PilotFound)
        {
            circle.MissedPilotLookups++;
            if (circle.MissedPilotLookups >= MaxMissedPilotLookups)
            {
                _circles.TryRemove(key, out _);
                Logger.Log($"[ThreatCircle] Dropped for \"{circle.PilotCallsign}\" - aircraft no longer in the mission.");
            }
            return false;
        }

        circle.MissedPilotLookups = 0;

        // Only contacts that were never reported to this pilot before, closest first and capped
        // per sweep, so a whole incoming package can't monopolize the frequency; the rest follow
        // on the next sweeps. Merged comes before them and faded after: see ThreatCircleCalls.
        var calls = ThreatCircleCalls.Evaluate(circle, scan, DateTime.UtcNow, rules);

        foreach (var call in calls)
        {
            stoppingToken.ThrowIfCancellationRequested();

            var where = call.Report == null ? "" :
                $" at {call.Report.RangeNm:0} NM, bearing {call.Report.BearingDegrees:000}, {call.Report.Aspect}";
            Logger.Log(call.Kind == ThreatWatchCallKind.Threat
                ? $"[ThreatCircle] \"{circle.PilotCallsign}\": {call.UnitName} ({call.Type}) entered{where}."
                : $"[ThreatCircle] \"{circle.PilotCallsign}\": {call.UnitName} ({call.Type}) {call.Kind.ToString().ToLowerInvariant()}{where}.");

            await onAlert(new ThreatCircleAlert
            {
                Circle = circle,
                SpokenText = _intel.FormatWatchCall(call)
            });
        }

        return ThreatCircleCalls.IsClose(scan, rules);
    }
}
