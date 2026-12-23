using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Darkstar;

/// <summary>
/// The player's settings for the radio wheel (<c>Darkstar.Wheel.exe</c>), kept in
/// <c>%LOCALAPPDATA%\Darkstar\wheel.json</c> on the PLAYER's PC. Nothing here concerns the server:
/// the wheel only types a line into the DCS chat, and the server decides what to do with it.
/// </summary>
public sealed class WheelSettings
{
    /// <summary>Which of the bot's callsigns the wheel addresses. The server answers on the radio
    /// that serves the call, so one callsign covers tower calls and AWACS calls alike.</summary>
    public string Callsign { get; set; } = "Overlord";

    /// <summary>What the line starts with. The server hook accepts "»", "&gt;&gt;" and "@".</summary>
    public string Marker { get; set; } = "»";

    /// <summary>The key that opens and closes the wheel, as a Windows virtual-key code. 0 = no key.
    /// The default is Scroll Lock (0x91), which DCS does not use.</summary>
    public int KeyCode { get; set; } = 0x91;

    /// <summary>The key's name, for the tray menu and the wheel. Written when the key is learnt.</summary>
    public string KeyName { get; set; } = "Scroll Lock";

    /// <summary>Which joystick the button and hat belong to (0-15, as Windows numbers them). -1 = none.</summary>
    public int JoystickId { get; set; } = -1;

    /// <summary>The joystick button that opens the wheel and confirms a slice, counted from 1. 0 = none.</summary>
    public int JoystickButton { get; set; }

    /// <summary>Whether the first hat of that joystick picks a slice while the wheel is open.</summary>
    public bool UseHat { get; set; } = true;

    /// <summary>The wheel's diameter as a share of the DCS window's height. + and - change it in the open wheel.</summary>
    public double Size { get; set; } = 0.5;

    /// <summary>The smallest and largest <see cref="Size"/>, and how much one press of + or - changes it.</summary>
    public const double MinSize = 0.25, MaxSize = 0.95, SizeStep = 0.05;

    /// <summary>
    /// The last call sent, so Enter (or 0) sends it again with nothing highlighted - the call a pilot
    /// repeats most is the one they just made. Kept across restarts; empty until the first pick.
    /// </summary>
    public string LastLabel { get; set; } = "";

    /// <summary>What <see cref="LastLabel"/> typed after "Overlord:".</summary>
    public string LastChatText { get; set; } = "";

    /// <summary>What the pilot voice reads back for it, for the preview in the hub.</summary>
    public string LastSpoken { get; set; } = "";

    /// <summary>The last call as a slice, or null when there has not been one yet.</summary>
    public WheelItem? LastCall => string.IsNullOrWhiteSpace(LastChatText)
        ? null
        : new WheelItem(string.IsNullOrWhiteSpace(LastLabel) ? LastChatText : LastLabel, LastGroup, WheelIcon.None,
            LastChatText, string.IsNullOrWhiteSpace(LastSpoken) ? LastChatText.ToLowerInvariant() : LastSpoken);

    /// <summary>Which job the last call belonged to - for its colour, and for whether the server still answers it.</summary>
    public WheelGroup LastGroup { get; set; } = WheelGroup.Tactical;

    /// <summary>Remembers a call as the one Enter repeats.</summary>
    public void Remember(WheelItem item, string label)
    {
        if (item.ChatText == null) return;
        LastLabel = label;
        LastChatText = item.ChatText;
        LastSpoken = item.Spoken ?? "";
        LastGroup = item.Group;
    }

    /// <summary>
    /// Back to the defaults for everything a player sets by using the wheel: the key, the joystick
    /// and its button, the hat, the size, the last call. What the wheel talks to stays - the
    /// callsign, the marker and the threat circle's radii are usually set once, for a server -
    /// unless <paramref name="everything"/> is set.
    /// </summary>
    public void Reset(bool everything)
    {
        var defaults = new WheelSettings();
        KeyCode = defaults.KeyCode;
        KeyName = defaults.KeyName;
        JoystickId = defaults.JoystickId;
        JoystickButton = defaults.JoystickButton;
        UseHat = defaults.UseHat;
        Size = defaults.Size;
        LastLabel = defaults.LastLabel;
        LastChatText = defaults.LastChatText;
        LastSpoken = defaults.LastSpoken;
        LastGroup = defaults.LastGroup;

        if (!everything) return;
        Callsign = defaults.Callsign;
        Marker = defaults.Marker;
        ThreatCircleRadii = defaults.ThreatCircleRadii.ToList();
    }

    /// <summary>
    /// Copies the settings file to <c>wheel.json.bak</c> before a reset, so a reset by mistake is
    /// one rename away from undone. The backup path, or null when there was no file to keep.
    /// </summary>
    public static string? Backup(string path)
    {
        if (!File.Exists(path)) return null;
        var backup = path + ".bak";
        File.Copy(path, backup, overwrite: true);
        return backup;
    }

    /// <summary>What opens the wheel, in words: "Scroll Lock or button 5 on joystick 2".</summary>
    public string DescribeBinding()
    {
        var key = KeyCode != 0 ? (string.IsNullOrWhiteSpace(KeyName) ? $"key {KeyCode}" : KeyName) : "";
        var button = JoystickId >= 0 && JoystickButton > 0 ? $"button {JoystickButton} on joystick {JoystickId + 1}" : "";
        return (key, button) switch
        {
            ("", "") => "No key or button",
            (_, "") => key,
            ("", _) => button,
            _ => $"{key} or {button}",
        };
    }

    /// <summary>One press of + (direction 1) or - (direction -1), kept between <see cref="MinSize"/> and <see cref="MaxSize"/>.</summary>
    public static double StepSize(double size, int direction) =>
        Math.Round(Math.Clamp(size + Math.Sign(direction) * SizeStep, MinSize, MaxSize), 2);

    /// <summary>
    /// The radii the threat circle's sub-wheel offers, in nautical miles. At most six, so that
    /// together with "Off" every one of them still has a hat direction of its own.
    /// </summary>
    public List<int> ThreatCircleRadii { get; set; } = new() { 20, 30, 40, 60, 80 };

    /// <summary>The radii offered when the file names none that can be used.</summary>
    internal static readonly int[] DefaultRadii = { 20, 30, 40, 60, 80 };

    /// <summary>Where the settings live on this PC.</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Darkstar", "wheel.json");

    // Case-insensitive on reading: the file is meant to be edited by hand, and "callsign" is what
    // somebody types.
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>
    /// Reads the settings. A missing file gives the defaults; a broken one gives the defaults too,
    /// and <paramref name="problem"/> says why - the wheel must still open, a player in a cockpit
    /// cannot fix a JSON file.
    /// </summary>
    public static WheelSettings Load(string path, out string? problem)
    {
        problem = null;
        if (!File.Exists(path)) return new WheelSettings();

        try
        {
            var loaded = JsonSerializer.Deserialize<WheelSettings>(File.ReadAllText(path), Json);
            if (loaded == null)
            {
                problem = $"{path} is empty - using the defaults.";
                return new WheelSettings();
            }

            loaded.Normalise();
            return loaded;
        }
        catch (Exception ex)
        {
            problem = $"{path} could not be read ({ex.Message}) - using the defaults.";
            return new WheelSettings();
        }
    }

    /// <summary>Writes the settings. Null on success, otherwise what went wrong.</summary>
    public string? Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    /// <summary>Repairs values a hand edit can break, instead of failing on them later.</summary>
    internal void Normalise()
    {
        Callsign = string.IsNullOrWhiteSpace(Callsign) ? "Overlord" : Callsign.Trim();
        Marker = string.IsNullOrWhiteSpace(Marker) ? "»" : Marker.Trim();
        KeyName ??= "";
        if (JoystickId is < -1 or > 15) JoystickId = -1;
        if (JoystickButton is < 0 or > 32) JoystickButton = 0;
        Size = double.IsFinite(Size) ? Math.Clamp(Size, MinSize, MaxSize) : 0.5;
        LastLabel = (LastLabel ?? "").Trim();
        LastChatText = (LastChatText ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        LastSpoken = (LastSpoken ?? "").Trim();
        if (!Enum.IsDefined(LastGroup)) LastGroup = WheelGroup.Tactical;

        // 1-150: the bot clamps to its own maximum anyway, but a 0 or a 4000 is a typing mistake.
        var radii = (ThreatCircleRadii ?? new List<int>())
            .Where(r => r is >= 1 and <= 150)
            .Distinct()
            .OrderBy(r => r)
            .Take(6)
            .ToList();
        ThreatCircleRadii = radii.Count > 0 ? radii : DefaultRadii.ToList();
    }
}

/// <summary>Which job a slice belongs to - the wheel colours its slices and its rim by it.</summary>
public enum WheelGroup
{
    Tactical,
    Airfield,
    Radio,
}

/// <summary>The little picture on a slice. Drawn by the window from lines and circles, no image files.</summary>
public enum WheelIcon
{
    None,
    Crosshair,
    Shield,
    Radar,
    Pin,
    ThreatCircle,
    Tower,
    Runway,
    Windsock,
    Turn,
    Radio,
    Off,
    Taxi,
    Parking,
    Repeat,
    Target,
    Route,
}

/// <summary>One slice of the wheel: a request, or a door to a sub-wheel.</summary>
/// <param name="Label">What the slice says: "Picture", "40 NM", "Airfield".</param>
/// <param name="Group">Which job it belongs to, for its colour.</param>
/// <param name="Icon">Its picture; <see cref="WheelIcon.None"/> shows the label large instead.</param>
/// <param name="ChatText">What follows "Overlord:" in the chat. Null for a door to a sub-wheel.</param>
/// <param name="Spoken">What the pilot voice reads back on the frequency, for the preview in the hub.</param>
/// <param name="Children">The sub-wheel this slice opens, if it is a door.</param>
/// <param name="NeedsGroundTargets">
/// A ground-target call: tactical, but switched on separately on the server (<c>DcsTargetEnabled</c>,
/// off by default), so it has a state of its own in <see cref="WheelState"/>.
/// </param>
public sealed record WheelItem(
    string Label,
    WheelGroup Group,
    WheelIcon Icon,
    string? ChatText = null,
    string? Spoken = null,
    IReadOnlyList<WheelItem>? Children = null,
    bool NeedsGroundTargets = false)
{
    /// <summary>Whether picking this slice opens another wheel instead of sending.</summary>
    public bool OpensSubWheel => Children is { Count: > 0 };
}

/// <summary>
/// What the radio wheel offers and what it types, kept apart from the window that draws it so it
/// can be tested without one.
///
/// The wheel is the fourth way into <see cref="CallCatalog"/>, after the radio, the F10 menu and
/// the chat: it puts a line like <c>» Overlord: Picture</c> into a folder, the client hook
/// <c>dcs\Scripts\Hooks\Darkstar-Wheel.lua</c> sends it as chat, and from there it is a chat
/// request like any other (<see cref="ChatBridge"/>).
///
/// Seven slices at the top, so that every one has a direction on an eight-way hat: the three
/// air-picture calls, then position (alpha check and the ground targets), the threat circle and
/// the airfield calls as three sub-wheels, and the radio check. A sub-wheel never has more than
/// seven slices either, for the same reason.
/// </summary>
public static class RadioWheel
{
    /// <summary>The most slices one wheel may have and still give each a hat direction.</summary>
    public const int MaxSlices = 7;

    /// <summary>What the threat circle's "Off" slice types - also how <see cref="WheelState"/> recognises it.</summary>
    public const string CancelCircleText = "Cancel threat circle";

    /// <summary>
    /// The top level, clockwise from the top. Always the same slices in the same places - a wheel
    /// is used by direction, without looking, and a slice that moves depending on the situation is
    /// one the thumb misses.
    /// </summary>
    public static IReadOnlyList<WheelItem> Build(WheelSettings settings)
    {
        WheelItem Call(string id, WheelGroup group, WheelIcon icon, bool groundTargets = false)
        {
            var call = CallCatalog.ById(id)
                       ?? throw new InvalidOperationException($"The call catalogue has no \"{id}\".");
            return new WheelItem(call.MenuLabel, group, icon, call.MenuLabel, call.EchoPhrase, NeedsGroundTargets: groundTargets);
        }

        var radii = (settings.ThreatCircleRadii is { Count: > 0 } configured ? configured : WheelSettings.DefaultRadii.ToList())
            .Take(MaxSlices - 1)
            .Select(r => new WheelItem(
                $"{r} NM", WheelGroup.Tactical, WheelIcon.None,
                $"Threat circle {r}", $"threat circle {r} miles"))
            .Append(new WheelItem("Off", WheelGroup.Tactical, WheelIcon.Off, CancelCircleText, "cancel threat circle"))
            .ToList();

        var airfield = new List<WheelItem>
        {
            Call("runway_in_use", WheelGroup.Airfield, WheelIcon.Runway),
            Call("atis", WheelGroup.Airfield, WheelIcon.Windsock),
            Call("divert", WheelGroup.Airfield, WheelIcon.Turn),
            Call("request_taxi", WheelGroup.Airfield, WheelIcon.Taxi),
            Call("taxi_to_parking", WheelGroup.Airfield, WheelIcon.Parking),
            Call("say_again_taxi", WheelGroup.Airfield, WheelIcon.Repeat),
        };

        // Where am I, and what is down there: the alpha check went one level down when the ground
        // targets arrived, because the top was full. The air-picture calls stay on top - they are
        // the ones made with the least time to spare.
        var position = new List<WheelItem>
        {
            Call("alpha_check", WheelGroup.Tactical, WheelIcon.Pin),
            Call("target_near_me", WheelGroup.Tactical, WheelIcon.Target, groundTargets: true),
            Call("target_on_route", WheelGroup.Tactical, WheelIcon.Route, groundTargets: true),
        };

        return new List<WheelItem>
        {
            Call("bogey_dope", WheelGroup.Tactical, WheelIcon.Crosshair),
            Call("threat_check", WheelGroup.Tactical, WheelIcon.Shield),
            Call("picture", WheelGroup.Tactical, WheelIcon.Radar),
            new("Position", WheelGroup.Tactical, WheelIcon.Pin, Children: position),
            new("Threat circle", WheelGroup.Tactical, WheelIcon.ThreatCircle, Children: radii),
            new("Airfield", WheelGroup.Airfield, WheelIcon.Tower, Children: airfield),
            Call("radio_check", WheelGroup.Radio, WheelIcon.Radio),
        };
    }

    /// <summary>The line typed into the chat: <c>» Overlord: Picture</c>.</summary>
    public static string ChatLine(WheelSettings settings, WheelItem item) =>
        $"{settings.Marker} {settings.Callsign}: {item.ChatText}";

    /// <summary>
    /// Which slice a hat direction points at, for a wheel of <paramref name="count"/> slices with the
    /// first at the top. <paramref name="pov"/> is what Windows reports for a hat: hundredths of a
    /// degree clockwise from forward, or 65535 when it is centred. Null when centred.
    /// </summary>
    public static int? SliceForHat(int pov, int count)
    {
        if (count <= 0 || pov < 0 || pov >= 36000) return null;

        var degrees = pov / 100.0;
        var width = 360.0 / count;
        return (int)Math.Round(degrees / width, MidpointRounding.AwayFromZero) % count;
    }

    /// <summary>
    /// The folder the wheel writes to and the client hook reads: <c>%TEMP%\Darkstar-Wheel\Out</c>.
    /// Both run as the same Windows user on the player's PC, so the temp folder is the one place
    /// both find without being told where DCS keeps its Saved Games.
    /// </summary>
    public static string OutboxFolder => Path.Combine(Path.GetTempPath(), "Darkstar-Wheel", "Out");

    private static int _written;

    /// <summary>
    /// Puts one line into the outbox and returns the file's path. Written as .tmp and renamed, so
    /// the hook never reads half a line; named by time and a counter, so it sends in order.
    /// </summary>
    public static string Write(string folder, string line)
    {
        Directory.CreateDirectory(folder);

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var counter = Interlocked.Increment(ref _written) % 100000;
        var name = $"{stamp}-{counter:00000}";

        var temp = Path.Combine(folder, name + ".tmp");
        var path = Path.Combine(folder, name + ".txt");

        var oneLine = line.Replace('\r', ' ').Replace('\n', ' ').Trim();
        File.WriteAllText(temp, oneLine + "\n", new UTF8Encoding(false));
        File.Move(temp, path);
        return path;
    }
}

/// <summary>
/// What the server told this player's wheel: which kinds of request the bot answers, and whether
/// the player has a threat circle running. The wheel greys out what does not apply - greys, not
/// hides, because a wheel is used by direction and a slice that moves is one the thumb misses.
///
/// How it gets here, since the wheel only ever writes into the chat:
/// <list type="number">
/// <item>Darkstar writes <c>wheel.txt</c> into its chat-bridge folder (<see cref="ChatBridge.WheelStateContent"/>).</item>
/// <item>The server hook sends each player who has used the wheel one chat line, only to them and only
/// when it changes: <c>» Overlord wheel: tactical on, airfield off, threat circle off, ground targets off</c>.</item>
/// <item>The client hook writes what follows "wheel:" into <c>%TEMP%\Darkstar-Wheel\State.txt</c>,
/// and deletes it when a mission starts or ends, so a server's answer never outlives its mission.</item>
/// </list>
/// Without the file - a first wheel use, an older hook - nothing is greyed, as before.
/// </summary>
/// <param name="GroundTargets">Whether the server answers ground-target calls (<c>DcsTargetEnabled</c>).</param>
/// <param name="Online">False when the server hook says Darkstar is not running there.</param>
public sealed record WheelState(bool Tactical, bool Airfield, bool ThreatCircle, bool GroundTargets = false, bool Online = true)
{
    /// <summary>Where the client hook leaves the state for the wheel.</summary>
    public static string FilePath => Path.Combine(Path.GetTempPath(), "Darkstar-Wheel", "State.txt");

    /// <summary>
    /// How long a state counts. The client hook deletes it at every mission start and end; this is
    /// for the case it could not - DCS killed, the PC asleep in the middle of a mission.
    /// </summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(6);

    /// <summary>What the server writes after "wheel:" for this state.</summary>
    public string Describe() => Online
        ? $"tactical {OnOff(Tactical)}, airfield {OnOff(Airfield)}, threat circle {OnOff(ThreatCircle)}, ground targets {OnOff(GroundTargets)}"
        : "offline";

    private static string OnOff(bool value) => value ? "on" : "off";

    /// <summary>
    /// Reads what follows "wheel:" - "tactical on, airfield off, threat circle on, ground targets off"
    /// or "offline". A part it does not know is ignored, a part that is missing counts as on: an
    /// older or newer server must never grey out something it did not explicitly switch off. Null
    /// for no state.
    ///
    /// Ground targets are the one exception: missing counts as off. A server that does not mention
    /// them is older than them and does not know the call, and the feature is off by default
    /// anyway - so a grey slice is the truth there, not an accident.
    /// </summary>
    public static WheelState? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().ToLowerInvariant();

        var marker = t.IndexOf("wheel:", StringComparison.Ordinal);
        if (marker >= 0) t = t[(marker + 6)..].Trim();
        if (t.Length == 0) return null;
        if (t.StartsWith("offline", StringComparison.Ordinal)) return new WheelState(true, true, true, true, Online: false);

        bool tactical = true, airfield = true, circle = false, targets = false;
        var known = false;
        foreach (var part in t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var off = part.EndsWith(" off", StringComparison.Ordinal);
            var on = part.EndsWith(" on", StringComparison.Ordinal);
            if (!on && !off) continue;

            if (part.StartsWith("tactical", StringComparison.Ordinal)) { tactical = on; known = true; }
            else if (part.StartsWith("airfield", StringComparison.Ordinal)) { airfield = on; known = true; }
            else if (part.StartsWith("threat circle", StringComparison.Ordinal)) { circle = on; known = true; }
            else if (part.StartsWith("ground targets", StringComparison.Ordinal)) { targets = on; known = true; }
        }

        return known ? new WheelState(tactical, airfield, circle, targets) : null;
    }

    /// <summary>The state the client hook left, or null when there is none, or it is too old to trust.</summary>
    public static WheelState? Load(string path, DateTime nowUtc)
    {
        try
        {
            if (!File.Exists(path)) return null;
            if (nowUtc - File.GetLastWriteTimeUtc(path) > MaxAge) return null;
            return Parse(File.ReadAllText(path));
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether a slice does anything right now. Unknown state, or a bot that is not running: every
    /// slice - greying out everything would only hide the wheel's own message that nobody answers.
    /// "Off" in the threat-circle wheel needs a circle; a ground target needs the tactical calls and
    /// the ground targets switched on; a sub-wheel needs one slice that does.
    /// </summary>
    public static bool Serves(WheelState? state, WheelItem item)
    {
        if (state == null || !state.Online) return true;
        if (item.OpensSubWheel) return item.Children!.Any(c => Serves(state, c));
        if (string.Equals(item.ChatText, RadioWheel.CancelCircleText, StringComparison.OrdinalIgnoreCase)) return state.ThreatCircle;
        if (item.NeedsGroundTargets) return state.Tactical && state.GroundTargets;

        return item.Group switch
        {
            WheelGroup.Tactical => state.Tactical,
            WheelGroup.Airfield => state.Airfield,
            _ => true,
        };
    }

    /// <summary>Why a slice is greyed out, in two or three words for under its label.</summary>
    public static string WhyNot(WheelState? state, WheelItem item) =>
        string.Equals(item.ChatText, RadioWheel.CancelCircleText, StringComparison.OrdinalIgnoreCase) && state is { Tactical: true }
            ? "none running"
            : "not on this server";
}
