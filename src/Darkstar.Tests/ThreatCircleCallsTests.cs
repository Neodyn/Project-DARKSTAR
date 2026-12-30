using RurouniJones.Dcs.Grpc.V0.Common;
using static Darkstar.Tests.Test;

namespace Darkstar.Tests;

/// <summary>
/// Merged, faded, splash: what a threat circle says after its first warning. Each call has one
/// way to be wrong that matters on the radio - "merged" for a helicopter or every few seconds in a
/// furball, "faded" for a contact that only turned away, "splash" for one that only left, "good
/// kill" for a friend - and those are what is checked here, sweep by sweep.
/// </summary>
internal static class ThreatCircleCallsTests
{
    private static ThreatContactReport Contact(string unit, double range, string type = "MiG-29A", bool helicopter = false) =>
        new() { UnitName = unit, GroupName = unit, Type = type, RangeNm = range, BearingDegrees = 45, Aspect = "hot", IsHelicopter = helicopter };

    private static ThreatScanResult Scan(params ThreatContactReport[] inside) => Scan(inside, Array.Empty<string>());

    private static ThreatScanResult Scan(ThreatContactReport[] inside, string[] alsoOnScope) => new()
    {
        DataAvailable = true,
        PilotFound = true,
        PilotUnitName = "Enfield 1-1 unit",
        Contacts = inside.OrderBy(c => c.RangeNm).ToList(),
        OnScope = inside.Select(c => c.UnitName).Concat(alsoOnScope).ToHashSet(StringComparer.OrdinalIgnoreCase),
    };

    private static ThreatCircle NewCircle() => new()
    {
        RawPlayerName = "Enfield 1-1 | Viper",
        PilotCallsign = "Enfield 1-1",
        FrequencyHz = 251_000_000,
        SenderCoalition = 2,
        RadiusNm = 40,
        ExpiresAt = DateTime.UtcNow.AddHours(1),
    };

    private static string Kinds(IEnumerable<ThreatWatchCall> calls) => string.Join(",", calls.Select(c => c.Kind));

    public static void Run()
    {
        var rules = new ThreatWatchRules { MaxNewPerSweep = 2 };
        var t = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

        Section("Threat, then merged");

        var circle = NewCircle();
        var calls = ThreatCircleCalls.Evaluate(circle, Scan(Contact("Bandit 1", 25)), t, rules);
        Eq("a contact entering is warned about, as before", Kinds(calls), "Threat");
        Check("and followed from then on", circle.Tracked.ContainsKey("Bandit 1"));
        Check("the pilot's unit is remembered, for good kills", circle.PilotUnitName == "Enfield 1-1 unit");

        calls = ThreatCircleCalls.Evaluate(circle, Scan(Contact("Bandit 1", 9)), t.AddSeconds(15), rules);
        Eq("closing, but outside the merge: nothing new to say", Kinds(calls), "");
        Check("but close enough for the faster sweeps", ThreatCircleCalls.IsClose(Scan(Contact("Bandit 1", 9)), rules));
        Check("which a contact at twenty miles is not", !ThreatCircleCalls.IsClose(Scan(Contact("Bandit 1", 20)), rules));

        calls = ThreatCircleCalls.Evaluate(circle, Scan(Contact("Bandit 1", 2.5)), t.AddSeconds(18), rules);
        Eq("inside three miles: merged", Kinds(calls), "Merged");
        calls = ThreatCircleCalls.Evaluate(circle, Scan(Contact("Bandit 1", 1)), t.AddSeconds(21), rules);
        Eq("and only once for that contact", Kinds(calls), "");

        calls = ThreatCircleCalls.Evaluate(circle, Scan(Contact("Bandit 1", 1), Contact("Bandit 2", 2)), t.AddSeconds(24), rules);
        Eq("a second jet merging within 30 seconds is not a second merged call - it is warned about instead",
            Kinds(calls), "Threat");
        circle.MergedUnits.Remove("Bandit 2");
        calls = ThreatCircleCalls.Evaluate(circle, Scan(Contact("Bandit 1", 1), Contact("Bandit 2", 2)), t.AddSeconds(50), rules);
        Eq("after 30 seconds it may be", Kinds(calls), "Merged");

        var fresh = NewCircle();
        calls = ThreatCircleCalls.Evaluate(fresh, Scan(Contact("Popup", 2)), t, rules);
        Eq("a jet that appears already merged gets the merged call and no separate warning", Kinds(calls), "Merged");

        var heli = NewCircle();
        calls = ThreatCircleCalls.Evaluate(heli, Scan(Contact("Hind", 1, "Mi-24P", helicopter: true)), t, rules);
        Eq("a helicopter at a mile is a threat, never a merge", Kinds(calls), "Threat");
        Check("and no reason for the faster sweeps", !ThreatCircleCalls.IsClose(Scan(Contact("Hind", 1, "Mi-24P", helicopter: true)), rules));

        var off = NewCircle();
        calls = ThreatCircleCalls.Evaluate(off, Scan(Contact("Popup", 2)), t, rules with { MergedCalls = false });
        Eq("merged calls off: the old warning", Kinds(calls), "Threat");

        Section("Faded");

        circle = NewCircle();
        ThreatCircleCalls.Evaluate(circle, Scan(Contact("Bandit 1", 25)), t, rules);
        calls = ThreatCircleCalls.Evaluate(circle, Scan(Array.Empty<ThreatContactReport>(), new[] { "Bandit 1" }), t.AddSeconds(60), rules);
        Eq("out of the circle but still on the scope is not faded", Kinds(calls), "");

        calls = ThreatCircleCalls.Evaluate(circle, Scan(), t.AddSeconds(75), rules);
        Eq("gone for 15 seconds: not yet", Kinds(calls), "");
        calls = ThreatCircleCalls.Evaluate(circle, Scan(), t.AddSeconds(90), rules);
        Eq("gone for 30: faded", Kinds(calls), "Faded");
        Check("reported where it was last seen in the circle", calls[0].Report is { RangeNm: 25 });
        Check("and forgotten", !circle.Tracked.ContainsKey("Bandit 1") && !circle.AnnouncedUnits.Contains("Bandit 1"));

        calls = ThreatCircleCalls.Evaluate(circle, Scan(Contact("Bandit 1", 20)), t.AddSeconds(120), rules);
        Eq("if it pops up again, it is a new threat", Kinds(calls), "Threat");

        var quiet = NewCircle();
        ThreatCircleCalls.Evaluate(quiet, Scan(Contact("Bandit 1", 25)), t, rules);
        calls = ThreatCircleCalls.Evaluate(quiet, Scan(), t.AddSeconds(90), rules with { FadedCalls = false });
        Eq("faded calls off: nothing said, but still forgotten", Kinds(calls) + quiet.Tracked.Count, "0");

        Section("Splash");

        circle = NewCircle();
        ThreatCircleCalls.Evaluate(circle, Scan(Contact("Bandit 1", 25)), t, rules);

        var byOther = new CombatEvent("Bandit 1", "MiG-29A", 1, true, "Colt 1-1 unit", 2);
        var splash = ThreatCircleCalls.Splash(circle, byOther, rules);
        Check("a contact the pilot was warned about, shot down by anybody: splash", splash?.Kind == ThreatWatchCallKind.Splash);
        Check("once, however many events DCS sends for it",
            ThreatCircleCalls.Splash(circle, new CombatEvent("Bandit 1", "MiG-29A", 1, true), rules) == null);
        Check("and it will not fade afterwards",
            ThreatCircleCalls.Evaluate(circle, Scan(), t.AddSeconds(120), rules).Count == 0);

        var ownKill = new CombatEvent("Stranger", "Su-27", 1, true, "Enfield 1-1 unit", 2);
        Check("a hostile the pilot shot, even one never in the circle: good kill",
            ThreatCircleCalls.Splash(circle, ownKill, rules) is { Kind: ThreatWatchCallKind.GoodKill, Type: "Su-27" });

        var fratricide = new CombatEvent("Colt 1-2 unit", "F-16C_50", 2, true, "Enfield 1-1 unit", 2);
        Check("a friend the pilot shot: nothing", ThreatCircleCalls.Splash(circle, fratricide, rules) == null);

        var elsewhere = new CombatEvent("Far away", "Su-25T", 1, true, "Colt 1-1 unit", 2);
        Check("a hostile someone else shot, that was never this pilot's threat: nothing",
            ThreatCircleCalls.Splash(circle, elsewhere, rules) == null);

        var tank = new CombatEvent("T-72 1", "T-72B", 1, false, "Enfield 1-1 unit", 2);
        Check("a tank is no splash", ThreatCircleCalls.Splash(circle, tank, rules) == null);

        var noSplash = NewCircle();
        ThreatCircleCalls.Evaluate(noSplash, Scan(Contact("Bandit 1", 25)), t, rules);
        Check("splash calls off: nothing", ThreatCircleCalls.Splash(noSplash, byOther, rules with { SplashCalls = false }) == null);

        Section("Contacts already inside when the circle starts");

        var circles = ReadSource("src/Darkstar.Core/ThreatCircleService.cs");
        Check("are counted, not warned about, but followed - they can still merge, fade or be splashed",
            circles.Contains("circle.Track(contact, startedAt);", StringComparison.Ordinal));
        Check("a jet close by means the close-range pace",
            circles.Contains("circle.NextSweepAt = DateTime.UtcNow + (close ? closeInterval : interval);", StringComparison.Ordinal));
        Check("splashes are said on the watch loop, like everything else a circle says",
            circles.Contains("await SaySplashesAsync(rules, onAlert, stoppingToken);", StringComparison.Ordinal));

        Section("The mission's events");

        var kill = DcsCombatEvents.FromKill(
            new Target { Unit = new Unit { Name = "Bandit 1", Type = "MiG-29A", Coalition = Coalition.Red, Group = new Group { Category = GroupCategory.Airplane } } },
            new Initiator { Unit = new Unit { Name = "Enfield 1-1 unit", Coalition = Coalition.Blue } });
        Check("a kill names victim and shooter",
            kill is { VictimUnitName: "Bandit 1", VictimType: "MiG-29A", VictimCoalition: 1, VictimIsAircraft: true,
                      ShooterUnitName: "Enfield 1-1 unit", ShooterCoalition: 2 });
        Check("a kill by a SAM site's missile has no shooter unit",
            DcsCombatEvents.FromKill(new Target { Unit = new Unit { Name = "Bandit 1" } }, new Initiator { Weapon = new Weapon() })?.ShooterUnitName == null);
        Check("a crash names only who crashed",
            DcsCombatEvents.FromLoss(new Initiator { Unit = new Unit { Name = "Bandit 2", Group = new Group { Category = GroupCategory.Helicopter } } })
                is { VictimUnitName: "Bandit 2", VictimIsAircraft: true, ShooterUnitName: null });
        Check("a destroyed building is nothing", DcsCombatEvents.FromLoss(new Initiator { Scenery = new Scenery() }) == null);
        Check("unit-lost is not read: it does not have to mean destroyed",
            !ReadSource("src/Darkstar.Core/DcsCombatEvents.cs").Contains("EventOneofCase.UnitLost", StringComparison.Ordinal));

        Section("The words");

        var intel = new DcsIntelService(new AppConfig());
        var report = Contact("Bandit 1", 12);
        Eq("merged", intel.FormatWatchCall(new ThreatWatchCall(ThreatWatchCallKind.Merged, "Bandit 1", "MiG-29A", report)), "Merged, MiG-29A.");
        Check("faded, with where it was last seen",
            intel.FormatWatchCall(new ThreatWatchCall(ThreatWatchCallKind.Faded, "Bandit 1", "MiG-29A", report))
                .StartsWith("Faded, MiG-29A, last seen bearing ", StringComparison.Ordinal));
        Eq("splash", intel.FormatWatchCall(new ThreatWatchCall(ThreatWatchCallKind.Splash, "Bandit 1", "MiG-29A", null)), "Splash one MiG-29A.");
        Eq("good kill", intel.FormatWatchCall(new ThreatWatchCall(ThreatWatchCallKind.GoodKill, "Bandit 1", "Su-27", null)), "Good kill, splash one Su-27.");
        var noTypes = new DcsIntelService(new AppConfig { DcsIntelSayContactType = false });
        Eq("without contact types: just the brevity",
            noTypes.FormatWatchCall(new ThreatWatchCall(ThreatWatchCallKind.Merged, "Bandit 1", "MiG-29A", report)), "Merged.");
        Check("a threat is the old warning", intel.FormatWatchCall(new ThreatWatchCall(ThreatWatchCallKind.Threat, "Bandit 1", "MiG-29A", report))
            == intel.FormatThreatAlert(report));

        Section("The settings");

        var fromConfig = ThreatWatchRules.From(new AppConfig { DcsIntelThreatCircleMergedRangeNm = 50, DcsIntelThreatCircleCloseRangeNm = 0.1, DcsIntelThreatCircleFadedSeconds = 1 });
        Check("out-of-range values are clamped", fromConfig.MergedRangeNm == 10 && fromConfig.FadedAfter == TimeSpan.FromSeconds(10));
        Check("and the close range is never inside the merged range", fromConfig.CloseRangeNm >= fromConfig.MergedRangeNm);

        var warnings = new List<string>();
        AppConfig.ValidateValues(new AppConfig { DcsIntelEnabled = true, DcsIntelThreatCircleMergedRangeNm = 12, DcsIntelThreatCircleCloseRangeNm = 2 }, warnings.Add);
        Check("an impossible merged range is warned about", warnings.Any(w => w.Contains("DcsIntelThreatCircleMergedRangeNm (12)")));
        Check("so is a close range inside it", warnings.Any(w => w.Contains("DcsIntelThreatCircleCloseRangeNm (2)")));
        var none = new List<string>();
        AppConfig.ValidateValues(new AppConfig { DcsIntelEnabled = true }, none.Add);
        Check("the defaults raise no warning about them",
            !none.Any(w => w.Contains("Merged") || w.Contains("Faded") || w.Contains("ClosePoll") || w.Contains("CloseRange")));
    }
}
