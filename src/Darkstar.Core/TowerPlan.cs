namespace Darkstar;

/// <summary>
/// Turning the airfields of a running mission into one tower radio each.
///
/// WHY THIS IS GENERATED AND NOT TYPED: a Caucasus mission has a dozen or more airfields. Typing a
/// radio entry per airfield by hand, with a distinct frequency each and the name spelled the way DCS
/// spells it, is the kind of task nobody does twice correctly.
///
/// TWO THINGS DECIDE THE WHOLE DESIGN, and both are limits rather than preferences:
///
/// 1. DCS-gRPC does NOT expose an airfield's radio frequency. The Airbase message carries a name, a
///    callsign, a coalition and a position - nothing else. The airfield's own frequency therefore
///    comes from the airfield charts (<see cref="AirfieldChartBook"/>). Where they have none, or it
///    is taken, one is INVENTED from a base and a step: the bot transmits over SRS, not through DCS's
///    own ATC, so any free frequency works. But nobody can look an invented one up anywhere - which
///    is why the F10 announcement is not decoration. See <see cref="FrequencyAnnouncer"/>.
///
/// 2. The wake word is SHARED across the towers, not the airfield name. "Batumi", "Kobuleti" and
///    "Senaki-Kolkhi" through a small English speech model, spoken by a German pilot, is exactly the
///    failure the position-based airfield resolution was built to avoid - and making it a wake word
///    would put it back on the critical path, where a miss means the bot never reacts at all. The
///    FREQUENCY identifies the airfield. The pilot says one word they can pronounce, and the bot
///    answers as "Batumi Tower".
/// </summary>
public static class TowerPlan
{
    /// <summary>
    /// A safety net, not a selection: above every map DCS has (Germany, the largest, has 139
    /// airfields). It was 20 once, which silently cost Syria three quarters of its airfields, by
    /// alphabet. Neither side minds the number: the SRS server keeps a client's radio list at the
    /// length it was sent, and an idle radio costs the bot next to nothing.
    /// </summary>
    public const int MaxTowers = 200;

    /// <summary>
    /// Where an invented frequency has to stay so that an aircraft radio can be tuned to it: VHF AM
    /// as far as the ARC-186 and ARC-222 go, then UHF. A plan that runs out of the band it started in goes on
    /// at the bottom of the UHF band, instead of counting into frequencies nobody can dial.
    /// </summary>
    private const double VhfFromMhz = 116.0, VhfToMhz = 151.975, UhfFromMhz = 225.0, UhfToMhz = 399.975;

    /// <param name="AirfieldName">Exactly as DCS names it, which is what the airfield lookup matches on.</param>
    /// <param name="Callsign">What the bot calls itself on this frequency, e.g. "Batumi Tower".</param>
    public sealed record Tower(
        string AirfieldName,
        string Callsign,
        double FrequencyHz,
        string Modulation,
        double Lat,
        double Lon);

    /// <param name="Towers">The plan, in a stable order so regenerating gives the same frequencies.</param>
    /// <param name="Notes">What was skipped and why - shown to whoever pressed the button.</param>
    public sealed record Result(List<Tower> Towers, List<string> Notes)
    {
        public bool Any => Towers.Count > 0;
    }

    /// <summary>
    /// Works out one tower per airfield.
    /// </summary>
    /// <param name="airfields">What the mission reported.</param>
    /// <param name="config">Supplies the frequency plan and the callsign suffix.</param>
    /// <param name="reservedFrequencies">
    /// Frequencies already in use - the AWACS radio, a tanker, anything the operator configured by
    /// hand. Skipped rather than overwritten: two radios on one frequency means the second silently
    /// replaces the first, since sessions are keyed by frequency.
    /// </param>
    /// <param name="charts">The charts of the mission's map, for the airfields' own frequencies; null = invent all.</param>
    public static Result Plan(IEnumerable<Airfield> airfields, AppConfig config,
        IEnumerable<double>? reservedFrequencies = null, IReadOnlyList<ChartAirfield>? charts = null)
    {
        var notes = new List<string>();
        var towers = new List<Tower>();

        // Sorted by the name DCS uses, so pressing the button twice assigns the same frequency to
        // the same airfield. Pilots write these down; they must not move on a whim.
        var ordered = airfields
            .Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (ordered.Count == 0)
        {
            notes.Add("The mission reported no airfields. Is a mission loaded, and is DCS-gRPC reachable?");
            return new Result(towers, notes);
        }

        var taken = new HashSet<long>((reservedFrequencies ?? Enumerable.Empty<double>())
            .Select(f => (long)Math.Round(f)));

        // The airfields' own frequencies first, so that an invented one never lands on a real one.
        // Everybody's chosen band before anybody's other one, or a field falling back to UHF could
        // take the frequency of one whose own it is.
        var own = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var band = (config.TowerPlanFrequencies ?? "").Trim().ToUpperInvariant();
        var otherBand = band == "VHF" ? "UHF" : band == "UHF" ? "VHF" : "";
        var invented = new List<string>();
        var onOtherBand = new List<string>();
        if (charts != null && otherBand.Length > 0)
        {
            var missed = new List<Airfield>();
            foreach (var airfield in ordered)
            {
                var hz = OwnFrequencyHz(airfield, charts, band);
                if (hz != null && taken.Add(hz.Value)) own[airfield.Name] = hz.Value;
                else missed.Add(airfield);
            }

            foreach (var airfield in missed)
            {
                var first = OwnFrequencyHz(airfield, charts, band);
                var second = OwnFrequencyHz(airfield, charts, otherBand);
                if (second != null && taken.Add(second.Value))
                {
                    own[airfield.Name] = second.Value;
                    onOtherBand.Add(airfield.Name);
                }
                else if (first == null && second == null)
                    invented.Add($"{airfield.Name} (none on file)");
                else
                    invented.Add($"{airfield.Name} ({Mhz((first ?? second ?? 0) / 1_000_000.0)} is taken)");
            }
        }

        // "Krasnodar-Center" and "Krasnodar-Pashkovsky" both shorten to "Krasnodar Tower". Where
        // two airfields would share a callsign, both keep their whole name.
        var sharedCallsigns = ordered
            .GroupBy(a => PilotNames.CanonicalKey(CallsignFor(a, config.TowerPlanCallsignSuffix)))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();

        var step = Math.Abs(config.TowerPlanStepMHz) < 0.001 ? 0.5 : config.TowerPlanStepMHz;
        var next = config.TowerPlanBaseMHz;
        var noSlot = new List<string>();

        foreach (var airfield in ordered)
        {
            if (towers.Count >= MaxTowers)
            {
                notes.Add($"Stopped at {MaxTowers} towers - {ordered.Count - towers.Count} airfield(s) left out: " +
                          string.Join(", ", ordered.Skip(towers.Count).Select(a => a.Name)) + ".");
                break;
            }

            // Walk up the plan until a free slot is found, so a hand-configured AWACS frequency in
            // the middle of the range costs one slot rather than breaking the whole plan.
            var isOwn = own.TryGetValue(airfield.Name, out var frequencyHz);
            var free = isOwn;
            for (var attempt = 0; !free && attempt < 1000; attempt++)
            {
                frequencyHz = (long)Math.Round(next * 1_000_000);
                next = NextInvented(next, step);
                free = taken.Add(frequencyHz);
            }

            // A wide step has few slots. Two towers on one frequency would be one tower.
            if (!free)
            {
                noSlot.Add(airfield.Name);
                continue;
            }

            var callsign = CallsignFor(airfield, config.TowerPlanCallsignSuffix);
            if (sharedCallsigns.Contains(PilotNames.CanonicalKey(callsign)))
                callsign = CallsignFor(airfield, config.TowerPlanCallsignSuffix, wholeName: true);

            towers.Add(new Tower(
                airfield.Name,
                callsign,
                frequencyHz,
                isOwn || string.IsNullOrWhiteSpace(config.TowerPlanModulation) ? "AM" : config.TowerPlanModulation.Trim().ToUpperInvariant(),
                airfield.Lat,
                airfield.Lon));
        }

        if (noSlot.Count > 0)
            notes.Add($"No free frequency left for {string.Join(", ", noSlot)} - choose a smaller step.");

        if (own.Count > 0)
        {
            notes.Add($"{own.Count - onOtherBand.Count} tower(s) on the airfield's own {band} frequency in DCS.");
            if (onOtherBand.Count > 0)
                notes.Add($"{onOtherBand.Count} on the airfield's own {otherBand} frequency, because another airfield or radio has the {band} one or there is none: " +
                          $"{string.Join(", ", onOtherBand)}.");
            if (invented.Count > 0)
                notes.Add($"On an invented frequency from {Mhz(config.TowerPlanBaseMHz)} MHz: {string.Join(", ", invented)}.");
            notes.Add(SharedWakeWord(config));
            return new Result(towers, notes);
        }

        notes.Add($"{towers.Count} tower(s) planned from {Mhz(config.TowerPlanBaseMHz)} MHz " +
                  $"in steps of {Mhz(step)} MHz. {SharedWakeWord(config)}");

        return new Result(towers, notes);
    }

    private static string SharedWakeWord(AppConfig config) =>
        $"All towers answer to \"{(string.IsNullOrWhiteSpace(config.TowerKeyword) ? config.VoskKeyword : config.TowerKeyword.Trim())}\" - " +
        "the frequency identifies the airfield, so nobody has to pronounce its name.";

    /// <summary>The invented frequency after this one; leaves the band it is in only for the UHF one.</summary>
    internal static double NextInvented(double mhz, double step)
    {
        var next = mhz + step;
        if (mhz >= VhfFromMhz && mhz <= VhfToMhz && next > VhfToMhz + 0.0001) return UhfFromMhz;
        if (mhz >= UhfFromMhz && mhz <= UhfToMhz && next > UhfToMhz + 0.0001) return UhfFromMhz;
        return next;
    }

    /// <summary>The airfield's own tower frequency in the chosen band, or null.</summary>
    internal static long? OwnFrequencyHz(Airfield airfield, IReadOnlyList<ChartAirfield> charts, string? band)
    {
        var chart = AirfieldChartBook.Find(charts, airfield.Name, airfield.Lat, airfield.Lon);
        var mhz = (band ?? "").Trim().ToUpperInvariant() switch
        {
            "VHF" => chart?.TowerVhfMhz,
            "UHF" => chart?.TowerUhfMhz,
            _ => null,
        };
        return mhz is { } value ? (long)Math.Round(value * 1_000_000) : null;
    }

    /// <summary>
    /// A frequency in MHz the way it is written everywhere else in this project: "133.000", with a
    /// dot, whatever the operator's Windows is set to. These notes are shown in the config editor
    /// next to the frequency fields and are copied into radio entries from there, so a comma would
    /// not just look wrong - it would be a different number to anyone reading it back.
    /// </summary>
    private static string Mhz(double megahertz) =>
        megahertz.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// "Batumi Tower". Uses the prettier name DCS supplies where there is one, and strips the
    /// hyphenated second half of names like "Senaki-Kolkhi" - a callsign is spoken on every reply,
    /// and the short form is what a controller would actually say.
    /// </summary>
    /// <param name="wholeName">Without the shortening - for two airfields that would share the short form.</param>
    public static string CallsignFor(Airfield airfield, string? suffix, bool wholeName = false)
    {
        var name = string.IsNullOrWhiteSpace(airfield.DisplayName) ? airfield.Name : airfield.DisplayName;
        name = name.Trim();

        var hyphen = name.IndexOf('-');
        if (hyphen > 2 && !wholeName) name = name[..hyphen].TrimEnd();

        var tail = string.IsNullOrWhiteSpace(suffix) ? "" : " " + suffix.Trim();
        return (name + tail).Trim();
    }

    /// <summary>
    /// Whether this radio looks like one <see cref="ToRadios"/> produced, so a map change can replace
    /// the towers instead of adding a second set beside them.
    ///
    /// Recognised by the whole fingerprint rather than any single trait: the callsign ends with the
    /// configured suffix, it answers airfield requests, it answers nothing else, and it has no wake
    /// word of its own. A hand-built radio matching all four is indistinguishable from a generated
    /// one and will be treated as generated - which is why the caller shows what it is about to
    /// remove and why nothing is saved until the operator says so.
    /// </summary>
    /// <remarks>
    /// With an EMPTY callsign suffix this returns false for everything. There is no fingerprint left
    /// worth trusting at that point, and guessing would mean deleting somebody's configuration on a
    /// hunch. See <see cref="GeneratedRadios"/>, which says so out loud instead.
    /// </remarks>
    public static bool LooksGenerated(RadioConfig radio, AppConfig config)
    {
        var suffix = config.TowerPlanCallsignSuffix?.Trim() ?? "";
        if (suffix.Length == 0) return false;

        return radio.Callsign.Trim().EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && IsAirfieldOnly(radio);
    }

    /// <summary>The fingerprint without the callsign: what <see cref="ToRadios"/> makes every radio.</summary>
    private static bool IsAirfieldOnly(RadioConfig radio) =>
        radio.AnswerAirfieldRequests == true
        && radio.AnswerTacticalRequests == false
        && radio.AnswerFriendlyPositionRequests == false
        && string.IsNullOrWhiteSpace(radio.Keyword);

    /// <param name="Plan">What was planned, with its notes.</param>
    /// <param name="Removed">The earlier generated towers the new set takes the place of.</param>
    /// <param name="Gone">The callsigns among them that the new set no longer has - another map's, as a rule.</param>
    /// <param name="Radios">The complete list afterwards: the hand-built radios, then the new towers.</param>
    public sealed record Replacement(Result Plan, List<RadioConfig> Removed, List<string> Gone, List<RadioConfig> Radios);

    /// <summary>
    /// Generating again: the towers of last time go, a new set comes. Changes nothing itself, so the
    /// caller can say what would be overwritten before it happens.
    ///
    /// The old towers are left out BEFORE planning. Counted as taken, their frequencies would push
    /// every airfield off its own one - which is what pressing the button twice used to do, beside
    /// making the list longer each time.
    ///
    /// A plan without a single tower removes nothing: a mission that is not running must not cost
    /// anybody their towers. What was chosen per tower and not generated - its voice, and that the
    /// transmit key is enough - is carried over to the same callsign.
    /// </summary>
    public static Replacement Replace(IReadOnlyList<RadioConfig> radios, IReadOnlyList<Airfield> airfields,
        AppConfig config, IReadOnlyList<ChartAirfield>? charts = null)
    {
        // With an empty suffix LooksGenerated finds nothing. The airfields are known here, though: an
        // airfield-only radio called exactly like one of them is the tower about to be made again.
        var callsigns = airfields
            .Where(a => !string.IsNullOrWhiteSpace(a.Name))
            .SelectMany(a => new[]
            {
                CallsignFor(a, config.TowerPlanCallsignSuffix),
                CallsignFor(a, config.TowerPlanCallsignSuffix, wholeName: true),
            })
            .Select(PilotNames.CanonicalKey)
            .ToHashSet();

        var removed = radios
            .Where(r => LooksGenerated(r, config) ||
                        (IsAirfieldOnly(r) && callsigns.Contains(PilotNames.CanonicalKey(r.Callsign))))
            .ToList();
        var kept = radios.Where(r => !removed.Contains(r)).ToList();

        var plan = Plan(airfields, config, kept.Select(r => r.FrequencyHz), charts);
        if (!plan.Any)
            return new Replacement(plan, new List<RadioConfig>(), new List<string>(), radios.ToList());

        var fresh = ToRadios(plan);
        foreach (var tower in fresh)
        {
            var key = PilotNames.CanonicalKey(tower.Callsign);
            var before = removed.FirstOrDefault(r => PilotNames.CanonicalKey(r.Callsign) == key);
            if (before == null) continue;
            tower.Voice = before.Voice;
            tower.AnswerWithoutWakeWord = before.AnswerWithoutWakeWord;
        }

        var present = fresh.Select(r => PilotNames.CanonicalKey(r.Callsign)).ToHashSet();
        var gone = removed
            .Where(r => !present.Contains(PilotNames.CanonicalKey(r.Callsign)))
            .Select(r => r.Callsign)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new Replacement(plan, removed, gone, kept.Concat(fresh).ToList());
    }

    /// <param name="Generated">The radios that match the fingerprint, in the order they appear.</param>
    /// <param name="Notes">What was found, or why nothing could be decided.</param>
    public sealed record GeneratedSet(List<RadioConfig> Generated, List<string> Notes);

    /// <summary>
    /// Picks out the radios that look generated, so they can be removed before regenerating for a
    /// different map. Decides nothing on its own - it only reports.
    /// </summary>
    public static GeneratedSet GeneratedRadios(IEnumerable<RadioConfig> radios, AppConfig config)
    {
        var notes = new List<string>();
        var suffix = config.TowerPlanCallsignSuffix?.Trim() ?? "";

        if (suffix.Length == 0)
        {
            notes.Add("The callsign suffix is empty, so a generated tower cannot be told apart from a " +
                      "hand-built one. Remove the towers you no longer want by hand, or set a suffix first.");
            return new GeneratedSet(new List<RadioConfig>(), notes);
        }

        var generated = radios.Where(r => LooksGenerated(r, config)).ToList();

        notes.Add(generated.Count == 0
            ? $"No radio looks like a generated tower (callsign ending in \"{suffix}\", airfield requests only, no own wake word)."
            : $"{generated.Count} radio(s) look generated: " +
              string.Join(", ", generated.Select(r => $"{r.Callsign} {Mhz(r.FrequencyHz / 1_000_000.0)}")));

        return new GeneratedSet(generated, notes);
    }

    /// <summary>
    /// The plan as radio entries, ready to be put into <see cref="AppConfig.Radios"/>.
    /// </summary>
    /// <remarks>
    /// Each one answers airfield requests and nothing else: a tower that also answered bogey dopes
    /// would make the whole point of splitting the roles pointless, and a dozen radios all serving
    /// tactical requests multiplies the mission-data queries for no gain. The wake word is left empty
    /// so the radio follows the global one - see the class remarks for why that matters more here
    /// than anywhere else.
    /// </remarks>
    public static List<RadioConfig> ToRadios(Result plan) =>
        plan.Towers.Select(tower => new RadioConfig
        {
            FrequencyHz = tower.FrequencyHz,
            Modulation = tower.Modulation,
            Callsign = tower.Callsign,
            Keyword = "",
            AnswerAirfieldRequests = true,
            AnswerTacticalRequests = false,
            AnswerFriendlyPositionRequests = false
        }).ToList();
}
