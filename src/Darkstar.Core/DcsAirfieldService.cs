using System.Globalization;
using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using RurouniJones.Dcs.Grpc.V0.Atmosphere;
using RurouniJones.Dcs.Grpc.V0.Common;
using RurouniJones.Dcs.Grpc.V0.Custom;
using RurouniJones.Dcs.Grpc.V0.Mission;
using RurouniJones.Dcs.Grpc.V0.World;

namespace Darkstar;

/// <summary>
/// Answers "runway in use" and ATIS calls from the running mission.
///
/// WHERE THE DATA COMES FROM, AND WHY IT IS AWKWARD: wind, temperature and pressure have proper
/// RPCs (AtmosphereService). Runways do not - DCS-gRPC's Airbase message carries only a name, a
/// position and a category. The runway headings exist in DCS itself, as
/// <c>Airbase.getRunways()</c>, and the only way to reach them is CustomService.Eval, which runs
/// Lua inside the mission and hands back JSON.
///
/// Eval is a loaded gun: it can run anything. Three things keep it safe here.
///
///  1. The Lua is a constant in this file. Nothing a pilot says, and nothing from any
///     configuration field, is ever pasted into it - so there is no way to talk the bot into
///     running something else. The snippet asks for ALL airfields at once precisely so that no
///     airfield name has to be interpolated.
///  2. It only reads. No unit is spawned, no flag is set, no message is sent.
///  3. The result is cached for the whole mission. Runways do not move, so the Lua runs once,
///     not once per request.
///
/// It also needs the server operator's consent, whether we like it or not: DCS-gRPC ships with
/// <c>evalEnabled = false</c>, and refuses the call otherwise. That refusal is reported as
/// something the operator can act on rather than as a failure.
///
/// Taxiways: DCS does not expose them - not through gRPC, not through its own scripting API. They
/// live in the terrain's .rn4 files, which this machine reads from the DCS installation itself
/// (TaxiNetwork, DcsTaxiService); the taxi requests are answered from those (TaxiClearance).
/// </summary>
public sealed class DcsAirfieldService
{
    /// <summary>
    /// One of the two Lua snippets this bot ever evaluates (the other, TaxiData.QueryLua, is built
    /// the same way for the taxi requests). Read-only, no interpolation, wrapped in
    /// pcall throughout so one odd airbase object can't take the whole answer down.
    ///
    /// Returns an array rather than a keyed table, because DCS's lua2json turns a table with
    /// sequential keys into a JSON array and that is the shape we can rely on.
    /// </summary>
    private const string RunwayQueryLua = """
        local bases = {}
        if world and world.getAirbases then
          local ok, list = pcall(world.getAirbases)
          if ok and list then for _, b in pairs(list) do bases[#bases + 1] = b end end
        end
        if #bases == 0 and coalition and coalition.getAirbases then
          for side = 0, 2 do
            local ok, list = pcall(coalition.getAirbases, side)
            if ok and list then for _, b in pairs(list) do bases[#bases + 1] = b end end
          end
        end
        local out = {}
        local seen = {}
        for _, b in pairs(bases) do
          local okName, name = pcall(function() return b:getName() end)
          if okName and name and not seen[name] then
            seen[name] = true
            local runways = {}
            local okRw, list = pcall(function() return b:getRunways() end)
            if okRw and list then
              for _, r in pairs(list) do
                runways[#runways + 1] = {
                  name = tostring(r.Name or ""),
                  course = r.course or 0,
                  length = r.length or 0,
                  width = r.width or 0
                }
              end
            end
            out[#out + 1] = { name = name, runways = runways }
          end
        end
        return out
        """;

    private const double MetersPerSecondToKnots = 1.943844;
    private const double PascalsPerHectopascal = 100.0;
    private const double PascalsPerInchHg = 3386.389;

    /// <summary>
    /// How far above the airfield the wind is sampled. DCS's wind at exactly ground level can be
    /// degenerate; ten metres is close enough to be the surface wind an ATIS reports.
    /// </summary>
    private const double WindSampleHeightMeters = 10.0;

    private readonly AppConfig _config;
    private readonly DcsIntelService _intel;

    /// <summary>The last taxi instruction per pilot, for "say again taxi".</summary>
    private readonly TaxiClearanceMemory _taxiMemory = new();

    /// <summary>Airfields, stands and networks for taxiing; reloaded when older than <see cref="TaxiDataMaxAge"/>.</summary>
    private DcsTaxiService.Snapshot? _taxiData;
    private readonly SemaphoreSlim _taxiDataLock = new(1, 1);
    private string? _taxiProblemsLogged;

    /// <summary>
    /// How old the taxi data may be. Stands fill and empty during a mission, and the way to parking
    /// should not lead to one somebody has just parked on; the networks themselves are read once per map.
    /// </summary>
    internal static readonly TimeSpan TaxiDataMaxAge = TimeSpan.FromSeconds(30);

    /// <summary>Runways per airfield name, from the one Eval call. Runways don't move.</summary>
    private Dictionary<string, List<Runway>>? _runwayCache;

    /// <summary>
    /// The DCS session the cache belongs to. GetSessionId changes on a mission change or a server
    /// restart, which are exactly the two occasions when the runways might be different ones.
    /// </summary>
    private long _runwayCacheSession = long.MinValue;

    /// <summary>Set once Eval has been refused, so we stop asking every single time.</summary>
    private bool _evalRefused;

    public DcsAirfieldService(AppConfig config, DcsIntelService intel)
    {
        _config = config;
        _intel = intel;
    }

    // ---------------------------------------------------------------------------------------
    // Request classification
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Works out whether a transmission asked for airfield information. ATIS is checked first:
    /// "Batumi ATIS" often contains the word "runway" too, and the fuller answer should win.
    /// </summary>
    public AirfieldRequestKind Classify(string transcript) => Classify(transcript, out _);

    /// <summary>As <see cref="Classify(string)"/>, and also reports which trigger phrase fired.</summary>
    public AirfieldRequestKind Classify(string transcript, out string? matchedTrigger)
    {
        matchedTrigger = null;
        if (!_config.DcsAirfieldEnabled || string.IsNullOrWhiteSpace(transcript))
            return AirfieldRequestKind.None;

        // Taxi first: its phrases are the most specific ("say again taxi" must not become the general
        // say again, "taxi to parking" must not become "request taxi"), and none of them asks for
        // the weather.
        if (_config.DcsTaxiEnabled)
        {
            matchedTrigger = TriggerMatcher.FindMatch(transcript, _config.DcsTaxiSayAgainTriggers);
            if (matchedTrigger != null) return AirfieldRequestKind.SayAgainTaxi;

            matchedTrigger = TriggerMatcher.FindMatch(transcript, _config.DcsTaxiParkingTriggers);
            if (matchedTrigger != null) return AirfieldRequestKind.TaxiToParking;

            matchedTrigger = TriggerMatcher.FindMatch(transcript, _config.DcsTaxiRequestTriggers);
            if (matchedTrigger != null) return AirfieldRequestKind.TaxiRequest;
        }

        // Divert next. A pilot asking for a vector wants somewhere to land, not the weather, and
        // "vector to nearest" would otherwise lose to any ATIS trigger that mentions a runway.
        matchedTrigger = TriggerMatcher.FindMatch(transcript, _config.DcsAirfieldVectorTriggers);
        if (matchedTrigger != null) return AirfieldRequestKind.Divert;

        matchedTrigger = TriggerMatcher.FindMatch(transcript, _config.DcsAirfieldAtisTriggers);
        if (matchedTrigger != null) return AirfieldRequestKind.Atis;

        matchedTrigger = TriggerMatcher.FindMatch(transcript, _config.DcsAirfieldRunwayTriggers);
        if (matchedTrigger != null) return AirfieldRequestKind.RunwayInUse;

        matchedTrigger = null;
        return AirfieldRequestKind.None;
    }

    // ---------------------------------------------------------------------------------------
    // Answering
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Builds the spoken answer. The airfield comes from the transcript when the pilot named one,
    /// otherwise from whichever airfield is nearest their aircraft.
    /// </summary>
    /// <param name="knownGroupName">
    /// Set only for a request that did not arrive by voice: an F10 menu click carries the group
    /// DCS itself attributed it to, which identifies the pilot without any name matching. Without
    /// it, a menu request has no SRS name and no transcript, and the pilot cannot be located at
    /// all - which used to make every airfield entry in the menu answer "say the airfield".
    /// </param>
    public async Task<AirfieldResult> AnswerAsync(AirfieldRequestKind kind, string transcript,
        string rawPlayerName, int senderCoalition, CancellationToken cancellationToken = default,
        string? knownGroupName = null)
    {
        if (kind == AirfieldRequestKind.None)
            return new AirfieldResult();

        // Nothing to look up for a repeat: it is what was said, or nothing.
        if (kind == AirfieldRequestKind.SayAgainTaxi)
        {
            var last = _taxiMemory.Recall(DateTime.UtcNow, rawPlayerName, knownGroupName);
            return last != null
                ? new AirfieldResult { Reply = last, Handled = true, Diagnostics = "the last taxi instruction, repeated" }
                : Unhandled(_config.DcsTaxiNothingToRepeatReply, "no taxi instruction on file for this pilot");
        }

        try
        {
            // Shared, not per call: a channel owns an HTTP/2 connection, and this runs on every
            // request and every threat circle sweep. See DcsGrpcChannels.
            var channel = DcsGrpcChannels.For(_config.DcsGrpcAddress);
            var headers = DcsGrpcChannels.HeadersFor(_config.DcsGrpcApiKey);
            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, _config.DcsIntelTimeoutSeconds));

            var friendly = _intel.ResolveFriendlyCoalition(senderCoalition);

            var airfields = await GetAirfieldsAsync(channel, headers, deadline, cancellationToken);
            if (airfields.Count == 0)
                return Unhandled(_config.DcsAirfieldUnavailableReply, "no airfields returned by the mission");

            // A divert call answers here, before the weather. It needs the pilot's position and
            // the airfield list and nothing else, so it still works when the conditions query is
            // the thing that is broken - which is exactly when somebody is asking.
            if (kind == AirfieldRequestKind.Divert)
                return await AnswerDivertAsync(channel, headers, deadline, transcript,
                    rawPlayerName, friendly, airfields, cancellationToken, knownGroupName);

            // Named in the transmission, or else the one the pilot is closest to.
            var (airfield, how, unit) = await ResolveAirfieldAsync(channel, headers, deadline, transcript,
                rawPlayerName, friendly, airfields, cancellationToken, knownGroupName);

            var taxi = kind is AirfieldRequestKind.TaxiRequest or AirfieldRequestKind.TaxiToParking;

            if (taxi)
            {
                // Taxiing is from where the aircraft is, so it has to be found - and on the ground at
                // a field, whatever else the transmission named.
                if (unit?.Position == null)
                    return Unhandled(_config.DcsTaxiNoAircraftReply, "the requesting aircraft could not be found");

                var (here, distanceNm) = Nearest(unit.Position.Lat, unit.Position.Lon, airfields);
                if (here == null || distanceNm > _config.DcsAirfieldAtFieldNm)
                    return Unhandled(_config.DcsTaxiNotOnFieldReply,
                        $"the aircraft is {distanceNm:0.#} NM from the nearest airfield{(here == null ? "" : $" ({here.Name})")}");
                if (IsAirborne(unit.Position.Alt, here.ElevationMeters))
                    return Unhandled(_config.DcsTaxiNotOnFieldReply,
                        $"the aircraft is {unit.Position.Alt - here.ElevationMeters:0} m above {here.Name}");
                airfield = here;
                how = $"the pilot is at it, {distanceNm:0.#} NM from the centre";
            }

            if (airfield == null)
                return Unhandled(_config.DcsAirfieldUnknownReply, how);

            var conditions = await GetConditionsAsync(channel, headers, deadline, airfield, cancellationToken);

            if (taxi)
                return await AnswerTaxiAsync(kind, airfield, unit!, conditions, how, rawPlayerName, knownGroupName, cancellationToken);

            var reply = kind == AirfieldRequestKind.Atis
                ? BuildAtis(conditions, _config)
                : BuildRunwayInUse(conditions, _config);

            var diagnostics =
                $"airfield: {airfield.Name} ({how}); " +
                $"wind {conditions.WindFromMagnetic:000}M at {conditions.WindKnots:0} kt; " +
                $"{conditions.RunwayEnds.Count} runway end(s)" +
                (conditions.Best != null
                    ? $"; chosen {conditions.Best.Designator} " +
                      $"(headwind {conditions.Best.HeadwindKnots:0.0} kt, crosswind {conditions.Best.CrosswindKnots:0.0} kt)"
                    : "; no runway data (is evalEnabled set on the DCS-gRPC server?)");

            return new AirfieldResult
            {
                Reply = reply,
                Handled = true,
                Diagnostics = diagnostics,
                Conditions = conditions,
            };
        }
        catch (RpcException ex)
        {
            Logger.Log($"[Airfield] DCS-gRPC error: {ex.Status.StatusCode} - {ex.Status.Detail}");
            return Unhandled(_config.DcsAirfieldUnavailableReply, $"gRPC error: {ex.Status.StatusCode}");
        }
        catch (Exception ex)
        {
            Logger.Log($"[Airfield] Unexpected error: {ex.Message}");
            Logger.Debug(ex.ToString());
            return Unhandled(_config.DcsAirfieldUnavailableReply, ex.Message);
        }
    }

    private static AirfieldResult Unhandled(string reply, string diagnostics) =>
        new() { Reply = reply, Handled = true, Diagnostics = diagnostics };

    // ---------------------------------------------------------------------------------------
    // Taxi: the way to the runway in use, or to a stand
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Higher than this above the field is flying, not taxiing. Generous on purpose: DCS reports the
    /// aircraft's reference point, and a field's elevation is one number for the whole of it.
    /// </summary>
    internal const double AirborneAboveFieldMeters = 50;

    internal static bool IsAirborne(double altitudeMeters, double fieldElevationMeters) =>
        altitudeMeters - fieldElevationMeters > AirborneAboveFieldMeters;

    private static (Airfield? Airfield, double DistanceNm) Nearest(double lat, double lon, List<Airfield> airfields)
    {
        Airfield? nearest = null;
        var best = double.MaxValue;
        foreach (var airfield in airfields)
        {
            var distance = DcsIntelService.DistanceNm(lat, lon, airfield.Lat, airfield.Lon);
            if (distance < best) (nearest, best) = (airfield, distance);
        }
        return (nearest, best);
    }

    /// <summary>
    /// The taxi instruction. The runway in use is the one the runway call names (the wind decides);
    /// the route comes from the map's taxiway network when this machine has it. Everything that can
    /// fail on the way - no DCS installation, no network for this field, an aircraft off the
    /// taxiways - shortens the instruction rather than refusing it.
    /// </summary>
    private async Task<AirfieldResult> AnswerTaxiAsync(AirfieldRequestKind kind, Airfield airfield, Unit unit,
        AirfieldConditions conditions, string how, string rawPlayerName, string? knownGroupName, CancellationToken token)
    {
        var data = await TaxiDataAsync(token);
        var field = data?.Airfields.FirstOrDefault(a => string.Equals(a.Name, airfield.Name, StringComparison.OrdinalIgnoreCase));

        // u/v are DCS's map x/z (DCS-gRPC 0.7 and later); both zero means a server that does not send them.
        MapPoint? aircraft = unit.Position.U == 0 && unit.Position.V == 0 ? null : new MapPoint(unit.Position.V, unit.Position.U);

        var pilot = PilotNames.DisplayCallsign(
            string.IsNullOrWhiteSpace(rawPlayerName) ? unit.PlayerName : rawPlayerName, _config.PlayerNameCallsignSeparator);
        var declination = data?.Declination ?? 0;
        var best = conditions.Best;

        TaxiClearance.Result result;
        if (kind == AirfieldRequestKind.TaxiToParking)
            result = TaxiClearance.ToParking(field, aircraft, best?.Designator, best?.TrueHeadingDegrees, declination, _config, pilot);
        else if (best == null)
            return Unhandled(BuildRunwayInUse(conditions, _config),
                $"airfield: {airfield.Name} ({how}); no runway data, so no runway to taxi to (is evalEnabled set on the DCS-gRPC server?)");
        else
            result = TaxiClearance.ToRunway(field, aircraft, best.Designator, best.TrueHeadingDegrees, declination, _config, pilot);

        // The QNH belongs to a taxi clearance: it is set before take-off, and checked after landing.
        var reply = kind == AirfieldRequestKind.TaxiRequest
            ? result.Text.TrimEnd('.') + ", " + SpeakPressure(conditions, _config) + "."
            : result.Text;

        _taxiMemory.Remember(reply, DateTime.UtcNow, rawPlayerName, unit.PlayerName, knownGroupName, unit.Group?.Name);

        return new AirfieldResult
        {
            Reply = reply,
            Handled = true,
            Diagnostics = $"airfield: {airfield.Name} ({how}); {result.Diagnostics}",
            Conditions = conditions,
        };
    }

    /// <summary>
    /// The taxi data for the running mission: loaded on the first request, again when older than
    /// <see cref="TaxiDataMaxAge"/> (the networks only when the map changed). Null when even the
    /// airfields could not be read; what went wrong is logged once per kind of problem.
    /// </summary>
    private async Task<DcsTaxiService.Snapshot?> TaxiDataAsync(CancellationToken token)
    {
        await _taxiDataLock.WaitAsync(token);
        try
        {
            if (_taxiData != null && DateTime.UtcNow - _taxiData.LoadedAt < TaxiDataMaxAge)
                return _taxiData;

            var loaded = await DcsTaxiService.LoadAsync(_config,
                TimeSpan.FromSeconds(Math.Max(1, _config.DcsIntelTimeoutSeconds)), token, _taxiData);

            if (_taxiData == null || _taxiData.Theatre != loaded.Theatre)
                Logger.Log($"[Taxi] {loaded.Theatre}: {loaded.Airfields.Count(a => a.Network != null)} of " +
                           $"{loaded.Airfields.Count(a => a.IsAirdrome)} airfields have a taxi network " +
                           $"({loaded.NetworkFiles} network file(s) in {loaded.TaxiwayFolder ?? "no folder"}).");

            var problems = string.Join(" ", loaded.Problems);
            if (problems.Length > 0 && problems != _taxiProblemsLogged)
                Logger.Log($"[Taxi] {problems}" + (loaded.Airfields.Any(a => a.Network != null)
                    ? "" : " Taxi instructions go out without the route."));
            _taxiProblemsLogged = problems;

            _taxiData = loaded;
            return loaded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.Log($"[Taxi] Loading the taxi data failed: {ex.Message}");
            return _taxiData;
        }
        finally
        {
            _taxiDataLock.Release();
        }
    }

    /// <summary>The airfield request a catalogue call stands for - None for calls that are not about an airfield.</summary>
    public static AirfieldRequestKind KindFor(CallKind kind) => kind switch
    {
        CallKind.RunwayInUse => AirfieldRequestKind.RunwayInUse,
        CallKind.Atis => AirfieldRequestKind.Atis,
        CallKind.Divert => AirfieldRequestKind.Divert,
        CallKind.TaxiRequest => AirfieldRequestKind.TaxiRequest,
        CallKind.TaxiToParking => AirfieldRequestKind.TaxiToParking,
        CallKind.SayAgainTaxi => AirfieldRequestKind.SayAgainTaxi,
        _ => AirfieldRequestKind.None,
    };

    // ---------------------------------------------------------------------------------------
    // Divert: somewhere to land, as a bearing and a range
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// One airfield as a divert option, already measured from the pilot.
    /// </summary>
    /// <param name="Name">What the pilot hears.</param>
    /// <param name="BearingDegrees">Magnetic bearing from the aircraft to the field.</param>
    /// <param name="RangeNm">Range in nautical miles.</param>
    /// <param name="ElevationFeet">Field elevation, rounded to the nearest hundred feet.</param>
    public sealed record DivertOption(string Name, int BearingDegrees, double RangeNm, int ElevationFeet);

    /// <summary>
    /// Finds the nearest airfields to the pilot and says where they are.
    ///
    /// A named airfield is honoured here too - "vector to Kutaisi" is a fair request - but the
    /// default is nearest first, because the call is normally made with something broken.
    /// </summary>
    private async Task<AirfieldResult> AnswerDivertAsync(GrpcChannel channel, Metadata headers,
        DateTime deadline, string transcript, string rawPlayerName, Coalition friendly,
        List<Airfield> airfields, CancellationToken token, string? knownGroupName = null)
    {
        var unit = await _intel.FindRequesterUnitAsync(channel, headers, deadline,
            rawPlayerName, transcript, friendly, token, knownGroupName);

        // Without the pilot's own position there is no bearing to give. The bullseye would not
        // help: a steer from a point the pilot is not at is not a steer.
        if (unit?.Position == null)
            return Unhandled(_config.DcsIntelNoPositionReply,
                "divert: the requesting pilot could not be matched to a unit");

        var lat = unit.Position.Lat;
        var lon = unit.Position.Lon;

        var declination = _config.DcsIntelMagneticBearings
            ? await _intel.GetDeclinationAsync(channel, headers, deadline, lat, lon, token)
            : 0.0;

        var named = MatchAirfieldByName(transcript, airfields, rawPlayerName);

        var ordered = airfields
            .Select(a => new
            {
                Airfield = a,
                DistanceNm = DcsIntelService.DistanceNm(lat, lon, a.Lat, a.Lon)
            })
            .OrderBy(a => a.DistanceNm)
            .ToList();

        // A named field is the answer on its own; otherwise the nearest few, so the pilot has a
        // choice when the closest one is behind them.
        var chosen = named != null
            ? ordered.Where(a => a.Airfield == named).ToList()
            : ordered.Take(Math.Max(1, _config.DcsAirfieldVectorCount)).ToList();

        if (chosen.Count == 0)
            return Unhandled(_config.DcsAirfieldNoVectorReply, "divert: no airfield to offer");

        // Only the nearest is held to the range limit. A pilot who named a field a long way off
        // asked for it, and refusing the request because it is far away answers a question nobody
        // asked.
        if (named == null && chosen[0].DistanceNm > _config.DcsAirfieldMaxDistanceNm)
            return Unhandled(_config.DcsAirfieldNoVectorReply,
                $"divert: nearest airfield {chosen[0].Airfield.SpokenName} is {chosen[0].DistanceNm:0} NM away, " +
                $"beyond the {_config.DcsAirfieldMaxDistanceNm:0} NM limit");

        var options = chosen
            .Select(a => new DivertOption(
                a.Airfield.SpokenName,
                DcsIntelService.MagneticBearing(lat, lon, a.Airfield.Lat, a.Airfield.Lon, declination),
                a.DistanceNm,
                (int)Math.Round(a.Airfield.ElevationMeters * 3.28084 / 100.0) * 100))
            .ToList();

        return new AirfieldResult
        {
            Reply = BuildDivert(options, _config),
            Handled = true,
            Diagnostics = $"divert from unit '{unit.Name}': " +
                          string.Join("; ", options.Select(o => $"{o.Name} {o.BearingDegrees:000} at {o.RangeNm:0} NM")) +
                          (named != null ? " (named in the request)" : " (nearest first)"),
        };
    }

    /// <summary>
    /// The divert call as the pilot hears it. Pure, so the wording can be checked without a
    /// mission running.
    ///
    /// The elevation is on the nearest field only. A pilot picking between two of them wants the
    /// two bearings; the field they choose is where the elevation starts to matter, and a second
    /// one in the same breath is noise.
    /// </summary>
    internal static string BuildDivert(IReadOnlyList<DivertOption> options, AppConfig config)
    {
        if (options.Count == 0) return config.DcsAirfieldNoVectorReply;

        var separator = config.DcsIntelSlowSpeech ? ", " : " ";
        var parts = new List<string>();

        for (var i = 0; i < options.Count; i++)
        {
            var o = options[i];
            var range = (int)Math.Round(o.RangeNm);
            var spokenRange = config.DcsIntelSlowSpeech
                ? DcsIntelService.SpeakCount(range)
                : range.ToString();

            var sentence = $"{o.Name}, bearing {DcsIntelService.SpeakBearing(o.BearingDegrees, separator)}, " +
                           $"{spokenRange} miles";

            // Field elevation matters on an approach and is one of the few things DCS does give
            // us for every airfield. Only on the first option - see the remarks above. Left as
            // figures rather than words: every engine reads "1500" correctly, and SpeakCount
            // spells out only what is under a thousand, which would make the wording depend on
            // how high the field happens to be.
            if (i == 0 && o.ElevationFeet > 0)
                sentence += $", field elevation {o.ElevationFeet} feet";

            parts.Add(sentence + ".");
        }

        var lead = options.Count > 1 ? "Divert options: " : "Divert: ";
        return lead + string.Join(" ", parts);
    }

    // ---------------------------------------------------------------------------------------
    // Airfields and their runways
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Every airfield the running mission reports, with its position. For the tower plan and the F10
    /// announcement, both of which need the list without asking a question about any one airfield.
    /// </summary>
    /// <remarks>
    /// Returns an empty list rather than throwing: the callers are a GUI button and a startup step,
    /// neither of which should be able to bring anything down. The reason ends up in the log.
    /// </remarks>
    public async Task<List<Airfield>> ListAirfieldsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var channel = DcsGrpcChannels.For(_config.DcsGrpcAddress);
            var headers = DcsGrpcChannels.HeadersFor(_config.DcsGrpcApiKey);
            var deadline = DateTime.UtcNow.AddSeconds(Math.Max(5, _config.DcsIntelTimeoutSeconds * 2));

            return await GetAirfieldsAsync(channel, headers, deadline, cancellationToken);
        }
        catch (Exception ex)
        {
            Logger.Log($"[Airfield] Could not list the airfields: {ex.Message}");
            return new List<Airfield>();
        }
    }

    /// <summary>
    /// The airfields of the running mission, kept for as long as the runways are: an airdrome does
    /// not move, and the list was read again for every airfield request and every F10 menu sweep -
    /// on Syria several hundred airbases, FARPs and ships each time, to keep a few dozen. Only a
    /// list built with the runways in it is kept, so a failed runway read is still retried - and
    /// with Eval refused nothing is kept, because then no session is read to tell missions apart.
    /// Each caller gets its own copy of the list; the airfields in it are immutable.
    /// </summary>
    private List<Airfield>? _airfieldCache;
    private long _airfieldCacheSession = long.MinValue;

    private async Task<List<Airfield>> GetAirfieldsAsync(GrpcChannel channel, Metadata headers,
        DateTime deadline, CancellationToken token)
    {
        var runways = await GetRunwaysAsync(channel, headers, deadline, token);

        // GetRunwaysAsync has just checked the session, and hands back its cache only while the
        // session is the one the runways were read in - so a list kept with that session is current.
        var cached = _airfieldCache;
        var session = _runwayCacheSession;
        if (cached != null && _airfieldCacheSession == session && ReferenceEquals(runways, _runwayCache))
            return new List<Airfield>(cached);

        var response = await new WorldService.WorldServiceClient(channel)
            .GetAirbasesAsync(new GetAirbasesRequest { Coalition = Coalition.All }, headers, deadline, token);

        var airfields = response.Airbases
            // Airdromes only: helipads have no runway to speak of and carriers are a different
            // conversation entirely.
            .Where(a => a.Category == AirbaseCategory.Airdrome)
            .Select(a => new Airfield
            {
                Name = a.Name,
                DisplayName = string.IsNullOrWhiteSpace(a.DisplayName) ? a.Name : a.DisplayName,
                Lat = a.Position?.Lat ?? 0,
                Lon = a.Position?.Lon ?? 0,
                ElevationMeters = a.Position?.Alt ?? 0,
                Runways = runways.TryGetValue(a.Name, out var list) ? list : new List<Runway>(),
            })
            .Where(a => a.Lat != 0 || a.Lon != 0)
            .ToList();

        if (airfields.Count > 0 && ReferenceEquals(runways, _runwayCache))
        {
            _airfieldCache = airfields;
            _airfieldCacheSession = session;
            return new List<Airfield>(airfields);
        }

        return airfields;
    }

    /// <summary>
    /// The runways of every airfield, from one cached Eval call. Returns an empty map when Eval is
    /// unavailable - the ATIS then reports the weather and says the runway is unknown, rather than
    /// failing outright.
    /// </summary>
    private async Task<Dictionary<string, List<Runway>>> GetRunwaysAsync(GrpcChannel channel,
        Metadata headers, DateTime deadline, CancellationToken token)
    {
        if (_evalRefused)
            return new Dictionary<string, List<Runway>>();

        var session = await GetSessionIdAsync(channel, headers, deadline, token);

        if (_runwayCache != null && _runwayCacheSession == session)
            return _runwayCache;

        try
        {
            var response = await new CustomService.CustomServiceClient(channel)
                .EvalAsync(new EvalRequest { Lua = RunwayQueryLua }, headers, deadline, token);

            _runwayCache = ParseRunwayJson(response.Json);
            _runwayCacheSession = session;

            Logger.Log($"[Airfield] Runway data read for {_runwayCache.Count} airfield(s) " +
                       $"({_runwayCache.Values.Sum(r => r.Count)} runway strip(s)).");

            return _runwayCache;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.PermissionDenied)
        {
            // DCS-gRPC ships with eval turned off. Say exactly what to change, once.
            _evalRefused = true;
            Logger.Log("[Airfield] The DCS-gRPC server refuses Eval, so runway headings can't be read.");
            Logger.Log("  Set \"evalEnabled = true\" in Saved Games\\DCS\\Config\\dcs-grpc.lua on the DCS machine (create the file if missing) and restart the mission.");
            Logger.Log("  Wind, temperature and pressure still work; only the runway in use is missing.");
            return new Dictionary<string, List<Runway>>();
        }
        catch (Exception ex)
        {
            Logger.Log($"[Airfield] Runway data could not be read: {ex.Message}");
            Logger.Debug(ex.ToString());
            return new Dictionary<string, List<Runway>>();
        }
    }

    /// <summary>
    /// The current DCS session, used only to decide whether the cached runways still belong to
    /// the mission that is running. A failure here is not worth reporting - it just means the
    /// cache is treated as still valid.
    /// </summary>
    private async Task<long> GetSessionIdAsync(GrpcChannel channel, Metadata headers,
        DateTime deadline, CancellationToken token)
    {
        try
        {
            var response = await new MissionService.MissionServiceClient(channel)
                .GetSessionIdAsync(new GetSessionIdRequest(), headers, deadline, token);
            return response.SessionId;
        }
        catch
        {
            return _runwayCacheSession;
        }
    }

    /// <summary>
    /// Turns the Eval result into runways per airfield. Written defensively: this is JSON produced
    /// by Lua, where an empty list can come back as an object, numbers can arrive as strings, and
    /// a single unexpected entry must not lose the rest.
    /// </summary>
    internal static Dictionary<string, List<Runway>> ParseRunwayJson(string? json)
    {
        var result = new Dictionary<string, List<Runway>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;

        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return result; }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return result; // an empty Lua table serialises as an object - nothing to read

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!entry.TryGetProperty("name", out var nameElement)) continue;

                var name = nameElement.ValueKind == JsonValueKind.String ? nameElement.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;

                var runways = new List<Runway>();

                if (entry.TryGetProperty("runways", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var runway in list.EnumerateArray())
                    {
                        if (runway.ValueKind != JsonValueKind.Object) continue;

                        var course = ReadNumber(runway, "course");
                        var length = ReadNumber(runway, "length");
                        var width = ReadNumber(runway, "width");

                        runways.Add(new Runway
                        {
                            Name = runway.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                                ? (n.GetString() ?? "")
                                : "",
                            TrueHeadingDegrees = HeadingFromCourse(course),
                            LengthMeters = length,
                            WidthMeters = width,
                        });
                    }
                }

                result[name!] = runways;
            }
        }

        return result;
    }

    private static double ReadNumber(JsonElement parent, string property)
    {
        if (!parent.TryGetProperty(property, out var element)) return 0;

        return element.ValueKind switch
        {
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => 0,
        };
    }

    /// <summary>
    /// DCS reports a runway's <c>course</c> in radians with the opposite sign to a compass
    /// heading - the community wiki's advice is literally "multiply by -1 to make it useful".
    /// This turns it into degrees true, 0-360.
    /// </summary>
    internal static double HeadingFromCourse(double courseRadians) =>
        DcsIntelService.NormalizeBearing(-courseRadians * 180.0 / Math.PI);

    // ---------------------------------------------------------------------------------------
    // Which airfield did they mean?
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Works out which airfield the pilot means. The pilot's own position comes first, on purpose.
    ///
    /// Airfield names are the weakest part of this whole feature: "Mineralnye Vody", "Kobuleti",
    /// "Batumi" are exactly the words speech recognition gets wrong, and a mis-transcription that
    /// happens to match a different airfield produces a confidently wrong answer. The pilot's
    /// position can't be mis-heard. So if we know where they are and they are at or near a field,
    /// that is the answer - unless they clearly named a different one.
    /// </summary>
    private async Task<(Airfield?, string, Unit?)> ResolveAirfieldAsync(GrpcChannel channel, Metadata headers,
        DateTime deadline, string transcript, string rawPlayerName, Coalition friendly,
        List<Airfield> airfields, CancellationToken token, string? knownGroupName = null)
    {
        // The transcript is passed along as a second way to identify the pilot: saying "active
        // runway for Punch 1-1" names them, which works even when their SRS name and their DCS
        // name don't match.
        var unit = await _intel.FindRequesterUnitAsync(channel, headers, deadline,
            rawPlayerName, transcript, friendly, token, knownGroupName);

        Airfield? nearest = null;
        var nearestDistance = double.MaxValue;

        if (unit?.Position != null)
        {
            foreach (var airfield in airfields)
            {
                var distance = DcsIntelService.DistanceNm(unit.Position.Lat, unit.Position.Lon, airfield.Lat, airfield.Lon);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearest = airfield;
                }
            }
        }

        // Did they name one? Checked against the pilot's own callsign as well, so a pilot called
        // "Batumi 1-1" doesn't name an airfield just by identifying themselves.
        var named = MatchAirfieldByName(transcript, airfields, rawPlayerName);

        // Sitting on the ramp or in the pattern: their own field is what they mean, whatever a
        // garbled word in the transcript looked like.
        if (nearest != null && nearestDistance <= _config.DcsAirfieldAtFieldNm)
        {
            if (named != null && named != nearest)
                return (named, $"named in the request, though the pilot is at {nearest.SpokenName}", unit);

            return (nearest, $"the pilot is at it, {nearestDistance:0.#} NM from the centre", unit);
        }

        // Airborne and away from any field: a named airfield is now the better signal.
        if (named != null)
            return (named, "named in the request", unit);

        if (nearest == null)
            return (null, "no airfield named, and the requesting pilot could not be located", unit);

        if (nearestDistance > _config.DcsAirfieldMaxDistanceNm)
            return (null, $"the pilot is {nearestDistance:0} NM from the nearest airfield " +
                          $"({nearest.SpokenName}), beyond the {_config.DcsAirfieldMaxDistanceNm:0} NM limit", unit);

        return (nearest, $"nearest to the pilot, {nearestDistance:0} NM", unit);
    }

    /// <summary>
    /// Finds an airfield named somewhere in the transcript. Matching is done on canonical keys, so
    /// spacing and punctuation don't matter, and the longest matching name wins - otherwise
    /// "Mineralnye Vody" would be beaten by any shorter name that happens to be a substring of it.
    /// </summary>
    /// <param name="rawPlayerName">
    /// The requesting pilot's SRS name, if known. A name that only matches because it is part of
    /// the pilot's own callsign is not them naming an airfield.
    /// </param>
    internal static Airfield? MatchAirfieldByName(string? transcript, List<Airfield> airfields,
        string? rawPlayerName = null)
    {
        if (string.IsNullOrWhiteSpace(transcript)) return null;

        var haystack = PilotNames.CanonicalKey(transcript);
        if (haystack.Length == 0) return null;

        var pilotKey = PilotNames.CanonicalKey(rawPlayerName);

        Airfield? best = null;
        var bestLength = 0;

        foreach (var airfield in airfields)
        {
            foreach (var candidate in new[] { airfield.Name, airfield.DisplayName })
            {
                var key = PilotNames.CanonicalKey(candidate);

                // Three characters is short enough to appear inside unrelated words.
                if (key.Length < 4) continue;

                // Their own callsign is not an airfield name, even when it reads like one.
                if (pilotKey.Length > 0 && pilotKey.Contains(key, StringComparison.Ordinal)) continue;

                if (haystack.Contains(key, StringComparison.Ordinal) && key.Length > bestLength)
                {
                    best = airfield;
                    bestLength = key.Length;
                }
            }
        }

        return best;
    }

    // ---------------------------------------------------------------------------------------
    // Conditions
    // ---------------------------------------------------------------------------------------

    private async Task<AirfieldConditions> GetConditionsAsync(GrpcChannel channel, Metadata headers,
        DateTime deadline, Airfield airfield, CancellationToken token)
    {
        var atmosphere = new AtmosphereService.AtmosphereServiceClient(channel);
        var samplePosition = new InputPosition
        {
            Lat = airfield.Lat,
            Lon = airfield.Lon,
            Alt = airfield.ElevationMeters + WindSampleHeightMeters,
        };

        var wind = await atmosphere.GetWindAsync(
            new GetWindRequest { Position = samplePosition }, headers, deadline, token);

        var air = await atmosphere.GetTemperatureAndPressureAsync(
            new GetTemperatureAndPressureRequest { Position = samplePosition }, headers, deadline, token);

        // DCS-gRPC already gives the wind as the direction it blows FROM, in degrees true. An ATIS
        // reports magnetic, so it has to be converted like every other bearing the bot speaks.
        var declination = await _intel.GetDeclinationAsync(channel, headers, deadline, airfield.Lat, airfield.Lon, token);
        var windTrue = DcsIntelService.NormalizeBearing(wind.Heading);
        var windMagnetic = _config.DcsIntelMagneticBearings
            ? DcsIntelService.NormalizeBearing(windTrue - declination)
            : windTrue;

        var windKnots = wind.Strength * MetersPerSecondToKnots;

        return new AirfieldConditions
        {
            Airfield = airfield,
            WindFromMagnetic = (int)Math.Round(windMagnetic),
            WindKnots = windKnots,
            TemperatureCelsius = air.Temperature - 273.15,
            QnhHectopascals = air.Pressure / PascalsPerHectopascal,
            QnhInchesHg = air.Pressure / PascalsPerInchHg,
            RunwayEnds = RankRunwayEnds(airfield.Runways, windTrue, windKnots, declination),
        };
    }

    // ---------------------------------------------------------------------------------------
    // The actual decision
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Turns each runway strip into its two usable directions and ranks them by how much headwind
    /// they offer - which is what "runway in use" means. Ties (dead calm, or a pure crosswind) are
    /// broken by the smaller crosswind first and then by the longer runway, so the answer is
    /// stable rather than dependent on the order DCS happened to list them in.
    /// </summary>
    /// <param name="windFromTrue">Direction the wind comes from, degrees true.</param>
    /// <param name="windKnots">Wind speed in knots.</param>
    /// <param name="declination">Magnetic declination, for the spoken designators.</param>
    internal static List<RunwayEnd> RankRunwayEnds(List<Runway> runways, double windFromTrue,
        double windKnots, double declination)
    {
        var ends = new List<RunwayEnd>();

        foreach (var runway in runways)
        {
            // A strip can be landed on from either direction.
            foreach (var heading in new[]
                     {
                         DcsIntelService.NormalizeBearing(runway.TrueHeadingDegrees),
                         DcsIntelService.NormalizeBearing(runway.TrueHeadingDegrees + 180),
                     })
            {
                var magnetic = DcsIntelService.NormalizeBearing(heading - declination);
                var offset = (windFromTrue - heading) * Math.PI / 180.0;

                ends.Add(new RunwayEnd
                {
                    Designator = DesignatorFor(magnetic, runway.Name),
                    TrueHeadingDegrees = heading,
                    MagneticHeadingDegrees = magnetic,
                    LengthMeters = runway.LengthMeters,
                    HeadwindKnots = windKnots * Math.Cos(offset),
                    CrosswindKnots = Math.Abs(windKnots * Math.Sin(offset)),
                });
            }
        }

        return ends
            .OrderByDescending(e => Math.Round(e.HeadwindKnots, 1))
            .ThenBy(e => Math.Round(e.CrosswindKnots, 1))
            .ThenByDescending(e => e.LengthMeters)
            .ThenBy(e => e.MagneticHeadingDegrees)
            .ToList();
    }

    /// <summary>
    /// The number painted on the threshold: the magnetic heading divided by ten and rounded, with
    /// 0 becoming 36.
    ///
    /// DCS's own <c>Name</c> for the strip is preferred when it agrees to within one - it is what
    /// that terrain's charts show, and trusting it keeps the bot consistent with the kneeboard
    /// even where the magnetic model differs slightly. When it names the other end of the strip,
    /// this end is that number plus 18 (side swapped); when it fits neither, or is missing, the
    /// computed value is used. Always two digits: "4" is said "04".
    /// </summary>
    internal static string DesignatorFor(double magneticHeading, string? dcsName)
    {
        var computed = (int)Math.Round(DcsIntelService.NormalizeBearing(magneticHeading) / 10.0);
        if (computed == 0) computed = 36;
        if (computed > 36) computed -= 36;

        if (!string.IsNullOrWhiteSpace(dcsName))
        {
            // Names look like "13", "31L", "04R", and sometimes "4" - the leading digits, then a side.
            var trimmed = dcsName.Trim();
            var digits = new string(trimmed.TakeWhile(char.IsDigit).ToArray());
            var side = trimmed[digits.Length..].Trim().ToUpperInvariant();
            if (int.TryParse(digits, out var named) && named is >= 1 and <= 36 && side is "" or "L" or "R" or "C")
            {
                static int Apart(int a, int b) => Math.Min(Math.Abs(a - b), 36 - Math.Abs(a - b));
                if (Apart(named, computed) <= 1)
                    return named.ToString("00", CultureInfo.InvariantCulture) + side;

                // DCS names one end of a strip. The other end is that number plus 18, with the
                // side swapped - not the heading rounded again, which with the declination lands
                // on numbers no chart has (Krymsk's 22 came out as 23, Kutaisi's 07 as 08).
                var reciprocal = named > 18 ? named - 18 : named + 18;
                if (Apart(reciprocal, computed) <= 1)
                    return reciprocal.ToString("00", CultureInfo.InvariantCulture) + side switch { "L" => "R", "R" => "L", _ => side };
            }
        }

        return computed.ToString("00", CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------------------------------
    // Saying it out loud
    // ---------------------------------------------------------------------------------------

    /// <summary>"Batumi, runway in use one three, wind one three zero at one two knots."</summary>
    internal static string BuildRunwayInUse(AirfieldConditions conditions, AppConfig config)
    {
        var airfield = conditions.Airfield;
        if (airfield == null) return config.DcsAirfieldUnknownReply;

        if (conditions.Best == null)
            return $"{airfield.SpokenName}, runway unknown, {SpeakWind(conditions, config)}.";

        return $"{airfield.SpokenName}, runway in use {SpeakDesignator(conditions.Best.Designator, config)}, " +
               $"{SpeakWind(conditions, config)}.";
    }

    /// <summary>The full report: wind, temperature, pressure, runway.</summary>
    internal static string BuildAtis(AirfieldConditions conditions, AppConfig config)
    {
        var airfield = conditions.Airfield;
        if (airfield == null) return config.DcsAirfieldUnknownReply;

        var parts = new List<string>
        {
            $"{airfield.SpokenName} information",
            SpeakWind(conditions, config),
            SpeakTemperature(conditions.TemperatureCelsius, config),
            SpeakPressure(conditions, config),
        };

        parts.Add(conditions.Best != null
            ? $"runway in use {SpeakDesignator(conditions.Best.Designator, config)}"
            : "runway in use unknown");

        return string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p))) + ".";
    }

    /// <summary>"wind one three zero at one two knots", or "wind calm".</summary>
    internal static string SpeakWind(AirfieldConditions conditions, AppConfig config)
    {
        var knots = (int)Math.Round(conditions.WindKnots);
        if (knots <= 1) return "wind calm";

        var direction = config.DcsIntelSlowSpeech
            ? DcsIntelService.SpeakBearing(conditions.WindFromMagnetic)
            : DcsIntelService.BearingText(conditions.WindFromMagnetic);

        var speed = config.DcsIntelSlowSpeech
            ? SpeakDigits(knots)
            : knots.ToString(CultureInfo.InvariantCulture);

        return $"wind {direction} at {speed} knots";
    }

    internal static string SpeakTemperature(double celsius, AppConfig config)
    {
        var rounded = (int)Math.Round(celsius);
        var magnitude = Math.Abs(rounded);

        // Digit by digit ("one five"), not as a word ("fifteen") - it is a reading, not a count,
        // and it is what an ATIS sounds like.
        var spoken = config.DcsIntelSlowSpeech
            ? SpeakDigits(magnitude)
            : magnitude.ToString(CultureInfo.InvariantCulture);

        return rounded < 0 ? $"temperature minus {spoken}" : $"temperature {spoken}";
    }

    /// <summary>
    /// Pressure, in whichever unit the squadron's aircraft use. "Both" says QNH in hectopascals
    /// and then the altimeter setting in inches, which is the practical choice for a mixed flight
    /// of western and eastern types.
    /// </summary>
    internal static string SpeakPressure(AirfieldConditions conditions, AppConfig config)
    {
        var hpa = (int)Math.Round(conditions.QnhHectopascals);
        var inHgHundredths = (int)Math.Round(conditions.QnhInchesHg * 100);

        var qnh = config.DcsIntelSlowSpeech ? SpeakDigits(hpa) : hpa.ToString(CultureInfo.InvariantCulture);
        var altimeter = config.DcsIntelSlowSpeech
            ? SpeakDigits(inHgHundredths)
            : (inHgHundredths / 100.0).ToString("0.00", CultureInfo.InvariantCulture);

        return config.DcsAirfieldPressureUnit switch
        {
            PressureUnit.InchesHg => $"altimeter {altimeter}",
            PressureUnit.Hectopascals => $"QNH {qnh}",
            _ => $"QNH {qnh}, altimeter {altimeter}",
        };
    }

    /// <summary>A runway designator read as separate digits: "13" becomes "one three".</summary>
    internal static string SpeakDesignator(string designator, AppConfig config)
    {
        if (!config.DcsIntelSlowSpeech) return designator;

        var builder = new List<string>();
        foreach (var c in designator)
        {
            if (char.IsDigit(c))
                builder.Add(DcsIntelService.NumberToWords(c - '0'));
            else if (char.IsLetter(c))
                builder.Add(c switch
                {
                    'L' or 'l' => "left",
                    'R' or 'r' => "right",
                    'C' or 'c' => "center",
                    _ => c.ToString(),
                });
        }

        return builder.Count > 0 ? string.Join(" ", builder) : designator;
    }

    /// <summary>
    /// Reads a number out digit by digit, as every radio number except a count is read - and with
    /// the same digit words the bearings use, so "9" is "niner" here too.
    /// </summary>
    internal static string SpeakDigits(int value)
    {
        var text = Math.Abs(value).ToString(CultureInfo.InvariantCulture);
        return string.Join(" ", text.Select(c => DcsIntelService.SpeakDigit(c - '0')));
    }
}
