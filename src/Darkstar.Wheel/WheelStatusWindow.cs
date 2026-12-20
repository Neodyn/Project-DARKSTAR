namespace Darkstar.Wheel;

/// <summary>
/// The wheel's own window: which key and which joystick button open it - with a lamp that lights
/// while they are held, so a pilot can see the wheel notices them - buttons to learn or clear
/// either, the hat, and below that everything a pick needs to reach the server
/// (<see cref="WheelChecks"/>): the keyboard hook, the joystick, the hook in each DCS, an answer
/// from the server, picks that were not sent.
///
/// Opens by itself on the first start, as a small wizard (what opens the wheel, then try it); later
/// from the tray icon (double-click, or "Status and keys"), or by starting the wheel a second time.
/// "Try the wheel" opens it over this screen without DCS and without sending anything.
/// </summary>
internal sealed class WheelStatusWindow : Form
{
    private const int TextWidth = 520;

    private static readonly Color Lit = Color.FromArgb(60, 180, 75);
    private static readonly Color Unlit = Color.FromArgb(200, 200, 200);

    private readonly WheelApp _app;
    private readonly Label _intro;
    private readonly Label _key;
    private readonly Label _button;
    private readonly Label _learning;
    private readonly Panel _keyLamp;
    private readonly Panel _buttonLamp;
    private readonly Button _learnKey;
    private readonly Button _clearKey;
    private readonly Button _learnButton;
    private readonly Button _clearButton;
    private readonly Button _discard;
    private readonly CheckBox _hat;
    private readonly TableLayoutPanel _checks;

    private List<WheelCheck> _shown = new();
    private DateTime _nextChecks = DateTime.MinValue;
    private bool _syncing;

    public WheelStatusWindow(WheelApp app, bool firstStart)
    {
        _app = app;

        Text = "D.A.R.K.S.T.A.R. Radio Wheel";
        Font = new Font("Segoe UI", 9f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

        var page = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
        };
        Controls.Add(page);

        _intro = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(TextWidth, 0),
            Margin = new Padding(3, 0, 3, 10),
            Text = firstStart
                ? "First start. 1: check what opens the wheel - Scroll Lock unless you change it; a joystick button is optional. " +
                  "2: press it here and watch its lamp. 3: \"Try the wheel\" - it opens over this screen and sends nothing. " +
                  "4: the lines under Checks should be green before you fly."
                : $"The wheel types its picks into the DCS chat for {_app.Settings.Callsign}. Everything it needs is listed below.",
        };
        page.Controls.Add(_intro);

        // --- what opens it ---------------------------------------------------------------------
        var opens = Group("Opens the wheel");
        var grid = new TableLayoutPanel { ColumnCount = 5, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        _key = Value();
        _keyLamp = Lamp();
        _learnKey = Action("Learn key", (_, _) => _app.StartLearning(LearnTarget.Key));
        _clearKey = Action("No key", (_, _) => _app.ClearKey());
        grid.Controls.Add(Caption("Key"), 0, 0);
        grid.Controls.Add(_key, 1, 0);
        grid.Controls.Add(_keyLamp, 2, 0);
        grid.Controls.Add(_learnKey, 3, 0);
        grid.Controls.Add(_clearKey, 4, 0);

        _button = Value();
        _buttonLamp = Lamp();
        _learnButton = Action("Learn button", (_, _) => _app.StartLearning(LearnTarget.Button));
        _clearButton = Action("No button", (_, _) => _app.ClearButton());
        grid.Controls.Add(Caption("Joystick"), 0, 1);
        grid.Controls.Add(_button, 1, 1);
        grid.Controls.Add(_buttonLamp, 2, 1);
        grid.Controls.Add(_learnButton, 3, 1);
        grid.Controls.Add(_clearButton, 4, 1);

        _hat = new CheckBox { Text = "The hat on that joystick picks a slice", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
        _hat.CheckedChanged += (_, _) => { if (!_syncing) _app.SetUseHat(_hat.Checked); };
        grid.Controls.Add(_hat, 0, 2);
        grid.SetColumnSpan(_hat, 5);

        _learning = new Label
        {
            AutoSize = true,
            MaximumSize = new Size(TextWidth, 0),
            ForeColor = Color.FromArgb(0, 102, 204),
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(3, 6, 3, 3),
            Visible = false,
        };
        grid.Controls.Add(_learning, 0, 3);
        grid.SetColumnSpan(_learning, 5);
        opens.Controls.Add(grid);
        page.Controls.Add(opens);

        // --- checks ----------------------------------------------------------------------------
        var checks = Group("Checks");
        _checks = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        checks.Controls.Add(_checks);
        page.Controls.Add(checks);

        // --- actions ---------------------------------------------------------------------------
        var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 8, 0, 0) };
        actions.Controls.Add(Action("Try the wheel", (_, _) => _app.TryWheel()));
        actions.Controls.Add(Action("Reset...", (_, _) => _app.AskReset(this)));
        actions.Controls.Add(Action("Open the settings file", (_, _) => _app.OpenSettingsFile()));
        _discard = Action("Discard unsent picks", (_, _) => { _app.DiscardUnsent(); _nextChecks = DateTime.MinValue; });
        _discard.Visible = false;
        actions.Controls.Add(_discard);
        var close = Action("Close", (_, _) => Close());
        actions.Controls.Add(close);
        CancelButton = close;
        page.Controls.Add(actions);

        Tick();
    }

    /// <summary>Called by the wheel every 30 ms while the window is open: the lamps live, the checks every two seconds.</summary>
    public void Tick()
    {
        var settings = _app.Settings;
        var hasKey = settings.KeyCode != 0;
        var hasButton = settings.JoystickId >= 0 && settings.JoystickButton > 0;

        Set(_key, hasKey ? settings.KeyName : "none");
        Set(_button, hasButton ? $"button {settings.JoystickButton} on joystick {settings.JoystickId + 1}" : "none");

        Light(_keyLamp, hasKey && _app.KeyHeld);
        Light(_buttonLamp, hasButton && Joystick.IsDown(Joystick.Read(settings.JoystickId).Buttons, settings.JoystickButton));

        var learning = _app.Learning;
        _learnKey.Enabled = !learning;
        _learnButton.Enabled = !learning;
        _clearKey.Enabled = !learning && hasKey;
        _clearButton.Enabled = !learning && hasButton;

        _learning.Visible = learning;
        if (learning)
            Set(_learning, (_app.LearningTarget == LearnTarget.Button
                ? "Press the joystick button that should open the wheel"
                : "Press the key that should open the wheel") + $" ... {_app.LearnSecondsLeft} s, Esc cancels.");

        _syncing = true;
        _hat.Checked = settings.UseHat;
        _hat.Enabled = hasButton;
        _syncing = false;

        if (DateTime.UtcNow >= _nextChecks)
        {
            _nextChecks = DateTime.UtcNow.AddSeconds(2);
            ShowChecks(_app.Checks());
        }
    }

    /// <summary>Rebuilt only when something changed - a list redrawn every two seconds flickers.</summary>
    private void ShowChecks(List<WheelCheck> checks)
    {
        _discard.Visible = checks.Any(c => c.Title.EndsWith("not sent", StringComparison.Ordinal));
        if (checks.SequenceEqual(_shown)) return;
        _shown = checks;

        SuspendLayout();
        _checks.SuspendLayout();
        foreach (Control old in _checks.Controls.Cast<Control>().ToList()) old.Dispose();
        _checks.Controls.Clear();
        _checks.RowStyles.Clear();

        var row = 0;
        foreach (var check in checks)
        {
            var symbol = new Label
            {
                Text = WheelChecks.Symbol(check.Level),
                AutoSize = true,
                Font = new Font(Font.FontFamily, 10.5f, FontStyle.Bold),
                ForeColor = check.Level switch
                {
                    WheelCheckLevel.Ok => Color.FromArgb(40, 140, 60),
                    WheelCheckLevel.Warning => Color.FromArgb(200, 120, 0),
                    WheelCheckLevel.Problem => Color.FromArgb(200, 40, 40),
                    _ => Color.Gray,
                },
                Margin = new Padding(3, 4, 6, 0),
            };
            var title = new Label { Text = check.Title, AutoSize = true, MaximumSize = new Size(TextWidth - 30, 0), Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 5, 3, 0) };
            var detail = new Label { Text = check.Detail, AutoSize = true, MaximumSize = new Size(TextWidth - 30, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 0, 3, 4) };

            _checks.Controls.Add(symbol, 0, row);
            _checks.SetRowSpan(symbol, 2);
            _checks.Controls.Add(title, 1, row);
            _checks.Controls.Add(detail, 1, row + 1);
            row += 2;
        }

        _checks.ResumeLayout(true);
        ResumeLayout(true);
    }

    // ---- small parts --------------------------------------------------------------------------

    private static GroupBox Group(string title) => new()
    {
        Text = title,
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(TextWidth + 20, 0),
        Padding = new Padding(8, 6, 8, 8),
        Margin = new Padding(3, 3, 3, 8),
    };

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new Padding(3, 8, 12, 3) };

    private Label Value() => new() { AutoSize = true, MinimumSize = new Size(220, 0), Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 8, 6, 3) };

    private static Panel Lamp()
    {
        var lamp = new Panel { Size = new Size(14, 14), BackColor = Unlit, Margin = new Padding(3, 9, 10, 3) };
        using var round = new System.Drawing.Drawing2D.GraphicsPath();
        round.AddEllipse(0, 0, 14, 14);
        lamp.Region = new Region(round);
        return lamp;
    }

    private static Button Action(string text, EventHandler onClick)
    {
        var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 1, 6, 1) };
        button.Click += onClick;
        return button;
    }

    private static void Set(Label label, string text)
    {
        if (label.Text != text) label.Text = text;
    }

    private static void Light(Panel lamp, bool on)
    {
        var colour = on ? Lit : Unlit;
        if (lamp.BackColor != colour) lamp.BackColor = colour;
    }
}
