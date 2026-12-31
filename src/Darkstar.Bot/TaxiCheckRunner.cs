using System.Globalization;

namespace Darkstar;

/// <summary>
/// <c>Darkstar.exe --taxi-check [airfield]</c>: reads the taxi networks of the map the running
/// mission is on and writes what the bot makes of them - see <see cref="TaxiCheck"/>. Needs a
/// mission running with DCS-gRPC (Eval on, as for the runway in use) and the DCS installation on
/// this machine. Changes nothing anywhere, connects to nothing but DCS-gRPC, so it is safe to run
/// while the service is live.
/// </summary>
public static class TaxiCheckRunner
{
    public static bool IsRequested(string[] args) =>
        args.Any(a => a.Equals("--taxi-check", StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args)
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "config.json");
        AppConfig config;
        try
        {
            config = (File.Exists(configPath) ? AppConfig.LoadReadOnly(configPath) : null) ?? new AppConfig();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ERROR: config.json could not be read ({ex.Message}).");
            return 1;
        }

        AirfieldChartBook.Folder = Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? AppContext.BaseDirectory;

        // An optional airfield name after the switch narrows the report to that one.
        var index = Array.FindIndex(args, a => a.Equals("--taxi-check", StringComparison.OrdinalIgnoreCase));
        var only = index + 1 < args.Length && !args[index + 1].StartsWith("--", StringComparison.Ordinal) ? args[index + 1] : null;

        // Which program is running: "0.0.0-dev" is the same for every development build, and a report
        // from an old Darkstar.exe (an installed copy, a service still running the last version) looks
        // just like a new one otherwise.
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Darkstar.exe");
        var built = File.Exists(exe) ? File.GetLastWriteTime(exe).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "unknown";
        var build = $"{VersionInfo.Display}, built {built}, taxi check format {TaxiCheck.Format}, {TaxiCheck.WithoutProfile(exe)}";
        Console.WriteLine($"Darkstar {build}");

        Console.WriteLine($"Reading the mission over DCS-gRPC at {config.DcsGrpcAddress} ...");
        DcsTaxiService.Snapshot snapshot;
        try
        {
            snapshot = DcsTaxiService.LoadAsync(config, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ERROR: {ex.Message}");
            return 1;
        }

        Console.WriteLine($"Map: {(snapshot.Theatre.Length == 0 ? "(unknown)" : snapshot.Theatre)}");
        Console.WriteLine(snapshot.Dcs == null ? "DCS installation: not found" : $"DCS installation: {TaxiCheck.WithoutProfile(snapshot.Dcs.Folder)} ({snapshot.Dcs.How})");
        Console.WriteLine($"Taxi network files: {snapshot.NetworkFiles} ({snapshot.UnreadableFiles} unreadable)");
        foreach (var problem in snapshot.Problems) Console.WriteLine($"PROBLEM: {TaxiCheck.WithoutProfile(problem)}");

        var fields = snapshot.Airfields
            .Where(a => a.IsAirdrome)
            .Where(a => only == null || a.Name.Contains(only, StringComparison.OrdinalIgnoreCase))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var results = fields.Select(f => TaxiCheck.CheckField(f, snapshot.Declination)).ToList();
        Console.WriteLine();
        foreach (var r in results)
            Console.WriteLine($"  {r.Field.Name,-28} {(r.Field.Network == null ? "no network" : $"{r.RoutesFound,3} of {r.RoutesTried,-3} routes")}");

        var folder = Path.Combine(AppContext.BaseDirectory, "taxi-check");
        Directory.CreateDirectory(folder);
        var safeName = new string((snapshot.Theatre.Length == 0 ? "map" : snapshot.Theatre).Where(char.IsLetterOrDigit).ToArray());
        var file = Path.Combine(folder, $"taxi-check-{safeName}.html");
        File.WriteAllText(file, TaxiCheck.Html(snapshot, results, build));

        Console.WriteLine();
        Console.WriteLine($"Report with a drawing per airfield: {file}");
        return snapshot.Problems.Count == 0 && results.Any(r => r.RoutesFound > 0) ? 0 : 2;
    }
}
