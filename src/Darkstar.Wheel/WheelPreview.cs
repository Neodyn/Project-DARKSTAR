using System.Drawing.Imaging;

namespace Darkstar.Wheel;

/// <summary>
/// The wheel as a picture, without DCS: <c>Darkstar.Wheel.exe --wheel-png wheel.png</c>.
///
/// Three panels side by side, drawn by the same <see cref="WheelPainter"/> as the real wheel: the
/// top level with nothing highlighted (the last call waiting for Enter), the top level with a slice
/// highlighted on a server without airfield replies, and the threat-circle wheel with no circle
/// running. For the manual, for a bug report, and for checking a change to the look without
/// starting a mission.
///
/// An optional third argument is the server's answer in the hook's words, e.g.
/// <c>"tactical on, airfield off, threat circle off"</c> - it then applies to all three panels.
/// </summary>
internal static class WheelPreview
{
    private const int Panel = 560;

    public static int Save(string path, string? stateText)
    {
        var settings = new WheelSettings();
        var top = RadioWheel.Build(settings);
        var picture = top.First(i => i.ChatText == "Picture");
        settings.Remember(picture, picture.Label);

        var circle = top.First(i => i.OpensSubWheel && i.Icon == WheelIcon.ThreatCircle);
        var forced = WheelState.Parse(stateText);

        var panels = new (WheelPicture Picture, string Caption)[]
        {
            (new WheelPicture(top, settings.Callsign, settings.Marker, State: forced, Repeat: settings.LastCall),
                "Opened - Enter sends the last call again"),
            (new WheelPicture(top, settings.Callsign, settings.Marker, Highlighted: 2,
                    State: forced ?? new WheelState(Tactical: true, Airfield: false, ThreatCircle: false), Repeat: settings.LastCall),
                "Picture highlighted - this server answers no airfield calls"),
            (new WheelPicture(circle.Children!, settings.Callsign, settings.Marker, Title: circle.Label, Highlighted: 2,
                    State: forced ?? new WheelState(Tactical: true, Airfield: true, ThreatCircle: false), Repeat: settings.LastCall),
                "Threat circle - no circle running, so Off is grey"),
        };

        using var sheet = new Bitmap(Panel * panels.Length, Panel + 40, PixelFormat.Format32bppArgb);
        sheet.SetResolution(96, 96);
        using var painter = new WheelPainter();
        using var g = Graphics.FromImage(sheet);

        // A dull cockpit-grey backdrop, so the wheel's transparency reads as it does over DCS.
        g.Clear(Color.FromArgb(58, 66, 72));
        using var captionFont = new Font(WheelPainter.Family, 15f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var captionInk = new SolidBrush(Color.FromArgb(220, 228, 232));
        using var centred = new StringFormat { Alignment = StringAlignment.Center };

        for (var i = 0; i < panels.Length; i++)
        {
            using (var panel = new Bitmap(Panel, Panel, PixelFormat.Format32bppArgb))
            {
                panel.SetResolution(96, 96);
                using (var pg = Graphics.FromImage(panel))
                {
                    pg.Clear(Color.Transparent);
                    painter.Draw(pg, Panel, panels[i].Picture);
                }
                g.DrawImage(panel, i * Panel, 0, Panel, Panel);
            }

            g.DrawString(panels[i].Caption, captionFont, captionInk, new RectangleF(i * Panel, Panel + 8, Panel, 28), centred);
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        sheet.Save(path, ImageFormat.Png);
        return 0;
    }
}
