using System.Text.RegularExpressions;

namespace Darkstar;

/// <summary>
/// Finding the DCS installation on this machine - for the taxi networks, which live in its
/// <c>Mods\terrains</c> folder and nowhere else. DCS-gRPC does not offer them.
///
/// The order, most trustworthy first:
/// <list type="number">
/// <item><c>DcsInstallFolder</c> in config.json, when set.</item>
/// <item>What the chat bridge hook reported: it runs inside DCS and writes DCS's own folder into
/// <c>dcs-folder.txt</c> beside the chat files. That is the DCS actually running the mission, game
/// or dedicated server, and it works for the bot as a service, which sees none of the operator's
/// registry.</item>
/// <item>Eagle Dynamics' registry entries - the current user's, then every loaded user profile's
/// (a service runs as SYSTEM, whose own registry holds no DCS).</item>
/// <item>Steam libraries, then the usual folders on every drive.</item>
/// </list>
/// A folder counts only if a DCS executable is in it, so a stale entry left by an uninstalled
/// copy is passed over rather than trusted.
/// </summary>
public static class DcsInstall
{
    /// <summary>The file the chat bridge hook writes, in the bridge folder.</summary>
    public const string HookFileName = "dcs-folder.txt";

    private static readonly string[] Executables =
    {
        Path.Combine("bin", "DCS.exe"), Path.Combine("bin-mt", "DCS.exe"), Path.Combine("bin", "DCS_server.exe"),
    };

    private static readonly string[] Products = { "DCS World", "DCS World OpenBeta", "DCS World Server" };

    /// <summary>A folder found, and how - for the check report and the editor's hint.</summary>
    public sealed record Found(string Folder, string How);

    /// <summary>Whether a folder holds a DCS installation.</summary>
    public static bool LooksLikeDcs(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && Executables.Any(e => File.Exists(Path.Combine(folder.Trim(), e)));

    /// <summary>The DCS installation, or null with every place that was looked at.</summary>
    public static (Found? Found, List<string> Looked) Find(AppConfig config)
    {
        var looked = new List<string>();

        Found? Try(string? folder, string how)
        {
            if (string.IsNullOrWhiteSpace(folder)) return null;
            var clean = Path.TrimEndingDirectorySeparator(folder.Trim().Trim('"'));
            looked.Add($"{how}: {clean}");
            if (LooksLikeDcs(clean)) return new Found(clean, how);

            // DCS started from its bin folder reports that; the installation is one up.
            var parent = Path.GetDirectoryName(clean);
            return LooksLikeDcs(parent) ? new Found(parent!, how) : null;
        }

        if (Try(config.DcsInstallFolder, "DcsInstallFolder in config.json") is { } configured) return (configured, looked);

        try
        {
            var bridge = ChatBridge.ResolveFolder(config.ChatBridgeFolder);
            var hookFile = bridge.Length == 0 ? "" : Path.Combine(bridge, HookFileName);
            if (hookFile.Length > 0 && File.Exists(hookFile) &&
                Try(File.ReadAllText(hookFile), "reported by the chat bridge hook") is { } hooked)
                return (hooked, looked);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }

        foreach (var (folder, how) in RegistryCandidates())
            if (Try(folder, how) is { } registered) return (registered, looked);

        foreach (var folder in UsualFolders())
            if (Try(folder, "usual location") is { } usual) return (usual, looked);

        return (null, looked);
    }

    /// <summary>
    /// A map's folder under <c>Mods\terrains</c>. The mission names a map the way its entry.lua
    /// does, which is not always the folder's name ("SinaiMap" lives in "Sinai", "GermanyCW" in
    /// "GermanyColdWar"), so a folder of that name is tried first and entry.lua files after.
    /// </summary>
    public static string? TerrainFolder(string dcsFolder, string theatre)
    {
        var root = Path.Combine(dcsFolder, "Mods", "terrains");
        if (string.IsNullOrWhiteSpace(theatre) || !Directory.Exists(root)) return null;

        var direct = Path.Combine(root, theatre);
        if (Directory.Exists(direct)) return direct;

        try
        {
            foreach (var folder in Directory.GetDirectories(root))
            {
                var entry = Path.Combine(folder, "entry.lua");
                if (File.Exists(entry) && DeclaresTheatre(File.ReadAllText(entry), theatre)) return folder;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Whether an entry.lua declares this map id (<c>self_ID = "..."</c> or <c>['id'] = "..."</c>).</summary>
    internal static bool DeclaresTheatre(string entryLua, string theatre) =>
        Regex.IsMatch(entryLua, $@"(self_ID|\['id'\])\s*=\s*""{Regex.Escape(theatre)}""");

    /// <summary>The taxi network folder of a map, or null.</summary>
    public static string? TaxiwayFolder(string dcsFolder, string theatre) =>
        TerrainFolder(dcsFolder, theatre) is { } terrain && Directory.Exists(Path.Combine(terrain, "AirfieldsTaxiways"))
            ? Path.Combine(terrain, "AirfieldsTaxiways")
            : null;

    private static IEnumerable<(string? Folder, string How)> RegistryCandidates()
    {
        if (!OperatingSystem.IsWindows()) yield break;

        foreach (var product in Products)
            yield return (ReadRegistry(@"HKEY_CURRENT_USER\Software\Eagle Dynamics\" + product, "Path"), $"registry ({product})");

        // A service is SYSTEM; the operator's entries are in their own, loaded profile.
        string[] users;
        try { users = Microsoft.Win32.Registry.Users.GetSubKeyNames(); }
        catch (Exception) { users = Array.Empty<string>(); }
        foreach (var user in users.Where(u => u.StartsWith("S-1-5-21-", StringComparison.Ordinal) && !u.EndsWith("_Classes", StringComparison.Ordinal)))
            foreach (var product in Products)
                yield return (ReadRegistry($@"HKEY_USERS\{user}\Software\Eagle Dynamics\" + product, "Path"), $"registry of another user ({product})");

        var steam = ReadRegistry(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath")
                    ?? ReadRegistry(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        if (steam != null)
        {
            var libraries = new List<string> { steam };
            try
            {
                var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf)) libraries.AddRange(SteamLibraries(File.ReadAllText(vdf)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

            foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
                yield return (Path.Combine(library, "steamapps", "common", "DCSWorld"), "Steam library");
        }
    }

    /// <summary>Steam's library folders from libraryfolders.vdf (<c>"path"  "D:\\SteamLibrary"</c>).</summary>
    internal static IEnumerable<string> SteamLibraries(string vdf) =>
        Regex.Matches(vdf, @"""path""\s+""([^""]+)""").Select(m => m.Groups[1].Value.Replace(@"\\", @"\"));

    private static IEnumerable<string> UsualFolders()
    {
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).ToArray(); }
        catch (Exception) { yield break; }

        foreach (var drive in drives)
        {
            var root = drive.RootDirectory.FullName;
            foreach (var product in Products)
            {
                yield return Path.Combine(root, "Program Files", "Eagle Dynamics", product);
                yield return Path.Combine(root, "Eagle Dynamics", product);
                yield return Path.Combine(root, "Games", product);
                yield return Path.Combine(root, product);
            }
        }
    }

    private static string? ReadRegistry(string key, string value)
    {
        if (!OperatingSystem.IsWindows()) return null;
        try { return Microsoft.Win32.Registry.GetValue(key, value, null) as string; }
        catch (Exception) { return null; }
    }
}
