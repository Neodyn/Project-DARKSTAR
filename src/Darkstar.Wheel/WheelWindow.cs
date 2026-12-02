using System.Drawing.Imaging;

namespace Darkstar.Wheel;

/// <summary>
/// The wheel itself: a borderless window over DCS that never takes the focus and lets every click
/// through, drawn with per-pixel transparency. It shows; it does not listen - keys and buttons are
/// read by <see cref="WheelApp"/>, because DCS keeps the focus the whole time. What it shows is
/// drawn by <see cref="WheelPainter"/>, the same code the PNG preview uses.
///
/// DCS has to run windowed or borderless (the default) for anything to be drawn over it; an
/// exclusive full-screen DCS covers every other window, this one included.
/// </summary>
internal sealed class WheelWindow : Form
{
    private readonly WheelPainter _painter = new();

    // Kept between renders and replaced only when the wheel changes size: the wheel is redrawn on
    // every hat movement, and a new 32-bit bitmap each time is garbage for nothing.
    private Bitmap? _canvas;

    private IReadOnlyList<WheelItem> _items = Array.Empty<WheelItem>();
    private WheelSettings _settings = new();
    private WheelState? _state;
    private string? _title;
    private string? _status;

    public WheelWindow()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
    }

    /// <summary>The slice the hat or the arrow keys point at, or null for none.</summary>
    public int? Highlighted { get; private set; }

    /// <summary>The sub-wheel's title, or null at the top.</summary>
    public string? Title => _title;

    // Never activated, never hit-tested: DCS keeps the keyboard, the mouse and the focus.
    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW |
                          Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
            return cp;
        }
    }

    /// <summary>Shows the wheel centred in <paramref name="area"/>, with what the server last said it answers.</summary>
    public void Open(Rectangle area, double share, WheelSettings settings, IReadOnlyList<WheelItem> items, WheelState? state)
    {
        _settings = settings;
        _state = state;
        Place(area, share);
        if (!Visible) Show();
        ShowLevel(items, null);
    }

    /// <summary>The wheel at a new size, centred again - for + and - while it is open.</summary>
    public void ResizeWheel(Rectangle area, double share)
    {
        Place(area, share);
        Render();
    }

    private void Place(Rectangle area, double share)
    {
        var size = Math.Max(260, (int)(area.Height * share));
        Bounds = new Rectangle(area.X + (area.Width - size) / 2, area.Y + (area.Height - size) / 2, size, size);
    }

    /// <summary>Switches to a level of the wheel - the top, or a sub-wheel with its title in the hub.</summary>
    public void ShowLevel(IReadOnlyList<WheelItem> items, string? title)
    {
        _items = items;
        _title = title;
        _status = null;
        Highlighted = null;
        Render();
    }

    public void CloseWheel()
    {
        _status = null;
        Highlighted = null;
        Hide();
    }

    public void Highlight(int? slice)
    {
        var next = slice is >= 0 && slice < _items.Count ? slice : null;
        if (next == Highlighted) return;   // the hat reports the same direction 30 times a second
        Highlighted = next;
        Render();
    }

    /// <summary>A line in the hub, e.g. "Sent: Picture", shown until the wheel closes.</summary>
    public void ShowStatus(string status)
    {
        _status = status;
        Render();
    }

    /// <summary>Whether the server answers this slice - Take asks before sending.</summary>
    public bool Serves(WheelItem item) => WheelState.Serves(_state, item);

    /// <summary>What the server said, for Enter's repeat.</summary>
    public WheelState? State => _state;

    private WheelPicture Picture() => new(_items, _settings.Callsign, _settings.Marker, _title, Highlighted, _status,
        _state, _settings.LastCall);

    private void Render()
    {
        if (!Visible || Width <= 0) return;

        var size = Width;
        if (_canvas == null || _canvas.Width != size)
        {
            _canvas?.Dispose();
            _canvas = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            _canvas.SetResolution(96, 96);
        }

        using (var g = Graphics.FromImage(_canvas))
        {
            g.Clear(Color.Transparent);
            _painter.Draw(g, size, Picture());
        }

        var screenDc = Native.GetDC(IntPtr.Zero);
        var memoryDc = Native.CreateCompatibleDC(screenDc);
        var hBitmap = _canvas.GetHbitmap(Color.FromArgb(0));
        var previous = Native.SelectObject(memoryDc, hBitmap);

        try
        {
            var destination = new Native.POINT { X = Left, Y = Top };
            var extent = new Native.SIZE { CX = size, CY = size };
            var source = new Native.POINT();
            var blend = new Native.BLENDFUNCTION
            {
                BlendOp = 0,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = Native.AC_SRC_ALPHA,
            };

            Native.UpdateLayeredWindow(Handle, screenDc, ref destination, ref extent, memoryDc, ref source,
                0, ref blend, Native.ULW_ALPHA);
        }
        finally
        {
            Native.SelectObject(memoryDc, previous);
            Native.DeleteObject(hBitmap);
            Native.DeleteDC(memoryDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _painter.Dispose();
            _canvas?.Dispose();
        }
        base.Dispose(disposing);
    }
}
