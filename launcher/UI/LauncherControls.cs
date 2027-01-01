using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Duo;

internal static class LauncherPalette
{
    internal static readonly Color Ink = Color.FromArgb(245, 239, 226);
    internal static readonly Color Muted = Color.FromArgb(189, 189, 190);
    internal static readonly Color Gold = Color.FromArgb(227, 181, 111);
    internal static readonly Color Line = Color.FromArgb(61, 65, 70);
    internal static readonly Color Surface = Color.FromArgb(23, 28, 35);
    internal static readonly Color Well = Color.FromArgb(15, 19, 24);
    internal static readonly Color Ready = Color.FromArgb(154, 193, 148);
    internal static readonly Color Error = Color.FromArgb(255, 156, 142);

    internal static int Scale(int value, int dpi) => (int)Math.Round(value * dpi / 96d);
}

internal sealed class ScenePanel(Bitmap scene) : Panel
{
    private Bitmap? cover;

    protected override void OnPaintBackground(PaintEventArgs e) => DrawScene(e.Graphics, Point.Empty);

    internal void DrawScene(Graphics graphics, Point offset)
    {
        if (Width < 1 || Height < 1) return;
        if (cover?.Size != ClientSize)
        {
            cover?.Dispose();
            cover = new Bitmap(Width, Height);
            using var canvas = Graphics.FromImage(cover);
            canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var scale = Math.Max((double)Width / scene.Width, (double)Height / scene.Height);
            var width = (float)(scene.Width * scale);
            var height = (float)(scene.Height * scale);
            var target = new RectangleF((Width - width) / 2, (Height - height) * 0.43f, width, height);
            canvas.DrawImage(scene, target);

            using var shade = new LinearGradientBrush(ClientRectangle, Color.Black, Color.Black, 0f)
            {
                InterpolationColors = new ColorBlend
                {
                    Positions = [0, 0.34f, 0.64f, 1],
                    Colors = [Color.FromArgb(173, 9, 14, 20), Color.FromArgb(114, 9, 14, 20),
                        Color.FromArgb(10, 9, 14, 20), Color.FromArgb(85, 9, 14, 20)]
                }
            };
            canvas.FillRectangle(shade, ClientRectangle);
            using var lowerShade = new LinearGradientBrush(ClientRectangle,
                Color.FromArgb(0, 11, 16, 20), Color.FromArgb(105, 11, 16, 20), 90f);
            canvas.FillRectangle(lowerShade, ClientRectangle);
        }
        graphics.DrawImageUnscaled(cover, -offset.X, -offset.Y);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Invalidate(invalidateChildren: true);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) cover?.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class PlayButton : Button
{
    private readonly Bitmap plate;
    private bool pointerInside;
    private bool pressed;

    internal PlayButton(Bitmap plate)
    {
        this.plate = plate;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var origin = new Point();
        Control? current = this;
        while (current is not (null or ScenePanel))
        {
            origin.Offset(current.Location);
            current = current.Parent;
        }
        if (current is ScenePanel scene)
        {
            var state = e.Graphics.Save();
            e.Graphics.SetClip(ClientRectangle, CombineMode.Intersect);
            scene.DrawScene(e.Graphics, origin);
            e.Graphics.Restore(state);
        }
        var offset = pressed ? LauncherPalette.Scale(1, DeviceDpi) : 0;
        var width = Math.Min(Width, (int)Math.Round((Height - offset) * (double)plate.Width / plate.Height));
        var height = (int)Math.Round(width * (double)plate.Height / plate.Width);
        if (width <= 0 || height <= 0) return;
        var bounds = new Rectangle(0, (Height - height) / 2 + offset, width, height);
        var brightness = !Enabled ? 0.68f : pressed ? 0.84f : pointerInside || Focused ? 1.12f : 1f;
        using var colors = new ImageAttributes();
        colors.SetColorMatrix(new ColorMatrix
        {
            Matrix00 = brightness, Matrix11 = brightness, Matrix22 = brightness,
            Matrix33 = Enabled ? 1 : 0.69f
        });
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.DrawImage(plate, bounds, 0, 0, plate.Width, plate.Height, GraphicsUnit.Pixel, colors);
        e.Graphics.DrawShadowedText(Text, Font, bounds, Enabled ? LauncherPalette.Ink : LauncherPalette.Muted,
            StringAlignment.Center, DeviceDpi);
        if (Focused && ShowFocusCues)
        {
            var inset = LauncherPalette.Scale(8, DeviceDpi);
            var focus = Rectangle.Inflate(bounds, -inset, -inset);
            ControlPaint.DrawFocusRectangle(e.Graphics, focus, LauncherPalette.Ink, LauncherPalette.Well);
        }
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); pointerInside = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); pointerInside = false; pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); pressed = false; Invalidate(); }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode == Keys.Space) { pressed = true; Invalidate(); } }
    protected override void OnKeyUp(KeyEventArgs e) { base.OnKeyUp(e); if (e.KeyCode == Keys.Space) { pressed = false; Invalidate(); } }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); pressed = false; Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); pressed = false; Invalidate(); }
}

internal sealed class SceneTitle : Control
{
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.DrawShadowedText(Text, Font, ClientRectangle, ForeColor, StringAlignment.Near, DeviceDpi);
    }

    internal SceneTitle()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer, true);
        TabStop = false;
        AccessibleRole = AccessibleRole.StaticText;
    }
}

internal static class TextShadow
{
    internal static void DrawShadowedText(this Graphics graphics, string text, Font font,
        RectangleF bounds, Color color, StringAlignment alignment, int dpi)
    {
        using var format = new StringFormat(StringFormat.GenericTypographic)
        {
            Alignment = alignment, LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip
        };
        using var shadow = new SolidBrush(Color.FromArgb(43, 0, 0, 0));
        using var ink = new SolidBrush(color);
        var pixel = dpi / 96f;
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        for (var index = -2; index <= 2; index++)
        {
            var offset = bounds;
            offset.Offset(index * pixel, (2 + Math.Abs(index)) * pixel);
            graphics.DrawString(text, font, shadow, offset, format);
        }
        graphics.DrawString(text, font, ink, bounds, format);
    }
}

internal sealed class DownloadRail : Control
{
    private double? fraction;

    internal DownloadRail()
    {
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        AccessibleRole = AccessibleRole.ProgressBar;
        AccessibleName = "Прогресс загрузки";
        TabStop = false;
    }

    internal void UpdateProgress(double? value)
    {
        if (fraction == value) return;
        fraction = value;
        AccessibleDescription = value is double ratio ? $"{(int)(ratio * 100)}%" : "";
        Invalidate();
        AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var bounds = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var shape = new GraphicsPath();
        shape.AddRoundedRectangle(bounds, new SizeF(bounds.Height, bounds.Height));
        using var rail = new SolidBrush(LauncherPalette.Well);
        using var border = new Pen(LauncherPalette.Line);
        e.Graphics.FillPath(rail, shape);
        if (fraction > 0)
        {
            var fill = RectangleF.Inflate(bounds, -1f, -1f);
            fill.Width *= (float)fraction.Value;
            if (fill.Width > 0 && fill.Height > 0)
            {
                using var filled = new GraphicsPath();
                var arc = Math.Min(fill.Width, fill.Height);
                filled.AddRoundedRectangle(fill, new SizeF(arc, arc));
                using var brass = new LinearGradientBrush(fill,
                    Color.FromArgb(238, 191, 112), Color.FromArgb(142, 91, 45), 90f);
                e.Graphics.FillPath(brass, filled);
            }
        }
        e.Graphics.DrawPath(border, shape);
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
        ForeColor = LauncherPalette.Ink;
        BackColor = LauncherPalette.Well;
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
        var selectionStart = SelectionStart;
        var selectionLength = SelectionLength;
        var atEnd = selectionLength == 0 &&
            (TextLength == 0 || GetPositionFromCharIndex(TextLength - 1).Y < ClientSize.Height);
        var scroll = new Point();
        SendMessage(Handle, 0x04DD, 0, ref scroll); // EM_GETSCROLLPOS

        foreach (var line in lines)
        {
            if (TextLength > 0) AppendText(Environment.NewLine);
            Select(TextLength, 0);
            SelectionColor = line.Level switch
            {
                LogLevel.Error => LauncherPalette.Error,
                LogLevel.Warning => LauncherPalette.Gold,
                _ => LauncherPalette.Ink
            };
            AppendText(line.Format());
        }

        var removed = 0;
        if (TextLength > 300_000) // The session file retains the full log.
        {
            removed = GetFirstCharIndexFromLine(GetLineFromCharIndex(TextLength - 240_000) + 1);
            if (removed > 0)
            {
                Select(0, removed);
                SelectedText = "";
            }
        }

        if (atEnd) ScrollToEnd();
        else
        {
            var start = Math.Max(0, selectionStart - Math.Max(0, removed));
            var end = Math.Max(0, selectionStart + selectionLength - Math.Max(0, removed));
            Select(start, end - start);
            if (removed <= 0) SendMessage(Handle, 0x04DE, 0, ref scroll); // EM_SETSCROLLPOS
        }
    }

    internal void ScrollToEnd()
    {
        Select(TextLength, 0);
        ScrollToCaret();
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, int message, nint wParam, ref Point point);
}
