namespace Darkstar;

/// <summary>How a line of the wheel's status window reads: fine, worth a look, broken, or just information.</summary>
public enum WheelCheckLevel
{
    Ok,
    Warning,
    Problem,
    Info,
}

/// <summary>One line of the status window: what is checked, and what was found.</summary>
public sealed record WheelCheck(WheelCheckLevel Level, string Title, string Detail);

/// <summary>A DCS Saved Games folder on this PC and the wheel's client hook in it.</summary>
/// <param name="Name">The folder's name: "DCS", "DCS.openbeta".</param>
/// <param name="Installed">Whether Scripts\Hooks\Darkstar-Wheel.lua is there.</param>
/// <param name="Current">Whether it is the same file as the one this wheel was installed with.</param>
public sealed record WheelHookFolder(string Name, bool Installed, bool Current);

/// <summary>Everything about the PC the status window looks at - gathered by the wheel, judged here.</summary>
public sealed record WheelEnvironment(
    bool KeyboardHookActive,
    bool? JoystickConnected,
    IReadOnlyList<WheelHookFolder> Hooks,
    bool DcsRunning,
    WheelState? State,
    int UnsentPicks);

/// <summary>
/// What the radio wheel's status window says: which key and which button open it, and everything
/// that has to be in place for a pick to reach the server - the keyboard hook, the joystick, the
/// client hook in each DCS, an answer from the server. Pure, so every sentence is tested; the
/// window only draws them.
///
/// Written for the moment a pilot says "the wheel does nothing": each line that is not fine says
/// what to do about it.
/// </summary>
public static class WheelChecks
{
    /// <summary>The client hook's file name, in Saved Games\&lt;DCS&gt;\Scripts\Hooks.</summary>
    public const string HookFile = "Darkstar-Wheel.lua";

    public static List<WheelCheck> Build(WheelSettings settings, WheelEnvironment environment)
    {
        var checks = new List<WheelCheck>();
        var hasKey = settings.KeyCode != 0;
        var hasButton = settings.JoystickId >= 0 && settings.JoystickButton > 0;

        // --- what opens it -------------------------------------------------------------------
        if (!hasKey && !hasButton)
            checks.Add(new(WheelCheckLevel.Problem, "Nothing opens the wheel",
                "No key and no joystick button. Learn one below, or reset the keys to get Scroll Lock back."));
        else if (hasKey && !environment.KeyboardHookActive)
            checks.Add(new(WheelCheckLevel.Problem, $"Wheel key: {settings.KeyName}, but it does not work",
                "Windows refused the keyboard hook. Restart the wheel; a joystick button works without it."));
        else if (hasKey)
            checks.Add(new(WheelCheckLevel.Ok, $"Wheel key: {settings.KeyName}",
                "Opens the wheel while DCS is in front; elsewhere the key does what it always does."));
        else
            checks.Add(new(WheelCheckLevel.Info, "No wheel key", "Only the joystick button opens the wheel."));

        if (!hasButton)
            checks.Add(new(WheelCheckLevel.Info, "No joystick button", "Optional - a button and the hat let you pick without letting go of the stick."));
        else if (environment.JoystickConnected == false)
            checks.Add(new(WheelCheckLevel.Warning, $"Button {settings.JoystickButton} on joystick {settings.JoystickId + 1}: not connected",
                "Plug it in. If it is plugged in, Windows has numbered the devices anew - learn the button again."));
        else
            checks.Add(new(WheelCheckLevel.Ok, $"Button {settings.JoystickButton} on joystick {settings.JoystickId + 1}",
                settings.UseHat ? "Opens and confirms; the hat on that joystick picks the slice." : "Opens and confirms; the hat is not used."));

        // --- where a pick goes ---------------------------------------------------------------
        if (environment.Hooks.Count == 0)
        {
            checks.Add(new(WheelCheckLevel.Problem, "No DCS found in Saved Games",
                "DCS creates its folder there on the first start. Start DCS once, then install the wheel again - it puts the hook in."));
        }
        else
        {
            foreach (var hook in environment.Hooks)
            {
                var where = $@"Saved Games\{hook.Name}";
                if (!hook.Installed)
                    checks.Add(new(environment.Hooks.Any(h => h.Installed) ? WheelCheckLevel.Warning : WheelCheckLevel.Problem,
                        $"{where}: no DCS hook", $"Picks made while flying this DCS go nowhere. Install the wheel again and tick {hook.Name}."));
                else if (!hook.Current)
                    checks.Add(new(WheelCheckLevel.Warning, $"{where}: an older DCS hook",
                        "Not the one this wheel came with. Install the wheel again to replace it."));
                else
                    checks.Add(new(WheelCheckLevel.Ok, $"{where}: DCS hook installed", "Picks reach the server's chat from this DCS."));
            }
        }

        checks.Add(environment.DcsRunning
            ? new(WheelCheckLevel.Info, "DCS is running", "The wheel opens while its window is in front.")
            : new(WheelCheckLevel.Info, "DCS is not running", "The wheel only opens in front of DCS - \"Try the wheel\" works without it."));

        // --- what the server answers ---------------------------------------------------------
        if (environment.State == null)
            checks.Add(new(WheelCheckLevel.Info, "No answer from a server yet",
                "Shows up after the first pick in a multiplayer mission on a server with Darkstar."));
        else if (!environment.State.Online)
            checks.Add(new(WheelCheckLevel.Warning, "The server says Darkstar is not running there", "Nothing the wheel sends is answered."));
        else
            checks.Add(new(WheelCheckLevel.Ok, $"Server answers: {environment.State.Describe()}", "Slices it does not answer are grey."));

        if (environment.UnsentPicks > 0)
            checks.Add(new(WheelCheckLevel.Problem, $"{environment.UnsentPicks} pick(s) not sent",
                "DCS has to be in a multiplayer mission, connected to a server as a client, with the hook installed."));

        return checks;
    }

    /// <summary>
    /// The client DCS folders under <paramref name="savedGames"/> - DCS, DCS.openbeta, ..., not a
    /// dedicated server's, which never runs as a client - and whether each has the hook, compared
    /// with <paramref name="shippedHook"/> (the copy installed with the wheel; null: not compared).
    /// The same rule as the wheel's setup uses to offer them.
    /// </summary>
    public static List<WheelHookFolder> FindHooks(string savedGames, string? shippedHook)
    {
        var found = new List<WheelHookFolder>();
        if (string.IsNullOrWhiteSpace(savedGames) || !Directory.Exists(savedGames)) return found;

        byte[]? shipped = null;
        try
        {
            if (shippedHook != null && File.Exists(shippedHook)) shipped = File.ReadAllBytes(shippedHook);
        }
        catch (Exception)
        {
            shipped = null;
        }

        foreach (var folder in Directory.EnumerateDirectories(savedGames, "DCS*").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(folder);
            if (!IsClientDcsFolder(name)) continue;

            var hook = Path.Combine(folder, "Scripts", "Hooks", HookFile);
            var installed = File.Exists(hook);
            var current = installed;
            if (installed && shipped != null)
            {
                try { current = File.ReadAllBytes(hook).AsSpan().SequenceEqual(shipped); }
                catch (Exception) { current = true; }   // unreadable: not a reason to call it old
            }

            found.Add(new WheelHookFolder(name, installed, current));
        }

        return found;
    }

    /// <summary>"DCS", "DCS.openbeta" - not "DCS.server", "DCS.openbeta_server".</summary>
    public static bool IsClientDcsFolder(string name) =>
        name.StartsWith("DCS", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("server", StringComparison.OrdinalIgnoreCase);

    /// <summary>The symbol a line starts with in the status window.</summary>
    public static string Symbol(WheelCheckLevel level) => level switch
    {
        WheelCheckLevel.Ok => "✓",
        WheelCheckLevel.Warning => "!",
        WheelCheckLevel.Problem => "✗",
        _ => "•",
    };
}
