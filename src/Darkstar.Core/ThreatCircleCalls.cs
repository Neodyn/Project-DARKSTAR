namespace Darkstar;

/// <summary>
/// What a threat circle says after the first warning: <b>merged</b> when a hostile jet is on top
/// of the pilot, <b>faded</b> when a contact that was a threat drops off the scope, <b>splash</b>
/// when one is shot down. With the first warning that turns the standing watch into company for
/// the whole engagement, not one call at the edge of it.
///
/// Pure: it decides from a sweep's result or a mission event and the circle's memory, and changes
/// only that memory. Speaking the calls and fetching the data are <see cref="ThreatCircleService"/>'s.
///
/// The brevity follows the real meanings:
/// <list type="bullet">
/// <item><b>Merged</b> - the hostile is in the same visual arena: within
/// <see cref="ThreatWatchRules.MergedRangeNm"/>. Fixed-wing only (a helicopter at three miles is a
/// threat, not a merge), at most once per <see cref="MergedMinInterval"/> per circle, once per contact.</item>
/// <item><b>Faded</b> - radar contact lost: a contact this pilot was warned about has been off the
/// scope for <see cref="ThreatWatchRules.FadedAfter"/>. Not a kill - DCS removes aircraft for other
/// reasons too - and said as such. If it pops up again it is a new threat and warned about again.</item>
/// <item><b>Splash</b> - destroyed, from DCS's kill and crash events: for a contact this pilot was
/// warned about, whoever shot it, and for any hostile aircraft this pilot shot ("good kill").</item>
/// </list>
/// </summary>
public static class ThreatCircleCalls
{
    /// <summary>The least time between two merged calls to one pilot - a furball is not a stream of "merged".</summary>
    public static readonly TimeSpan MergedMinInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// One sweep: updates what the circle knows and returns what to say, most urgent first -
    /// merged, then contacts new in the circle (at most <see cref="ThreatWatchRules.MaxNewPerSweep"/>,
    /// nearest first), then faded. <paramref name="scan"/> must have found the pilot.
    /// </summary>
    public static List<ThreatWatchCall> Evaluate(ThreatCircle circle, ThreatScanResult scan, DateTime now, ThreatWatchRules rules)
    {
        var calls = new List<ThreatWatchCall>();
        if (!scan.PilotFound) return calls;

        if (!string.IsNullOrEmpty(scan.PilotUnitName))
            circle.PilotUnitName = scan.PilotUnitName;

        // Everything still on the scope keeps its last-seen time, inside the circle or not: a
        // contact that turned away is not a contact that faded.
        foreach (var name in scan.OnScope)
        {
            if (circle.Tracked.TryGetValue(name, out var seen))
                seen.LastSeen = now;
        }

        foreach (var contact in scan.Contacts)
        {
            if (circle.Tracked.TryGetValue(contact.UnitName, out var tracked))
                tracked.Update(contact, now);
        }

        // Merged: the closest jet inside the range that was not merged with yet. Any others in the
        // range are merged with in the same breath - one call for one merge.
        if (rules.MergedCalls)
        {
            var merging = scan.Contacts
                .Where(c => !c.IsHelicopter && c.RangeNm <= rules.MergedRangeNm && !circle.MergedUnits.Contains(c.UnitName))
                .ToList();

            if (merging.Count > 0 && now - circle.LastMergedCallAt >= MergedMinInterval)
            {
                foreach (var contact in merging)
                {
                    circle.MergedUnits.Add(contact.UnitName);
                    // A jet that appears already merged needs no separate threat call as well.
                    circle.AnnouncedUnits.Add(contact.UnitName);
                    circle.Track(contact, now);
                }

                circle.LastMergedCallAt = now;
                calls.Add(new ThreatWatchCall(ThreatWatchCallKind.Merged, merging[0].UnitName, merging[0].Type, merging[0]));
            }
        }

        foreach (var contact in scan.Contacts
                     .Where(c => !circle.AnnouncedUnits.Contains(c.UnitName))
                     .Take(Math.Max(1, rules.MaxNewPerSweep)))
        {
            circle.AnnouncedUnits.Add(contact.UnitName);
            circle.Track(contact, now);
            calls.Add(new ThreatWatchCall(ThreatWatchCallKind.Threat, contact.UnitName, contact.Type, contact));
        }

        // Faded: off the scope for long enough. Dropped from the circle's memory either way, so a
        // contact that comes back is warned about as what it then is - a new threat.
        foreach (var tracked in circle.Tracked.Values.ToList())
        {
            if (now - tracked.LastSeen < rules.FadedAfter) continue;

            circle.Tracked.Remove(tracked.UnitName);
            circle.AnnouncedUnits.Remove(tracked.UnitName);
            circle.MergedUnits.Remove(tracked.UnitName);

            if (rules.FadedCalls)
                calls.Add(new ThreatWatchCall(ThreatWatchCallKind.Faded, tracked.UnitName, tracked.Type, tracked.LastReport));
        }

        return calls;
    }

    /// <summary>
    /// A kill or crash in the mission: the splash call for this circle, or null when it is not
    /// this pilot's business. Said once per contact, however many events DCS sends for one loss.
    /// </summary>
    public static ThreatWatchCall? Splash(ThreatCircle circle, CombatEvent loss, ThreatWatchRules rules)
    {
        if (!rules.SplashCalls || !loss.VictimIsAircraft || string.IsNullOrEmpty(loss.VictimUnitName)) return null;

        var tracked = circle.Tracked.TryGetValue(loss.VictimUnitName, out var t) ? t : null;

        // "Good kill" only for the other side: a pilot who downs a friend hears nothing from here.
        var ownKill = !string.IsNullOrEmpty(circle.PilotUnitName) &&
                      string.Equals(loss.ShooterUnitName, circle.PilotUnitName, StringComparison.OrdinalIgnoreCase) &&
                      loss.ShooterCoalition != 0 && loss.VictimCoalition != 0 && loss.ShooterCoalition != loss.VictimCoalition;

        if (tracked == null && !ownKill) return null;
        if (!circle.SplashedUnits.Add(loss.VictimUnitName)) return null;

        circle.Tracked.Remove(loss.VictimUnitName);
        circle.MergedUnits.Remove(loss.VictimUnitName);
        // Kept as announced: it is gone, and nothing about it is to be said again.
        circle.AnnouncedUnits.Add(loss.VictimUnitName);

        var type = string.IsNullOrEmpty(loss.VictimType) ? tracked?.Type ?? "" : loss.VictimType;
        return new ThreatWatchCall(ownKill ? ThreatWatchCallKind.GoodKill : ThreatWatchCallKind.Splash,
            loss.VictimUnitName, type, tracked?.LastReport);
    }

    /// <summary>
    /// Whether the circle should be swept at the close-range pace next: a contact inside
    /// <see cref="ThreatWatchRules.CloseRangeNm"/>. At a closing speed of a thousand knots a merge
    /// takes eleven seconds from ten miles to three, so the normal pace would miss most of them.
    /// </summary>
    public static bool IsClose(ThreatScanResult scan, ThreatWatchRules rules) =>
        rules.MergedCalls && scan.Contacts.Any(c => !c.IsHelicopter && c.RangeNm <= rules.CloseRangeNm);
}

/// <summary>The settings the calls follow, taken from the config once per sweep.</summary>
public sealed record ThreatWatchRules
{
    public bool MergedCalls { get; init; } = true;
    public double MergedRangeNm { get; init; } = 3;
    public bool FadedCalls { get; init; } = true;
    public TimeSpan FadedAfter { get; init; } = TimeSpan.FromSeconds(30);
    public bool SplashCalls { get; init; } = true;
    public double CloseRangeNm { get; init; } = 10;
    public int MaxNewPerSweep { get; init; } = 3;

    public static ThreatWatchRules From(AppConfig config) => new()
    {
        MergedCalls = config.DcsIntelThreatCircleMergedCalls,
        MergedRangeNm = Math.Clamp(config.DcsIntelThreatCircleMergedRangeNm, 0.5, 10),
        FadedCalls = config.DcsIntelThreatCircleFadedCalls,
        FadedAfter = TimeSpan.FromSeconds(Math.Clamp(config.DcsIntelThreatCircleFadedSeconds, 10, 600)),
        SplashCalls = config.DcsIntelThreatCircleSplashCalls,
        CloseRangeNm = Math.Max(Math.Clamp(config.DcsIntelThreatCircleCloseRangeNm, 1, 50),
                                Math.Clamp(config.DcsIntelThreatCircleMergedRangeNm, 0.5, 10)),
        MaxNewPerSweep = Math.Max(1, config.DcsIntelThreatCircleMaxAlertsPerSweep),
    };
}

public enum ThreatWatchCallKind
{
    /// <summary>A contact new in the circle - the original threat circle warning.</summary>
    Threat,
    Merged,
    Faded,
    Splash,
    /// <summary>Splash, and the pilot was the one who shot it.</summary>
    GoodKill,
}

/// <summary>One call to make.</summary>
/// <param name="Report">Where the contact was when last seen in the circle; null if it never was (a kill outside it).</param>
public sealed record ThreatWatchCall(ThreatWatchCallKind Kind, string UnitName, string Type, ThreatContactReport? Report);

/// <summary>A contact a circle warned about, followed until it fades or is splashed.</summary>
public sealed class TrackedContact
{
    public required string UnitName { get; init; }
    public string Type { get; set; } = "";
    public DateTime LastSeen { get; set; }
    /// <summary>The last time it was seen inside the circle - what a faded call reports.</summary>
    public ThreatContactReport? LastReport { get; set; }

    internal void Update(ThreatContactReport contact, DateTime now)
    {
        LastSeen = now;
        LastReport = contact;
        if (!string.IsNullOrEmpty(contact.Type)) Type = contact.Type;
    }
}

/// <summary>
/// An aircraft lost in the mission, from DCS-gRPC's kill, crash and dead events (see
/// <see cref="DcsCombatEvents"/>). The shooter is only known from a kill event.
/// </summary>
public sealed record CombatEvent(
    string VictimUnitName,
    string VictimType,
    int VictimCoalition,
    bool VictimIsAircraft,
    string? ShooterUnitName = null,
    int ShooterCoalition = 0);
