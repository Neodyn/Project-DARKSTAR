using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace Darkstar.Wheel;

/// <summary>Everything one picture of the wheel shows. The window and the PNG preview both draw from it.</summary>
/// <param name="Items">The slices, clockwise from the top.</param>
/// <param name="Title">The sub-wheel's title, or null at the top - the hub then shows the callsign.</param>
/// <param name="Highlighted">The slice the hat or the arrow keys point at.</param>
/// <param name="Status">A line in the hub until the wheel closes: "Sent: Picture".</param>
/// <param name="State">What the server answers; null when it has not said. See <see cref="WheelState"/>.</param>
/// <param name="Repeat">The call Enter sends again with nothing highlighted, or null.</param>
internal sealed record WheelPicture(
    IReadOnlyList<WheelItem> Items,
    string Callsign,
    string Marker,
    string? Title = null,
    int? Highlighted = null,
    string? Status = null,
    WheelState? State = null,
    WheelItem? Repeat = null);

/// <summary>
/// Draws the wheel. The look: compact, a picture and a short word per slice, the slices coloured by
/// job (tactical amber, airfield blue, radio grey) with a rim that groups them, and the hub showing
/// what a highlighted slice will send before it is sent. A slice the server does not answer is
/// greyed out in place - never moved, because the wheel is used by direction.
///
/// Labels shrink until they fit their slice (at most two lines), so a longer word in a future
/// slice cannot spill over its neighbour. The typeface is Bahnschrift, the DIN-style face Windows
/// ships since Windows 10, narrow and made for signage; Segoe UI where it is missing.
///
/// Fonts are made once per wheel size and kept, and fitted labels are kept per text: the wheel is
/// redrawn on every hat movement, and making a dozen GDI+ fonts each time is the slow part.
/// </summary>
internal sealed class WheelPainter : IDisposable
{
    internal static readonly Color Tactical = Color.FromArgb(242, 169, 59);   // amber
    internal static readonly Color Airfield = Color.FromArgb(78, 155, 224);   // blue, darker than the amber
    internal static readonly Color Radio = Color.FromArgb(184, 196, 202);     // grey
    internal static readonly Color Segment = Color.FromArgb(16, 22, 26);
    internal static readonly Color Hub = Color.FromArgb(10, 13, 16);
    internal static readonly Color Ink = Color.FromArgb(231, 237, 239);
    internal static readonly Color Dim = Color.FromArgb(140, 160, 168);
    internal static readonly Color Dark = Color.FromArgb(10, 13, 16);

    /// <summary>The typeface: Bahnschrift, or Segoe UI on a Windows without it.</summary>
    internal static readonly string Family = PickFamily();

    private static string PickFamily()
    {
        try
        {
            using var installed = new InstalledFontCollection();
            return installed.Families.Any(f => f.Name.Equals("Bahnschrift", StringComparison.OrdinalIgnoreCase))
                ? "Bahnschrift"
                : "Segoe UI";
        }
        catch (Exception)
        {
            return "Segoe UI";
        }
    }

    private int _fontsFor = -1;
    private Font? _label, _big, _badge, _hub, _line, _small, _keycap;
    private readonly Dictionary<(string Text, float Standard), Font> _fitted = new();

    private readonly StringFormat _centred = new() { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

    private static Color ColourOf(WheelGroup group) => group switch
    {
        WheelGroup.Airfield => Airfield,
        WheelGroup.Radio => Radio,
        _ => Tactical,
    };

    // Dark ink on amber and grey, white on the blue: each passes 4.5:1 on its own fill.
    private static Color InkOn(WheelGroup group) => group == WheelGroup.Airfield ? Color.White : Dark;

    private void EnsureFonts(int size)
    {
        if (_fontsFor == size) return;
        DisposeFonts();

        Font Make(float px, FontStyle style) => new(Family, px, style, GraphicsUnit.Pixel);
        _label = Make(size / 40f, FontStyle.Bold);
        _big = Make(size / 22f, FontStyle.Bold);
        _badge = Make(size / 44f, FontStyle.Bold);
        _hub = Make(size / 28f, FontStyle.Bold);
        _line = Make(size / 42f, FontStyle.Bold);
        _small = Make(size / 56f, FontStyle.Regular);
        _keycap = Make(size / 60f, FontStyle.Bold);
        _fontsFor = size;
    }

    /// <summary>
    /// The font a label is drawn in: the standard one, or as much smaller as it takes to fit
    /// <paramref name="box"/> in at most two lines - never below 70 % of the standard, which is
    /// where it stops being readable at a glance. Kept per text until the wheel changes size.
    /// </summary>
    private Font Fitted(Graphics g, string text, Font standard, SizeF box)
    {
        if (_fitted.TryGetValue((text, standard.Size), out var known)) return known;

        var px = standard.Size;
        var floor = px * 0.7f;
        Font font = new(Family, px, standard.Style, GraphicsUnit.Pixel);

        while (px > floor)
        {
            var needed = g.MeasureString(text, font, (int)box.Width, _centred);
            var lines = needed.Height / font.GetHeight(g);
            if (needed.Width <= box.Width && needed.Height <= box.Height && lines <= 2.05f) break;

            px -= Math.Max(0.5f, px * 0.06f);
            font.Dispose();
            font = new Font(Family, px, standard.Style, GraphicsUnit.Pixel);
        }

        _fitted[(text, standard.Size)] = font;
        return font;
    }

    private static PointF Polar(float centre, float radius, double degrees) => new(
        centre + radius * (float)Math.Cos(degrees * Math.PI / 180),
        centre + radius * (float)Math.Sin(degrees * Math.PI / 180));

    /// <summary>A ring segment from <paramref name="from"/> to <paramref name="to"/> degrees, clockwise.</summary>
    private static GraphicsPath Band(float centre, float outer, float inner, float from, float to)
    {
        var path = new GraphicsPath();
        path.AddArc(centre - outer, centre - outer, 2 * outer, 2 * outer, from, to - from);
        path.AddArc(centre - inner, centre - inner, 2 * inner, 2 * inner, to, -(to - from));
        path.CloseFigure();
        return path;
    }

    /// <summary>
    /// Slices clockwise from the top - the same order the hat uses (<see cref="RadioWheel.SliceForHat"/>),
    /// so "up" on the hat is slice 1.
    /// </summary>
    public void Draw(Graphics g, int size, WheelPicture picture)
    {
        EnsureFonts(size);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        var items = picture.Items;
        var count = Math.Max(1, items.Count);
        float centre = size / 2f;
        float outer = size * 0.40f, inner = size * 0.18f;
        float rimOuter = size * 0.432f, rimInner = size * 0.418f;
        float badgeRadius = size * 0.468f, badgeSize = size * 0.026f;
        float iconRadius = (outer + inner) / 2;
        var sweep = 360f / count;

        var serves = items.Select(item => WheelState.Serves(picture.State, item)).ToArray();

        // The rim: one band per run of neighbouring slices of the same job.
        var runStart = 0;
        for (var i = 1; i <= items.Count; i++)
        {
            if (i < items.Count && items[i].Group == items[runStart].Group) continue;

            var from = runStart * sweep - 90 - sweep / 2 + 1.5f;
            var to = i * sweep - 90 - sweep / 2 - 1.5f;
            using (var rim = Band(centre, rimOuter, rimInner, from, to))
            using (var rimFill = new SolidBrush(Color.FromArgb(230, ColourOf(items[runStart].Group))))
                g.FillPath(rimFill, rim);
            runStart = i;
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var colour = ColourOf(item.Group);
            var marked = picture.Highlighted == i;
            var live = serves[i];
            var mid = i * sweep - 90;

            var fillColour = marked
                ? (live ? Color.FromArgb(235, colour) : Color.FromArgb(200, 70, 78, 82))
                : Color.FromArgb(live ? 225 : 150, Segment);
            var borderColour = marked && live ? colour : Color.FromArgb(live ? 90 : 45, 255, 255, 255);

            using (var path = Band(centre, outer, inner, mid - sweep / 2 + 0.8f, mid + sweep / 2 - 0.8f))
            using (var fill = new SolidBrush(fillColour))
            using (var border = new Pen(borderColour, marked ? 2f : 1.2f))
            {
                g.FillPath(fill, path);
                g.DrawPath(border, path);
            }

            var ink = !live ? Color.FromArgb(marked ? 200 : 110, Dim) : marked ? InkOn(item.Group) : Ink;
            var at = Polar(centre, iconRadius, mid);
            var width = iconRadius * (float)Math.Min(0.9, sweep * Math.PI / 180 * 0.95);

            using (var inkBrush = new SolidBrush(ink))
            {
                if (item.Icon == WheelIcon.None)
                {
                    // A distance: the number is the whole message, so it gets the room.
                    var box = new SizeF(width, size * 0.08f);
                    g.DrawString(item.Label, Fitted(g, item.Label, _big!, box), inkBrush,
                        new RectangleF(at.X - width / 2, at.Y - size * 0.04f, width, size * 0.08f), _centred);
                }
                else
                {
                    var iconSize = size * 0.06f;
                    using (var pen = new Pen(ink, Math.Max(1.6f, size / 400f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                        DrawIcon(g, item.Icon, new PointF(at.X, at.Y - size * 0.026f), iconSize, pen);

                    var label = item.OpensSubWheel ? item.Label.ToUpperInvariant() + " ▸" : item.Label.ToUpperInvariant();
                    var box = new SizeF(width, size * 0.056f);
                    g.DrawString(label, Fitted(g, label, _label!, box), inkBrush,
                        new RectangleF(at.X - width / 2, at.Y + size * 0.018f, width, box.Height), _centred);
                }

                // Why it is grey, under the label - so the slice explains itself without a manual.
                if (!live)
                    g.DrawString(WheelState.WhyNot(picture.State, item), _small!, inkBrush,
                        new RectangleF(at.X - width / 2, at.Y + size * 0.072f, width, size * 0.03f), _centred);
            }

            // The number on the rim, outside the slice, where the eye goes for "which key".
            var badge = Polar(centre, badgeRadius, mid);
            var badgeColour = live ? colour : Dim;
            using (var badgeFill = new SolidBrush(marked && live ? colour : Hub))
            using (var badgeEdge = new Pen(Color.FromArgb(live ? 255 : 120, badgeColour), 1.5f))
            using (var badgeInk = new SolidBrush(marked && live ? InkOn(item.Group) : Color.FromArgb(live ? 255 : 140, badgeColour)))
            {
                g.FillEllipse(badgeFill, badge.X - badgeSize, badge.Y - badgeSize, 2 * badgeSize, 2 * badgeSize);
                g.DrawEllipse(badgeEdge, badge.X - badgeSize, badge.Y - badgeSize, 2 * badgeSize, 2 * badgeSize);
                g.DrawString((i + 1).ToString(), _badge!, badgeInk,
                    new RectangleF(badge.X - badgeSize, badge.Y - badgeSize, 2 * badgeSize, 2 * badgeSize), _centred);
            }
        }

        DrawHub(g, centre, inner - 5, picture, serves);
    }

    /// <summary>
    /// The hub: who the wheel talks to, and - while a slice is highlighted - exactly what it is
    /// about to send and what the frequency will hear, so a pick is never a surprise. With nothing
    /// highlighted: the last call, which Enter sends again, or what the keys do.
    /// </summary>
    private void DrawHub(Graphics g, float centre, float radius, WheelPicture picture, bool[] serves)
    {
        using (var hub = new SolidBrush(Color.FromArgb(245, Hub)))
            g.FillEllipse(hub, centre - radius, centre - radius, 2 * radius, 2 * radius);
        using (var edge = new Pen(Color.FromArgb(90, 255, 255, 255), 1.2f))
            g.DrawEllipse(edge, centre - radius, centre - radius, 2 * radius, 2 * radius);

        using var white = new SolidBrush(Ink);
        using var grey = new SolidBrush(Dim);

        var width = radius * 1.7f;
        RectangleF Row(float offset, float height) =>
            new(centre - width / 2, centre + radius * offset, width, radius * height);

        var title = picture.Title?.ToUpperInvariant() ?? picture.Callsign.ToUpperInvariant();
        g.DrawString(title, Fitted(g, title, _hub!, new SizeF(width, radius * 0.42f)), white, Row(-0.72f, 0.42f), _centred);

        var items = picture.Items;
        var hint = HintFor(picture);

        if (picture.Status != null)
        {
            var marked = picture.Highlighted is { } s && s < items.Count ? items[s] : null;
            using var statusInk = new SolidBrush(marked != null && serves[picture.Highlighted!.Value] ? ColourOf(marked.Group) : Tactical);
            g.DrawString(picture.Status, _line!, statusInk, Row(-0.18f, 0.4f), _centred);
            return;
        }

        if (picture.Highlighted is { } index && index < items.Count)
        {
            var item = items[index];

            if (!serves[index])
            {
                g.DrawString(item.Label, _line!, grey, Row(-0.2f, 0.36f), _centred);
                g.DrawString(WheelState.WhyNot(picture.State, item) == "none running"
                        ? "no threat circle running" : "not answered on this server",
                    _small!, grey, Row(0.18f, 0.3f), _centred);
                return;
            }

            using var colour = new SolidBrush(ColourOf(item.Group));
            if (item.OpensSubWheel)
            {
                g.DrawString($"{item.Label} ▸", _line!, colour, Row(-0.18f, 0.36f), _centred);
                g.DrawString("press again to open", _small!, grey, Row(0.2f, 0.3f), _centred);
            }
            else
            {
                g.DrawString($"{picture.Marker} {picture.Callsign}: {item.ChatText}", _line!, colour, Row(-0.2f, 0.4f), _centred);
                g.DrawString($"Pilot: „{picture.Callsign}, …, {item.Spoken}.“", _small!, grey, Row(0.2f, 0.32f), _centred);
            }
            return;
        }

        if (picture.State is { Online: false })
        {
            using var amber = new SolidBrush(Tactical);
            g.DrawString("Darkstar is not running on this server", _small!, amber, Row(-0.22f, 0.36f), _centred);
            g.DrawString(hint, _small!, grey, Row(0.24f, 0.3f), _centred);
            return;
        }

        if (picture.Repeat is { } repeat && WheelState.Serves(picture.State, repeat))
        {
            // A keycap, then the call: "ENTER  again: Picture".
            var cap = "ENTER";
            var capSize = g.MeasureString(cap, _keycap!);
            var capBox = new RectangleF(centre - capSize.Width / 2 - 4, centre - radius * 0.24f, capSize.Width + 8, capSize.Height + 2);
            using (var capFill = new SolidBrush(ColourOf(repeat.Group)))
            using (var capPath = RoundRect(capBox, capBox.Height * 0.3f))
                g.FillPath(capFill, capPath);
            using (var capInk = new SolidBrush(InkOn(repeat.Group)))
                g.DrawString(cap, _keycap!, capInk, capBox, _centred);

            using var colour = new SolidBrush(ColourOf(repeat.Group));
            var again = $"again: {repeat.Label}";
            g.DrawString(again, Fitted(g, again, _line!, new SizeF(width, radius * 0.34f)), colour, Row(-0.04f, 0.34f), _centred);
            g.DrawString(hint, _small!, grey, Row(0.32f, 0.26f), _centred);
            return;
        }

        g.DrawString(hint, _small!, grey, Row(-0.05f, 0.3f), _centred);
    }

    /// <summary>What the keys do, at the bottom of the hub.</summary>
    internal static string HintFor(WheelPicture picture) => picture.Title == null
        ? $"1-{picture.Items.Count} · Enter · +/− size · Esc"
        : $"1-{picture.Items.Count} · ⌫ back · +/− · Esc";

    private static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>
    /// The slice pictures, drawn on a 24-unit grid around <paramref name="centre"/> - lines and
    /// circles only, so they stay sharp at any wheel size and need no image files.
    /// </summary>
    private static void DrawIcon(Graphics g, WheelIcon icon, PointF centre, float size, Pen pen)
    {
        var u = size / 24f;
        var ox = centre.X - 12 * u;
        var oy = centre.Y - 12 * u;

        PointF P(float x, float y) => new(ox + x * u, oy + y * u);
        void Line(float x1, float y1, float x2, float y2) => g.DrawLine(pen, P(x1, y1), P(x2, y2));
        void Circle(float cx, float cy, float r) => g.DrawEllipse(pen, ox + (cx - r) * u, oy + (cy - r) * u, 2 * r * u, 2 * r * u);
        void Arc(float cx, float cy, float r, float start, float sweep) =>
            g.DrawArc(pen, ox + (cx - r) * u, oy + (cy - r) * u, 2 * r * u, 2 * r * u, start, sweep);
        void Shape(params float[] xy)
        {
            var points = new PointF[xy.Length / 2];
            for (var k = 0; k < points.Length; k++) points[k] = P(xy[2 * k], xy[2 * k + 1]);
            g.DrawPolygon(pen, points);
        }

        switch (icon)
        {
            case WheelIcon.Crosshair:
                Circle(12, 12, 6);
                Line(12, 3, 12, 8); Line(12, 16, 12, 21); Line(3, 12, 8, 12); Line(16, 12, 21, 12);
                break;
            case WheelIcon.Shield:
                Shape(12, 3, 19, 6, 19, 11, 12, 21, 5, 11, 5, 6);
                Line(12, 8, 12, 13); Line(12, 16, 12, 16.5f);
                break;
            case WheelIcon.Radar:
                Circle(12, 12, 9); Circle(12, 12, 4); Line(12, 12, 18.5f, 5.5f);
                break;
            case WheelIcon.Pin:
                Arc(12, 10, 6, 150, 240);
                Line(6.8f, 13, 12, 21); Line(17.2f, 13, 12, 21);
                Circle(12, 10, 2);
                break;
            case WheelIcon.ThreatCircle:
                Circle(12, 12, 9); Circle(12, 12, 1.5f); Line(13.5f, 12, 21, 12);
                break;
            case WheelIcon.Tower:
                Shape(6, 4, 18, 4, 16, 9, 8, 9);
                Line(10, 9, 10, 21); Line(14, 9, 14, 21); Line(6, 21, 18, 21);
                break;
            case WheelIcon.Runway:
                Line(8, 3, 6, 21); Line(16, 3, 18, 21);
                Line(12, 5, 12, 8); Line(12, 11, 12, 14); Line(12, 17, 12, 20);
                break;
            case WheelIcon.Windsock:
                Line(5, 3, 5, 21);
                Shape(5, 5, 19, 8, 19, 12, 5, 15);
                break;
            case WheelIcon.Turn:
                Line(6, 20, 6, 12); Arc(10, 12, 4, 180, 90); Line(10, 8, 19, 8);
                Line(15, 4, 19, 8); Line(19, 8, 15, 12);
                break;
            case WheelIcon.Radio:
                Line(12, 13, 12, 20); Line(9, 20, 15, 20);
                Arc(12, 13, 4, 225, 90); Arc(12, 13, 7.5f, 225, 90); Circle(12, 13, 0.8f);
                break;
            case WheelIcon.Off:
                Circle(12, 12, 9); Line(5.6f, 5.6f, 18.4f, 18.4f);
                break;
            case WheelIcon.Taxi:
                // An aircraft from above: fuselage, swept wings, tailplane.
                Line(12, 3, 12, 21);
                Shape(12, 8, 21, 14, 21, 15.5f, 12, 12.5f, 3, 15.5f, 3, 14);
                Line(8.5f, 20, 15.5f, 20);
                break;
            case WheelIcon.Parking:
                Shape(5, 3, 19, 3, 19, 21, 5, 21);
                Line(10, 17, 10, 7); Line(10, 7, 12.5f, 7); Line(10, 12, 12.5f, 12);
                Arc(12.5f, 9.5f, 2.5f, 270, 180);
                break;
            case WheelIcon.Repeat:
                // A circle that comes round again, arrow at its end.
                Arc(12, 12, 7, 30, 300);
                Line(18.1f, 8.5f, 18.6f, 4.4f); Line(18.1f, 8.5f, 14.1f, 7.6f);
                break;
            case WheelIcon.Target:
                // A target on the ground: a diamond with its centre marked, on a ground line.
                Shape(12, 3, 19, 10, 12, 17, 5, 10);
                Circle(12, 10, 1.5f);
                Line(3, 21, 21, 21);
                break;
            case WheelIcon.Route:
                // A flight plan: three waypoints joined by legs.
                Circle(5, 18, 2); Circle(12, 7, 2); Circle(19, 15, 2);
                Line(6.1f, 16.3f, 10.9f, 8.7f); Line(13.6f, 8.2f, 17.4f, 13.8f);
                break;
        }
    }

    private void DisposeFonts()
    {
        foreach (var font in _fitted.Values) font.Dispose();
        _fitted.Clear();
        _label?.Dispose(); _big?.Dispose(); _badge?.Dispose(); _hub?.Dispose();
        _line?.Dispose(); _small?.Dispose(); _keycap?.Dispose();
        _label = _big = _badge = _hub = _line = _small = _keycap = null;
        _fontsFor = -1;
    }

    public void Dispose()
    {
        DisposeFonts();
        _centred.Dispose();
    }
}
