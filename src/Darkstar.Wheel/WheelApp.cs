using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Darkstar.Wheel;

/// <summary>
/// The program around the wheel: an icon in the notification area, a keyboard hook and a joystick
/// poll that only react while DCS is in front, and the step that turns a pick into a file for the
/// client hook.
///
/// Driving it:
/// - the wheel key or the wheel button opens it; pressed again it takes the highlighted slice - sends
///   it, or opens its sub-wheel - and with nothing highlighted goes back a level, or closes at the top;
/// - 1-7 (top row or numpad) take that slice at once;
/// - the hat, or the left and right arrow keys, highlight a slice; Enter takes it;
/// - Enter or 0 with nothing highlighted sends the last call again;
/// - + and - make the wheel bigger or smaller, and it stays that size;
/// - Backspace goes back from a sub-wheel, Esc closes.
///
/// A slice the server does not answer (<see cref="WheelState"/>) is greyed out and sends nothing.
///
/// The status window (<see cref="WheelStatusWindow"/>) shows what opens the wheel and whether a pick
/// can reach the server; it opens by itself on the first start, from the tray icon, and when the
/// wheel is started a second time. "Try the wheel" opens the wheel without DCS and sends nothing;
/// "Reset" brings back the default key, button, hat and size, keeping wheel.json.bak.
/// </summary>
internal sealed class WheelApp : ApplicationContext
{
    private const string Title = "D.A.R.K.S.T.A.R. Radio Wheel";

    /// <summary>How long a pick may sit in the outbox before the player is told nobody took it.</summary>
    private static readonly TimeSpan PickUpWarning = TimeSpan.FromSeconds(3);

    private readonly WheelSettings _settings;
    private readonly string _settingsPath;
    private IReadOnlyList<WheelItem> _top;
    private IReadOnlyList<WheelItem> _level;
    private bool _inSubWheel;
    private readonly WheelWindow _wheel;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _bindingItem;
    private readonly System.Windows.Forms.Timer _tick;

    // The delegate has to outlive the hook: a collected delegate is a crash inside user32.
    private readonly Native.LowLevelKeyboardProc _hookProc;
    private IntPtr _hook;
    private readonly HashSet<int> _swallowed = new();

    private bool _buttonWasDown;

    // False until the joystick has been read once: a button already held then - a switch that is
    // on, or the button still down from the moment the wheel started - is not a press.
    private bool _buttonKnown;
    private bool _hatWasCentred = true;
    private DateTime _closeAt = DateTime.MaxValue;
    private readonly List<(string Path, string Label, DateTime Written)> _pending = new();

    private bool _learning;
    private LearnTarget _learnTarget;
    private DateTime _learnUntil;
    private readonly uint[] _learnBaseline = new uint[Joystick.MaxDevices];

    private uint _lastPid;
    private bool _lastPidWasDcs;

    // Whether the wheel key is held right now - for the lamp in the status window, which has to
    // light whether or not DCS is in front.
    private bool _keyHeld;

    // "Try the wheel": open without DCS in front, and nothing is sent.
    private bool _trying;

    private WheelStatusWindow? _status;
    private readonly EventWaitHandle? _showSignal;

    public WheelApp(WheelSettings settings, string settingsPath, string? loadProblem, bool firstStart = false,
        EventWaitHandle? showSignal = null)
    {
        _showSignal = showSignal;
        _settings = settings;
        _settingsPath = settingsPath;
        _top = RadioWheel.Build(settings);
        _level = _top;
        _wheel = new WheelWindow();

        _bindingItem = new ToolStripMenuItem { Enabled = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add(_bindingItem);
        menu.Items.Add(new ToolStripSeparator());
        var statusItem = new ToolStripMenuItem("Status and keys...", null, (_, _) => ShowStatus());
        statusItem.Font = new Font(statusItem.Font, FontStyle.Bold);
        menu.Items.Add(statusItem);
        menu.Items.Add("Try the wheel (sends nothing)", null, (_, _) => TryWheel());
        menu.Items.Add("Learn the wheel key or joystick button...", null, (_, _) => StartLearning(LearnTarget.Any));
        menu.Items.Add("Reset...", null, (_, _) => AskReset(null));
        menu.Items.Add("Open the settings file", null, (_, _) => OpenInShell(_settingsPath));
        menu.Items.Add("Open the folder with the DCS hook", null, (_, _) =>
            OpenInShell(Path.Combine(AppContext.BaseDirectory, "dcs", "Scripts", "Hooks")));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());

        _tray = new NotifyIcon
        {
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application,
            Text = Title,
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => ShowStatus();
        UpdateBindingText();

        _hookProc = OnKeyboard;
        _hook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _hookProc, Native.GetModuleHandle(null), 0);

        _tick = new System.Windows.Forms.Timer { Interval = 30 };
        _tick.Tick += (_, _) => OnTick();
        _tick.Start();

        if (_hook == IntPtr.Zero)
            Balloon("The wheel key will not work", "Windows refused the keyboard hook. A joystick button still works.");
        else if (loadProblem != null)
            Balloon("Settings not readable", loadProblem);
        else
            Balloon("Radio wheel ready", $"{_settings.DescribeBinding()} opens it while DCS is in front. Double-click this icon for status and keys.");

        if (firstStart) ShowStatus(firstStart: true);
    }

    // ---- what the status window reads and calls ------------------------------------------------

    internal WheelSettings Settings => _settings;
    internal bool KeyHeld => _keyHeld;
    internal bool Learning => _learning;
    internal LearnTarget LearningTarget => _learnTarget;
    internal int LearnSecondsLeft => Math.Max(0, (int)Math.Ceiling((_learnUntil - DateTime.UtcNow).TotalSeconds));

    /// <summary>Everything the status window lists, gathered now.</summary>
    internal List<WheelCheck> Checks()
    {
        bool? connected = _settings.JoystickId >= 0 && _settings.JoystickButton > 0
            ? Joystick.Read(_settings.JoystickId).Connected
            : null;

        var shipped = Path.Combine(AppContext.BaseDirectory, "dcs", "Scripts", "Hooks", WheelChecks.HookFile);
        var environment = new WheelEnvironment(
            KeyboardHookActive: _hook != IntPtr.Zero,
            JoystickConnected: connected,
            Hooks: WheelChecks.FindHooks(Native.SavedGamesFolder(), shipped),
            DcsRunning: DcsRunning(),
            State: WheelState.Load(WheelState.FilePath, DateTime.UtcNow),
            UnsentPicks: UnsentPicks());

        return WheelChecks.Build(_settings, environment);
    }

    internal void ShowStatus(bool firstStart = false)
    {
        if (_status is { IsDisposed: false })
        {
            if (_status.WindowState == FormWindowState.Minimized) _status.WindowState = FormWindowState.Normal;
            _status.Activate();
            return;
        }

        _status = new WheelStatusWindow(this, firstStart);
        _status.FormClosed += (_, _) => _status = null;
        _status.Show();
        _status.Activate();
    }

    internal void ClearKey()
    {
        _settings.KeyCode = 0;
        _settings.KeyName = "";
        SaveAndTell("The wheel key is cleared - only the joystick button opens it.");
    }

    internal void ClearButton()
    {
        _settings.JoystickId = -1;
        _settings.JoystickButton = 0;
        SaveAndTell("The joystick button is cleared.");
    }

    internal void SetUseHat(bool useHat)
    {
        if (_settings.UseHat == useHat) return;
        _settings.UseHat = useHat;
        _settings.Save(_settingsPath);
    }

    internal void OpenSettingsFile() => OpenInShell(_settingsPath);

    /// <summary>
    /// The wheel over the screen the status window is on - or the main one - without DCS, and with
    /// nothing sent: to learn the hat directions and the keys on the ground. Esc closes it.
    /// </summary>
    internal void TryWheel()
    {
        CloseWheel();
        _trying = true;
        _level = _top;
        _inSubWheel = false;
        var area = _status is { IsDisposed: false }
            ? Screen.FromControl(_status).Bounds
            : Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        _wheel.Open(area, _settings.Size, _settings, _top, WheelState.Load(WheelState.FilePath, DateTime.UtcNow));
        _wheel.ShowStatus("Try it - nothing is sent. Esc closes.");
    }

    /// <summary>
    /// Asks which reset, then does it: the keys, button, hat, size and last call - or that and
    /// the callsign, marker and radii too. The old file stays as wheel.json.bak.
    /// </summary>
    internal void AskReset(IWin32Window? owner)
    {
        var keys = new TaskDialogCommandLinkButton("Keys, button and size",
            "Scroll Lock, no joystick button, the hat on, the normal size, no last call. The callsign the wheel talks to stays.");
        var everything = new TaskDialogCommandLinkButton("Everything",
            $"Also the callsign (now {_settings.Callsign}), the marker and the threat circle's radii.");
        var page = new TaskDialogPage
        {
            Caption = Title,
            Heading = "Reset the radio wheel?",
            Text = "The settings as they are now are kept as wheel.json.bak next to wheel.json.",
            Icon = TaskDialogIcon.Warning,
            Buttons = { keys, everything, TaskDialogButton.Cancel },
        };

        var picked = owner != null ? TaskDialog.ShowDialog(owner, page) : TaskDialog.ShowDialog(page);
        if (picked == keys) Reset(everything: false);
        else if (picked == everything) Reset(everything: true);
    }

    internal void Reset(bool everything)
    {
        StopLearningQuietly();
        CloseWheel();

        string? backupProblem = null;
        try { WheelSettings.Backup(_settingsPath); }
        catch (Exception ex) { backupProblem = ex.Message; }

        _settings.Reset(everything);
        _top = RadioWheel.Build(_settings);
        _level = _top;
        _buttonKnown = false;   // the new button's state is read before it counts

        var message = everything ? "Everything is back to the defaults." : $"Back to the defaults: {_settings.DescribeBinding()} opens the wheel.";
        SaveAndTell(backupProblem == null ? message : $"{message} (No backup: {backupProblem})");
    }

    /// <summary>Picks still in the outbox after the warning time - the client hook never took them.</summary>
    internal int UnsentPicks()
    {
        try
        {
            if (!Directory.Exists(RadioWheel.OutboxFolder)) return 0;
            return Directory.EnumerateFiles(RadioWheel.OutboxFolder)
                .Count(f => DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > PickUpWarning);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>
    /// Deletes picks the client hook never took. Left there, an old "picture" would go out the next
    /// time DCS joins a mission - long after anyone wanted it.
    /// </summary>
    internal void DiscardUnsent()
    {
        try
        {
            if (!Directory.Exists(RadioWheel.OutboxFolder)) return;
            foreach (var file in Directory.EnumerateFiles(RadioWheel.OutboxFolder)) File.Delete(file);
            _pending.Clear();
        }
        catch (Exception ex)
        {
            Balloon("Could not discard them", ex.Message);
        }
    }

    private void SaveAndTell(string message)
    {
        var error = _settings.Save(_settingsPath);
        UpdateBindingText();
        Balloon("Radio wheel", error == null ? message : $"{message} Could not save it: {error}");
    }

    private static bool DcsRunning()
    {
        var processes = Process.GetProcessesByName("DCS");
        foreach (var process in processes) process.Dispose();
        return processes.Length > 0;
    }

    // ---- keyboard ------------------------------------------------------------------------------

    private IntPtr OnKeyboard(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var vk = Marshal.ReadInt32(lParam);
            var message = wParam.ToInt32();
            var down = message is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN;
            var up = message is Native.WM_KEYUP or Native.WM_SYSKEYUP;

            if (vk == _settings.KeyCode && vk != 0) _keyHeld = down || (!up && _keyHeld);

            // Swallowed on the way down, so swallowed on the way up too - DCS must not see half a press.
            if (down && OnKeyDown(vk))
            {
                _swallowed.Add(vk);
                return (IntPtr)1;
            }

            if (up && _swallowed.Remove(vk)) return (IntPtr)1;
        }

        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    /// <summary>True when the key was for the wheel and DCS must not see it.</summary>
    private bool OnKeyDown(int vk)
    {
        if (_learning)
        {
            if (vk == 0x1B) { StopLearning("Nothing changed."); return true; }   // Esc
            if (_learnTarget == LearnTarget.Button) return false;                   // typing while a button is learnt
            LearnKey(vk);
            return true;
        }

        if (vk == _settings.KeyCode && vk != 0)
        {
            if (_swallowed.Contains(vk)) return true;               // held down: auto-repeat
            if (!_wheel.Visible && !DcsInFront()) return false;     // typing in another program
            OpenOrConfirm();
            return true;
        }

        if (!_wheel.Visible) return false;

        if (vk is >= 0x31 and <= 0x39) { Take(vk - 0x31); return true; }    // 1-9 on the top row
        if (vk is >= 0x61 and <= 0x69) { Take(vk - 0x61); return true; }    // numpad 1-9
        if (vk == 0x0D)                                                     // Enter: the highlight, or the last call again
        {
            if (_wheel.Highlighted is { } marked) Take(marked);
            else Repeat();
            return true;
        }
        if (vk is 0x30 or 0x60) { Repeat(); return true; }                  // 0, top row or numpad
        if (vk is 0xBB or 0x6B) { ChangeSize(+1); return true; }            // + (main keyboard or numpad)
        if (vk is 0xBD or 0x6D) { ChangeSize(-1); return true; }            // -
        if (vk == 0x08) { Back(); return true; }                            // Backspace
        if (vk == 0x1B) { CloseWheel(); return true; }                      // Esc
        if (vk == 0x25) { Step(-1); return true; }                          // left arrow
        if (vk == 0x27) { Step(+1); return true; }                          // right arrow

        return false;
    }

    // ---- the wheel -----------------------------------------------------------------------------

    private void OpenOrConfirm()
    {
        if (!_wheel.Visible)
        {
            _closeAt = DateTime.MaxValue;
            _level = _top;
            _inSubWheel = false;

            // Read at every opening, not kept: the client hook rewrites it whenever the server's
            // answer changes, and deletes it between missions.
            _wheel.Open(DcsArea(), _settings.Size, _settings, _top, WheelState.Load(WheelState.FilePath, DateTime.UtcNow));
            return;
        }

        if (_wheel.Highlighted is { } marked) Take(marked);
        else Back();
    }

    /// <summary>Back to the top from a sub-wheel; at the top, closes.</summary>
    private void Back()
    {
        if (_closeAt != DateTime.MaxValue) return;

        if (_inSubWheel)
        {
            _level = _top;
            _inSubWheel = false;
            _wheel.ShowLevel(_top, null);
        }
        else
        {
            CloseWheel();
        }
    }

    private void Step(int direction)
    {
        var count = _level.Count;
        var next = _wheel.Highlighted is { } current ? (current + direction + count) % count : 0;
        _wheel.Highlight(next);
    }

    /// <summary>Takes a slice: opens its sub-wheel, or sends it.</summary>
    private void Take(int slice)
    {
        if (slice < 0 || slice >= _level.Count) return;
        if (_closeAt != DateTime.MaxValue) return;   // already sent, the wheel is on its way out

        var item = _level[slice];

        // Greyed out: the server would not answer it, or there is no circle to cancel. Said in the
        // hub instead of sent - a request typed into a chat nobody reads is a request lost.
        if (!_wheel.Serves(item))
        {
            _wheel.Highlight(slice);
            return;
        }

        if (item.OpensSubWheel)
        {
            _level = item.Children!;
            _inSubWheel = true;
            _hatWasCentred = false;   // the hat still held from the top level must not pick here at once
            _wheel.ShowLevel(_level, item.Label);
            return;
        }

        var what = _inSubWheel ? $"{_wheel.Title} {item.Label}" : item.Label;
        _wheel.Highlight(slice);
        Send(item, what);
    }

    /// <summary>Enter or 0 with nothing highlighted: the last call again, if there is one the server still answers.</summary>
    private void Repeat()
    {
        if (_closeAt != DateTime.MaxValue) return;

        var last = _settings.LastCall;
        if (last == null)
        {
            _wheel.ShowStatus("Nothing sent yet");
            return;
        }

        if (!_wheel.Serves(last))
        {
            _wheel.ShowStatus($"{last.Label}: not answered here");
            return;
        }

        Send(last, last.Label);
    }

    /// <summary>Puts the line into the outbox, says so in the hub, and remembers it for Enter.</summary>
    private void Send(WheelItem item, string what)
    {
        if (_trying)
        {
            _wheel.ShowStatus($"Would send: {what}");
            _closeAt = DateTime.UtcNow.AddMilliseconds(1500);
            return;
        }

        try
        {
            var path = RadioWheel.Write(RadioWheel.OutboxFolder, RadioWheel.ChatLine(_settings, item));
            _pending.Add((path, what, DateTime.UtcNow));
            _wheel.ShowStatus($"Sent: {what}");
            _closeAt = DateTime.UtcNow.AddMilliseconds(700);

            _settings.Remember(item, what);
            _settings.Save(_settingsPath);   // small file; a failure only costs the repeat after a restart
        }
        catch (Exception ex)
        {
            CloseWheel();
            Balloon("Could not send", ex.Message);
        }
    }

    /// <summary>+ or - in the open wheel: a step bigger or smaller, kept for next time.</summary>
    private void ChangeSize(int direction)
    {
        var size = WheelSettings.StepSize(_settings.Size, direction);
        if (Math.Abs(size - _settings.Size) < 0.001) return;

        _settings.Size = size;
        _wheel.ResizeWheel(DcsArea(), size);
        _settings.Save(_settingsPath);
    }

    private void CloseWheel()
    {
        _closeAt = DateTime.MaxValue;
        _trying = false;
        _wheel.CloseWheel();
    }

    // ---- every 30 ms ---------------------------------------------------------------------------

    private void OnTick()
    {
        // The wheel started a second time: it says so by this signal, and the status window opens here.
        if (_showSignal != null && _showSignal.WaitOne(0)) ShowStatus();

        if (_status is { IsDisposed: false, Visible: true }) _status.Tick();

        if (_learning)
        {
            LearnFromJoysticks();
            return;
        }

        if (_wheel.Visible && DateTime.UtcNow >= _closeAt) CloseWheel();

        // Alt-Tab with the wheel open: it goes, rather than floating over the desktop. Not while
        // trying it out - then DCS is not meant to be in front.
        if (_wheel.Visible && !_trying && !DcsInFront()) CloseWheel();

        PollJoystick();
        CheckPickedUp();
    }

    private void PollJoystick()
    {
        if (_settings.JoystickId < 0) return;

        // A failed reading - the device is not ready yet right after a mission start, or was just
        // unplugged - says nothing about the button: the last good reading stands, so a switch that
        // is on does not look like a fresh press the moment the device answers again.
        var state = Joystick.Read(_settings.JoystickId);
        if (!state.Connected) return;

        var down = Joystick.IsDown(state.Buttons, _settings.JoystickButton);
        if (!_buttonKnown)
        {
            _buttonKnown = true;
            _buttonWasDown = down;
            return;
        }

        if (down && !_buttonWasDown && (_wheel.Visible || DcsInFront())) OpenOrConfirm();
        _buttonWasDown = down;

        // A released hat keeps the highlight, so the slice can be confirmed with the button.
        // After a sub-wheel opens, the hat has to come back to the centre once before it picks
        // there: the thumb that pointed at "Threat circle" is still pointing when the radii appear.
        var hatSlice = RadioWheel.SliceForHat(state.Pov, _level.Count);
        if (hatSlice == null) _hatWasCentred = true;

        if (_wheel.Visible && _settings.UseHat && _closeAt == DateTime.MaxValue && _hatWasCentred &&
            hatSlice is { } slice && slice != _wheel.Highlighted)
            _wheel.Highlight(slice);
    }

    /// <summary>
    /// The client hook deletes a pick as soon as DCS sends it. One still lying there after a few
    /// seconds was not sent - and the player should hear that from the wheel, not wait for an
    /// answer that is not coming.
    /// </summary>
    private void CheckPickedUp()
    {
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var (path, label, written) = _pending[i];

            if (!File.Exists(path))
            {
                _pending.RemoveAt(i);
            }
            else if (DateTime.UtcNow - written > PickUpWarning)
            {
                _pending.RemoveAt(i);
                Balloon($"\"{label}\" was not sent",
                    "DCS has to be in a multiplayer mission, connected to a server as a client, " +
                    "with Darkstar-Wheel.lua in Saved Games\\DCS\\Scripts\\Hooks.");
            }
        }
    }

    // ---- learning the key or button ------------------------------------------------------------

    internal void StartLearning(LearnTarget target)
    {
        CloseWheel();
        _learning = true;
        _learnTarget = target;
        _learnUntil = DateTime.UtcNow.AddSeconds(15);

        for (var id = 0; id < Joystick.MaxDevices; id++)
        {
            var state = Joystick.Read(id);
            _learnBaseline[id] = state.Connected ? state.Buttons : 0;
        }

        // The status window says it itself, in place; the balloon is for learning from the tray menu.
        if (_status is not { IsDisposed: false, Visible: true })
            Balloon("Learning", target switch
            {
                LearnTarget.Key => "Press the key that should open the wheel. Esc cancels.",
                LearnTarget.Button => "Press the joystick button that should open the wheel. Esc cancels.",
                _ => "Press the key or the joystick button that should open the wheel. Esc cancels.",
            });
    }

    private void LearnKey(int vk)
    {
        _settings.KeyCode = vk;
        _settings.KeyName = ((Keys)vk).ToString();
        StopLearning($"The wheel key is now {_settings.KeyName}.");
    }

    private void LearnFromJoysticks()
    {
        if (DateTime.UtcNow > _learnUntil)
        {
            StopLearning("Nothing was pressed - nothing changed.");
            return;
        }

        if (_learnTarget == LearnTarget.Key) return;

        for (var id = 0; id < Joystick.MaxDevices; id++)
        {
            var state = Joystick.Read(id);
            if (!state.Connected) continue;

            // Only a button that went down since learning started: one already held when the menu
            // was clicked, or a switch that is simply on, must not be taken for the answer.
            var pressed = state.Buttons & ~_learnBaseline[id];
            _learnBaseline[id] &= state.Buttons;

            var button = Joystick.FirstButton(pressed);
            if (button == 0) continue;

            _settings.JoystickId = id;
            _settings.JoystickButton = button;
            _buttonWasDown = true;   // the press that was just learnt must not open the wheel too
            _buttonKnown = true;
            StopLearning($"The wheel button is now button {button} on joystick {id + 1}.");
            return;
        }
    }

    private void StopLearning(string message)
    {
        _learning = false;
        SaveAndTell(message);
    }

    private void StopLearningQuietly() => _learning = false;

    // ---- helpers -------------------------------------------------------------------------------

    private void UpdateBindingText()
    {
        _bindingItem.Text = $"Opens with: {_settings.DescribeBinding()} · talks to {_settings.Callsign}";
    }

    private bool DcsInFront()
    {
        var window = Native.GetForegroundWindow();
        if (window == IntPtr.Zero) return false;

        Native.GetWindowThreadProcessId(window, out var pid);
        if (pid == _lastPid) return _lastPidWasDcs;

        bool isDcs;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            isDcs = process.ProcessName.Equals("DCS", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            isDcs = false;
        }

        _lastPid = pid;
        _lastPidWasDcs = isDcs;
        return isDcs;
    }

    /// <summary>The DCS window when it is in front, otherwise the main screen.</summary>
    private Rectangle DcsArea()
    {
        var window = Native.GetForegroundWindow();
        if (window != IntPtr.Zero && DcsInFront() && Native.GetWindowRect(window, out var r) &&
            r.Right > r.Left && r.Bottom > r.Top)
            return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);

        return Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
    }

    private void Balloon(string title, string text)
    {
        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = text;
        _tray.ShowBalloonTip(4000);
    }

    private void OpenInShell(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                Balloon("Not found", path);
                return;
            }

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            Balloon("Could not open it", ex.Message);
        }
    }

    protected override void ExitThreadCore()
    {
        _tick.Stop();
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }

        _status?.Close();
        _wheel.Close();
        _tray.Visible = false;
        _tray.Dispose();
        base.ExitThreadCore();
    }
}

/// <summary>What learning listens for: the key, the joystick button, or whichever comes first (the tray menu).</summary>
internal enum LearnTarget
{
    Any,
    Key,
    Button,
}
