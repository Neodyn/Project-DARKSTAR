namespace Darkstar.Wheel;

/// <summary>
/// Starts the radio wheel: one instance per PC, settings from %LOCALAPPDATA%\Darkstar\wheel.json,
/// and from then on an icon in the notification area. See <see cref="WheelApp"/>. "--reset" puts the
/// key, button, hat and size back to the defaults (the Start menu entry for it); started while the
/// wheel runs, it opens the running wheel's status window instead.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The wheel as a PNG, without DCS and without the tray icon - see WheelPreview.
        if (args.Length >= 2 && string.Equals(args[0], "--wheel-png", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return WheelPreview.Save(args[1], args.Length >= 3 ? args[2] : null);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not write {args[1]}: {ex.Message}", "D.A.R.K.S.T.A.R. Radio Wheel",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        // Per-monitor aware, so the DCS window's size comes back in real pixels and the wheel is
        // centred on it even with Windows scaling at 125 or 150 %. Before anything shows a window -
        // the reset's message too.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        var reset = args.Any(a => string.Equals(a, "--reset", StringComparison.OrdinalIgnoreCase));

        // Two wheels would both react to the same key and send every pick twice. Started again, the
        // wheel that runs opens its status window instead - that is what somebody clicking the Start
        // menu entry a second time is looking for.
        using var single = new Mutex(true, "Darkstar.Wheel.SingleInstance", out var first);
        if (!first)
        {
            var told = EventWaitHandle.TryOpenExisting(ShowStatusSignal, out var signal) && signal.Set();
            signal?.Dispose();
            if (reset)
                MessageBox.Show("The radio wheel is running, so its settings were not touched. Use \"Reset...\" in its status window" +
                    (told ? ", which is open now." : " (double-click its icon in the notification area)."),
                    "D.A.R.K.S.T.A.R. Radio Wheel", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (!told)
                MessageBox.Show("The radio wheel is already running - its icon is in the notification area.",
                    "D.A.R.K.S.T.A.R. Radio Wheel", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }

        var path = WheelSettings.DefaultPath;

        // The Start menu's "Reset the radio wheel's keys": for when the key or button learnt is one
        // that cannot be pressed any more, or the file is in a state nobody wants to edit by hand.
        if (reset) return ResetKeys(path);

        var firstStart = !File.Exists(path);
        var settings = WheelSettings.Load(path, out var problem);

        // Written once with the defaults, so "Open the settings file" has something to open.
        if (firstStart) settings.Save(path);

        using var showStatus = new EventWaitHandle(false, EventResetMode.AutoReset, ShowStatusSignal);
        Application.Run(new WheelApp(settings, path, problem, firstStart, showStatus));
        return 0;
    }

    /// <summary>Set by a second start; the running wheel opens its status window when it sees it.</summary>
    internal const string ShowStatusSignal = "Darkstar.Wheel.ShowStatus";

    private static int ResetKeys(string path)
    {
        try
        {
            var settings = WheelSettings.Load(path, out _);
            var backup = WheelSettings.Backup(path);
            settings.Reset(everything: false);
            var error = settings.Save(path);
            if (error != null) throw new IOException(error);

            MessageBox.Show($"The radio wheel opens with {settings.DescribeBinding()} again; the joystick button, the hat and the size " +
                            "are back to their defaults. The callsign stayed." +
                            (backup != null ? $"\n\nThe settings before: {backup}" : ""),
                "D.A.R.K.S.T.A.R. Radio Wheel", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not reset {path}: {ex.Message}", "D.A.R.K.S.T.A.R. Radio Wheel",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
