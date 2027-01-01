using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using static Duo.LauncherPalette;

namespace Duo;

internal static class LauncherPalette
{
    internal static readonly Color Ink = Color.FromArgb(245, 245, 245);
    internal static readonly Color Muted = Color.FromArgb(194, 194, 196);
    internal static readonly Color Gold = Color.FromArgb(232, 188, 125);
    internal static readonly Color Line = Color.FromArgb(76, 80, 85);
    internal static readonly Color Surface = Color.FromArgb(31, 34, 39);
    internal static readonly Color Well = Color.FromArgb(22, 24, 29);
    internal static readonly Color Ready = Color.FromArgb(129, 210, 124);
    internal static readonly Color Error = Color.FromArgb(255, 156, 142);

    internal static GraphicsPath Rounded(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        path.AddRoundedRectangle(bounds, new SizeF(diameter, diameter));
        return path;
    }
}

internal enum Glyph { None, Play, Terminal, Copy, Folder, Chevron, Minimize, Maximize, Restore, Close }

internal sealed class LauncherButton : Button
{
    private bool hovered;
    private Glyph icon;

    internal LauncherButton(string text, Glyph icon = Glyph.None, Color? background = null)
    {
        this.icon = icon;
        Text = text;
        UseMnemonic = false;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = background ?? Well;
        ForeColor = Ink;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw, true);
    }

    internal bool SetGlyph(Glyph value)
    {
        if (icon == value) return false;
        icon = value;
        Invalidate();
        return true;
    }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width <= 1 || Height <= 1) return;
        var graphics = e.Graphics;
        using var background = new SolidBrush(BackColor);
        graphics.FillRectangle(background, ClientRectangle);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var scale = DeviceDpi / 96f;
        var primary = icon == Glyph.Play;
        var hasPlate = primary || icon is Glyph.None or Glyph.Terminal or Glyph.Copy or Glyph.Folder;
        var pressed = Capture && hovered && MouseButtons == MouseButtons.Left;
        if (hasPlate)
        {
            var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using var plate = Rounded(bounds, (primary ? 10 : 7) * scale);
            var (top, bottom, border) = PlateColors(primary, pressed, hovered && Enabled, Enabled);
            using var fill = new LinearGradientBrush(bounds, top, bottom, LinearGradientMode.Vertical);
            using var outline = new Pen(border);
            graphics.FillPath(fill, plate);
            graphics.DrawPath(outline, plate);
        }
        else if (hovered)
        {
            using var fill = new SolidBrush(icon == Glyph.Close ? Color.FromArgb(171, 42, 48) :
                Color.FromArgb(54, 57, 62));
            graphics.FillRectangle(fill, ClientRectangle);
        }

        var color = Enabled ? Ink : Muted;
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix |
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
        var textWidth = Text.Length == 0 ? 0 : TextRenderer.MeasureText(graphics, Text, Font, Size.Empty, flags).Width;
        var glyphWidth = icon == Glyph.None ? 0 : (primary ? 23 : icon == Glyph.Folder ? 21 : 18) * scale;
        var gap = textWidth > 0 && glyphWidth > 0 ? (primary ? 22 : 12) * scale : 0;
        var start = (Width - textWidth - glyphWidth - gap) / 2;
        if (glyphWidth > 0) PaintGlyph(graphics, color, start, Height / 2f, glyphWidth, scale);
        if (textWidth > 0)
        {
            var textLeft = (int)Math.Round(start + glyphWidth + gap);
            TextRenderer.DrawText(graphics, Text, Font, new Rectangle(textLeft, 0, textWidth + 2, Height),
                color, flags);
        }
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -(int)(4 * scale),
                -(int)(4 * scale)), Ink, BackColor);
    }

    private static (Color Top, Color Bottom, Color Border) PlateColors(bool primary, bool pressed,
        bool hovered, bool enabled)
    {
        if (primary)
        {
            var top = !enabled ? 0x507E58 : pressed ? 0x477450 : hovered ? 0x639A6E : 0x598F63;
            var bottom = !enabled ? 0x496E50 : pressed ? 0x426B4A : hovered ? 0x588C62 : 0x4F8158;
            return (Rgb(top), Rgb(bottom), Rgb(enabled ? 0x75A97E : 0x608367));
        }
        return (Rgb(pressed ? 0x222529 : hovered ? 0x373B41 : 0x2B2E32),
            Rgb(hovered && !pressed ? 0x303439 : 0x26292D), Rgb(0x585C61));
    }

    private static Color Rgb(int rgb) => Color.FromArgb(unchecked((int)0xff000000) | rgb);

    private void PaintGlyph(Graphics g, Color color, float left, float middle, float size, float scale)
    {
        var center = left + size / 2;
        var state = g.Save();
        g.TranslateTransform(center, middle);
        g.ScaleTransform(scale, scale);
        using var pen = new Pen(color, 1.8f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        switch (icon)
        {
            case Glyph.Play:
                using (var fill = new SolidBrush(color))
                using (var path = new GraphicsPath())
                {
                    path.AddPolygon([new PointF(-10, -10), new PointF(10, 0), new PointF(-10, 10)]);
                    g.FillPath(fill, path);
                    g.DrawPath(pen, path);
                }
                break;
            case Glyph.Terminal:
                g.DrawLines(pen, [new PointF(-9, -6), new PointF(-1, 0), new PointF(-9, 6)]);
                g.DrawLine(pen, 2, 6, 10, 6);
                break;
            case Glyph.Copy:
                g.DrawLines(pen, [new PointF(-5, -6), new PointF(-8, -6), new PointF(-8, 9),
                    new PointF(4, 9), new PointF(4, 6)]);
                g.DrawPolygon(pen, [new PointF(-4, -10), new PointF(3, -10), new PointF(8, -5),
                    new PointF(8, 5), new PointF(-4, 5)]);
                g.DrawLines(pen, [new PointF(3, -10), new PointF(3, -5), new PointF(8, -5)]);
                break;
            case Glyph.Folder:
                g.DrawPolygon(pen, [new PointF(-10, -8), new PointF(-4, -8), new PointF(-1, -5),
                    new PointF(9, -5), new PointF(10, -4), new PointF(10, 7),
                    new PointF(9, 8), new PointF(-10, 8)]);
                break;
            case Glyph.Chevron:
                g.DrawLines(pen, [new PointF(-7, 4), new PointF(0, -3), new PointF(7, 4)]);
                break;
            case Glyph.Minimize:
                g.DrawLine(pen, -7, 0, 7, 0);
                break;
            case Glyph.Maximize:
                g.DrawRectangle(pen, -7, -7, 14, 14);
                break;
            case Glyph.Restore:
                g.DrawRectangle(pen, -7, -4, 11, 11);
                g.DrawLines(pen, [new PointF(-4, -5), new PointF(-4, -7), new PointF(7, -7),
                    new PointF(7, 4), new PointF(5, 4)]);
                break;
            case Glyph.Close:
                g.DrawLine(pen, -7, -7, 7, 7);
                g.DrawLine(pen, -7, 7, 7, -7);
                break;
        }
        g.Restore(state);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); Invalidate(); }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); Invalidate(); }
}

internal sealed class DownloadRail : Control
{
    private int percent = -1;

    internal DownloadRail()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw, true);
        BackColor = Well;
        AccessibleRole = AccessibleRole.ProgressBar;
        AccessibleName = "Прогресс загрузки";
        TabStop = false;
    }

    internal void UpdateProgress(double? value)
    {
        var progress = value is double ratio ? (int)(ratio * 100) : -1;
        if (progress == percent) return;
        percent = progress;
        AccessibleDescription = percent >= 0 ? $"{percent}%" : "";
        Invalidate();
        if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Width < 1 || Height < 1) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var rail = new SolidBrush(Color.FromArgb(58, 63, 66));
        using var track = Rounded(ClientRectangle, Height / 2f);
        e.Graphics.FillPath(rail, track);
        if (percent <= 0) return;
        using var ink = new SolidBrush(Ready);
        using var fill = Rounded(new RectangleF(0, 0, Width * percent / 100f, Height), Height / 2f);
        e.Graphics.FillPath(ink, fill);
    }
}

internal class DarkTextBox : RichTextBox
{
    internal DarkTextBox()
    {
        ReadOnly = true;
        WordWrap = true;
        DetectUrls = false;
        ScrollBars = RichTextBoxScrollBars.Vertical;
        BorderStyle = BorderStyle.None;
        ForeColor = Ink;
        BackColor = Well;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetWindowTheme(Handle, "DarkMode_Explorer", null);
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(nint hwnd, string app, string? id);
}

internal sealed class LogView : DarkTextBox
{
    internal void Append(LogLine[] lines)
    {
        if (lines.Length == 0) return;
        const int WmSetRedraw = 0x000B, EmGetScrollPos = 0x04DD, EmSetScrollPos = 0x04DE;
        var selectionStart = SelectionStart;
        var selectionLength = SelectionLength;
        var atEnd = selectionLength == 0 &&
            (TextLength == 0 || GetPositionFromCharIndex(TextLength - 1).Y < ClientSize.Height);
        var scroll = new Point();
        SendMessage(Handle, EmGetScrollPos, 0, ref scroll);

        SendMessage(Handle, WmSetRedraw, 0, 0);
        try
        {
            foreach (var line in lines)
            {
                Select(TextLength, 0);
                SelectionColor = line.Level switch
                {
                    LogLevel.Error => Error,
                    LogLevel.Warning => Gold,
                    _ => Ready
                };
                var tag = line.Level switch
                {
                    LogLevel.Error => "ERROR",
                    LogLevel.Warning => "WARN",
                    LogLevel.Success => "OK",
                    _ => "INFO"
                };
                SelectedText = $"[{tag}]";
                Select(TextLength, 0);
                SelectionColor = Ink;
                SelectedText = $" {line.Time:HH:mm:ss}  {line.Text}{Environment.NewLine}";
            }

            var removed = 0;
            if (TextLength > 300_000) // The session file retains the full log.
            {
                removed = Math.Max(0, GetFirstCharIndexFromLine(GetLineFromCharIndex(TextLength - 240_000) + 1));
                if (removed > 0)
                {
                    Select(0, removed);
                    SelectedText = "";
                }
            }

            if (atEnd) ScrollToEnd();
            else
            {
                var start = Math.Max(0, selectionStart - removed);
                var end = Math.Max(0, selectionStart + selectionLength - removed);
                Select(start, end - start);
                if (removed == 0) SendMessage(Handle, EmSetScrollPos, 0, ref scroll);
            }
        }
        finally
        {
            SendMessage(Handle, WmSetRedraw, 1, 0);
            Invalidate();
        }
    }

    internal void ScrollToEnd()
    {
        Select(TextLength, 0);
        ScrollToCaret();
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, int message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, int message, nint wParam, ref Point point);
}
