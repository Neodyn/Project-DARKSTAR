using Grpc.Core;
using Grpc.Net.Client;
using RurouniJones.Dcs.Grpc.V0.Coalition;
using RurouniJones.Dcs.Grpc.V0.Common;
using RurouniJones.Dcs.Grpc.V0.Custom;
using RurouniJones.Dcs.Grpc.V0.World;

namespace Darkstar;

/// <summary>
/// Everything taxiing needs from a running mission and this machine, in one place: which map is
/// loaded (DCS-gRPC), the airfields with runways and stands (one Eval call), the DCS installation
/// and that map's .rn4 files, matched to the airfields, and the holding point signs of the charts.
/// </summary>
public static class DcsTaxiService
{
    /// <summary>What was loaded, and what went wrong on the way - the check report prints all of it.</summary>
    public sealed class Snapshot
    {
        public string Theatre { get; init; } = "";
        public double Declination { get; init; }
        public List<TaxiAirfield> Airfields { get; init; } = new();
        public DcsInstall.Found? Dcs { get; init; }
        public List<string> DcsLooked { get; init; } = new();
        public string? TaxiwayFolder { get; init; }
        public int NetworkFiles { get; init; }
        public int UnreadableFiles { get; init; }
        public List<string> Problems { get; init; } = new();

        /// <summary>The networks read from <see cref="TaxiwayFolder"/>, kept so a reload of the same map need not read them again.</summary>
        public List<TaxiNetwork> Networks { get; init; } = new();

        /// <summary>When it was loaded (UTC).</summary>
        public DateTime LoadedAt { get; init; } = DateTime.UtcNow;
    }

    /// <summary>Which map the running mission is on, as DCS calls it ("PersianGulf").</summary>
    /// <exception cref="RpcException">DCS-gRPC cannot be reached, or no mission is running.</exception>
    public static async Task<string> TheatreAsync(AppConfig config, TimeSpan timeout, CancellationToken token = default) =>
        (await new WorldService.WorldServiceClient(DcsGrpcChannels.For(config.DcsGrpcAddress))
            .GetTheatreAsync(new GetTheatreRequest(), DcsGrpcChannels.HeadersFor(config.DcsGrpcApiKey), DateTime.UtcNow + timeout, token)).Theatre ?? "";

    /// <summary>A player's aircraft, for putting a holding point where it stands.</summary>
    public sealed record PlayerPosition(string Name, double Lat, double Lon);

    /// <summary>Every player in an aircraft, both sides.</summary>
    public static async Task<List<PlayerPosition>> PlayersAsync(AppConfig config, TimeSpan timeout, CancellationToken token = default)
    {
        var response = await new CoalitionService.CoalitionServiceClient(DcsGrpcChannels.For(config.DcsGrpcAddress))
            .GetPlayerUnitsAsync(new GetPlayerUnitsRequest { Coalition = Coalition.All }, DcsGrpcChannels.HeadersFor(config.DcsGrpcApiKey),
                DateTime.UtcNow + timeout, token);
        return response.Units.Where(u => u.Position != null)
            .Select(u => new PlayerPosition(string.IsNullOrWhiteSpace(u.PlayerName) ? u.Name : u.PlayerName, u.Position.Lat, u.Position.Lon))
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Loads everything. With <paramref name="previous"/> from the same map, its networks are used
    /// again instead of read again: the airfields (which stands are taken right now) are always
    /// asked afresh, the .rn4 files do not change while DCS runs.
    /// </summary>
    public static async Task<Snapshot> LoadAsync(AppConfig config, TimeSpan timeout, CancellationToken token,
        Snapshot? previous = null)
    {
        var problems = new List<string>();
        var channel = DcsGrpcChannels.For(config.DcsGrpcAddress);
        var headers = DcsGrpcChannels.HeadersFor(config.DcsGrpcApiKey);
        DateTime Deadline() => DateTime.UtcNow + timeout;

        var theatre = "";
        try
        {
            theatre = await TheatreAsync(config, timeout, token);
        }
        catch (RpcException ex)
        {
            problems.Add($"DCS-gRPC did not say which map is loaded: {ex.Status.Detail} ({ex.StatusCode}). Is a mission running?");
        }

        var airfields = new List<TaxiAirfield>();
        try
        {
            var response = await new CustomService.CustomServiceClient(channel)
                .EvalAsync(new EvalRequest { Lua = TaxiData.QueryLua }, headers, Deadline(), token);
            airfields = TaxiData.Parse(response.Json);
            if (airfields.Count == 0) problems.Add("The mission reported no airbases.");
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.PermissionDenied)
        {
            problems.Add("DCS-gRPC refuses Eval. Set \"evalEnabled = true\" in Saved Games\\DCS\\Config\\dcs-grpc.lua on the DCS machine and restart the mission - " +
                         "runways and parking spots come from there.");
        }
        catch (RpcException ex)
        {
            problems.Add($"Reading the airbases failed: {ex.Status.Detail} ({ex.StatusCode}).");
        }

        double declination = 0;
        if (airfields.FirstOrDefault(a => a.Lat != 0 || a.Lon != 0) is { } anyField)
        {
            try
            {
                declination = (await new CustomService.CustomServiceClient(channel).GetMagneticDeclinationAsync(
                    new GetMagneticDeclinationRequest { Lat = anyField.Lat, Lon = anyField.Lon, Alt = 0 }, headers, Deadline(), token)).Declination;
            }
            catch (RpcException) { /* true headings then; the designators may be off by one */ }
        }

        var (dcs, looked) = DcsInstall.Find(config);
        string? folder = null;
        int files = 0, unreadable = 0;
        var networks = new List<TaxiNetwork>();

        if (dcs == null)
            problems.Add("No DCS installation found on this machine. Set DcsInstallFolder (CH8), or update the chat bridge hook so it reports the folder.");
        else if (theatre.Length > 0)
        {
            folder = DcsInstall.TaxiwayFolder(dcs.Folder, theatre);
            if (folder == null)
                problems.Add($"No AirfieldsTaxiways folder for the map \"{theatre}\" under {Path.Combine(dcs.Folder, "Mods", "terrains")}.");
            else if (previous != null && previous.Networks.Count > 0 &&
                     string.Equals(previous.TaxiwayFolder, folder, StringComparison.OrdinalIgnoreCase))
            {
                networks = previous.Networks;
                files = previous.NetworkFiles;
                unreadable = previous.UnreadableFiles;
                TaxiData.Attach(airfields, networks);
            }
            else
            {
                (networks, var bad) = TaxiData.ReadFolder(folder);
                files = networks.Count + bad;
                unreadable = bad;
                TaxiData.Attach(airfields, networks);
            }
        }

        TaxiSigns.Attach(airfields, AirfieldChartBook.LoadOwn(out var chartProblem).Merged(theatre));
        if (chartProblem != null) problems.Add($"{chartProblem} The built-in airfield charts are used.");

        return new Snapshot
        {
            Theatre = theatre,
            Declination = declination,
            Airfields = airfields,
            Dcs = dcs,
            DcsLooked = looked,
            TaxiwayFolder = folder,
            NetworkFiles = files,
            UnreadableFiles = unreadable,
            Problems = problems,
            Networks = networks,
        };
    }
}
