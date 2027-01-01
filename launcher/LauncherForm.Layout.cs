using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using static Duo.LauncherPalette;

namespace Duo;

internal sealed partial class LauncherForm
{
    private readonly List<Font> fonts = [];
    private readonly Label title = Caption("VM-RU Duo");
    private readonly Label newsVersion = Caption("", color: Muted);
    private readonly Label newsHeading = Caption("Что нового");
    private readonly Label statusText = Caption("");
    private readonly Label metrics = Caption("");
    private readonly Label logHeading = Caption("Журнал запуска", background: Surface);
    private readonly DarkTextBox changelog = new() { AccessibleName = "Список изменений сборки" };
    private readonly LogView log = new() { AccessibleName = "Журнал запуска" };
    private readonly DownloadRail rail = new();
    private readonly LauncherButton play = new("Играть", Glyph.Play);
    private readonly LauncherButton update = new("Обновить");
    private readonly LauncherButton terminal = new("", Glyph.Terminal);
    private readonly LauncherButton developer = new("Для разработчика");
    private readonly LauncherButton copy = new("Копировать", Glyph.Copy, Surface);
    private readonly LauncherButton openLogs = new("Папка журналов", Glyph.Folder, Surface);
    private readonly LauncherButton collapse = new("", Glyph.Chevron, Surface);
    private readonly LauncherButton minimize = new("", Glyph.Minimize, Surface);
    private readonly LauncherButton maximize = new("", Glyph.Maximize, Surface);
    private readonly LauncherButton exit = new("", Glyph.Close, Surface);
    private Font captionFont = null!;
    private Font titleFont = null!;
    private Font compactTitleFont = null!;
    private Rectangle captionBounds;
    private Rectangle statusDot;
    private Rectangle logWell;
    private int footerTop;
    private int footerBottom;
    private int dividerX;
    private bool statusError;

    private void BuildControls(bool showDeveloper)
    {
        ApplyFonts();
        Controls.AddRange([title, newsVersion, play, update, newsHeading, changelog, statusText, rail,
            metrics, terminal, developer, logHeading, copy, openLogs, collapse, log, minimize, maximize, exit]);
        play.TabIndex = 0;
        update.TabIndex = 1;
        changelog.TabIndex = 2;
        terminal.TabIndex = 3;
        developer.TabIndex = 4;
        copy.TabIndex = 5;
        openLogs.TabIndex = 6;
        collapse.TabIndex = 7;
        log.TabIndex = 8;
        minimize.TabStop = maximize.TabStop = exit.TabStop = false;
        AcceptButton = play;
        newsVersion.TextAlign = ContentAlignment.MiddleLeft;
        statusText.TextAlign = ContentAlignment.MiddleLeft;
        statusText.AccessibleName = "Этап запуска";
        metrics.TextAlign = ContentAlignment.MiddleCenter;
        metrics.MouseEnter += (_, _) => hints.SetToolTip(metrics, metrics.AccessibleDescription);
        logHeading.TextAlign = ContentAlignment.MiddleLeft;
        play.Click += async (_, _) => await RunAsync();
        update.Click += async (_, _) => await UpdateAsync();
        update.Visible = rail.Visible = metrics.Visible = false;
        terminal.Click += (_, _) => ToggleLog();
        collapse.Click += (_, _) => ToggleLog();
        copy.Click += async (_, _) => await CopyLogAsync();
        openLogs.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(Diagnostics.LogDirectory);
                using var process = System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(Diagnostics.LogDirectory) { UseShellExecute = true });
            }
            catch (Exception ex) { Diagnostics.Warn(ex.Message); }
        };
        developer.Visible = showDeveloper || DeveloperButtonEnabled();
        developer.Click += (_, _) =>
        {
            if (busy || closing) return;
            using var form = new DeveloperForm();
            form.ShowDialog(this);
            _ = CheckPackNewsAsync();
        };
        if (showDeveloper) SetDeveloperPreference(true);
        minimize.Click += (_, _) => WindowState = FormWindowState.Minimized;
        maximize.Click += (_, _) => WindowState = WindowState == FormWindowState.Maximized
            ? FormWindowState.Normal : FormWindowState.Maximized;
        exit.Click += (_, _) => Close();
        Identify(terminal, "Открыть журнал запуска");
        Identify(collapse, "Свернуть журнал запуска");
        Identify(minimize, "Свернуть окно");
        Identify(maximize, "Развернуть окно");
        Identify(exit, "Закрыть окно");
        ShowLogControls(false);
        ActiveControl = play;
    }

    private static bool DeveloperButtonEnabled()
    {
        try { return File.ReadAllText(DeveloperPreference).Trim() != "disabled"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    private void Identify(Control control, string name)
    {
        control.AccessibleName = name;
        hints.SetToolTip(control, name);
    }

    private void ShowLogControls(bool visible) =>
        logHeading.Visible = copy.Visible = openLogs.Visible = collapse.Visible = log.Visible = visible;

    private static Label Caption(string text, Color? color = null, Color? background = null) => new()
    {
        Text = text,
        UseMnemonic = false,
        BackColor = background ?? Well,
        ForeColor = color ?? Ink
    };

    private void ApplyFonts()
    {
        var oldFonts = fonts.ToArray();
        fonts.Clear();
        Font MakeFont(int size, FontStyle style = FontStyle.Regular, string family = "Segoe UI")
        {
            var font = new Font(family, Dpi(size), style, GraphicsUnit.Pixel);
            fonts.Add(font);
            return font;
        }

        captionFont = MakeFont(20);
        titleFont = MakeFont(54, FontStyle.Bold);
        compactTitleFont = MakeFont(43, FontStyle.Bold);
        title.Font = titleFont;
        newsVersion.Font = MakeFont(22);
        newsHeading.Font = MakeFont(30, FontStyle.Bold);
        play.Font = MakeFont(28, FontStyle.Bold);
        changelog.Font = statusText.Font = captionFont;
        developer.Font = update.Font = captionFont;
        copy.Font = openLogs.Font = metrics.Font = MakeFont(17);
        logHeading.Font = MakeFont(21, FontStyle.Bold);
        log.Font = MakeFont(17, family: "Consolas");
        foreach (var oldFont in oldFonts) oldFont.Dispose();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (captionFont is null || ClientSize.Width <= 0 || ClientSize.Height <= 0) return;

        int width = ClientSize.Width, height = ClientSize.Height;
        var compact = width < Dpi(830);
        var margin = Dpi(compact ? 22 : 31);
        var columnGap = Dpi(compact ? 20 : 29);
        var captionHeight = Dpi(48);
        var footerHeight = Dpi(70);
        var consoleHeight = consoleOpen
            ? Math.Min(Math.Max(Dpi(112), height - Dpi(326)), Dpi(199)) : 0;
        footerBottom = height - consoleHeight - 1;
        footerTop = footerBottom - footerHeight;
        dividerX = (width - Dpi(10)) / 2;

        var captionButtonWidth = Dpi(66);
        var captionButtonTop = Dpi(3);
        var captionButtonHeight = captionHeight - captionButtonTop - 1;
        exit.SetBounds(width - captionButtonWidth - 1, captionButtonTop, captionButtonWidth, captionButtonHeight);
        maximize.SetBounds(exit.Left - captionButtonWidth, captionButtonTop, captionButtonWidth, captionButtonHeight);
        minimize.SetBounds(maximize.Left - captionButtonWidth, captionButtonTop, captionButtonWidth, captionButtonHeight);
        captionBounds = new Rectangle(Dpi(21), 1, Math.Max(0, minimize.Left - Dpi(26)), captionHeight - 1);

        var heroTop = captionHeight + Dpi(26);
        var heroBottom = footerTop - Dpi(26);
        var leftWidth = Math.Max(0, dividerX - margin - columnGap);
        var right = dividerX + columnGap;
        var rightWidth = Math.Max(0, width - right - margin);
        var headingFont = compact ? compactTitleFont : titleFont;
        if (title.Font != headingFont) title.Font = headingFont;
        title.SetBounds(margin - Dpi(5), heroTop - Dpi(4), leftWidth + Dpi(5), Dpi(compact ? 55 : 64));
        newsVersion.SetBounds(margin - Dpi(2), title.Bottom - Dpi(1), leftWidth, Dpi(29));
        var buttonHeight = Math.Min(Dpi(72), Math.Max(Dpi(44), heroBottom - newsVersion.Bottom - Dpi(13)));
        play.SetBounds(margin, heroBottom - buttonHeight - Dpi(6), leftWidth, buttonHeight);
        newsHeading.SetBounds(right, heroTop - Dpi(1), rightWidth, Dpi(44));
        var newsTop = newsHeading.Bottom + Dpi(9);
        if (update.Visible)
            update.SetBounds(right, heroBottom - Dpi(34), Math.Min(rightWidth, Dpi(220)), Dpi(34));
        var notesBottom = update.Visible ? update.Top - Dpi(8) : heroBottom;
        changelog.SetBounds(right, newsTop, rightWidth, Math.Max(0, notesBottom - newsTop));

        var buttonY = footerTop + (footerHeight - Dpi(42)) / 2;
        var buttonRight = width - Dpi(15);
        if (developer.Visible)
        {
            var developerWidth = Dpi(compact ? 179 : 192);
            developer.SetBounds(buttonRight - developerWidth, buttonY, developerWidth, Dpi(42));
            buttonRight = developer.Left - Dpi(compact ? 10 : 19);
        }
        terminal.SetBounds(buttonRight - Dpi(51), buttonY, Dpi(51), Dpi(42));
        statusDot = new Rectangle(Dpi(21), footerTop + (footerHeight - Dpi(16)) / 2, Dpi(16), Dpi(16));
        LayoutActivity();

        if (!consoleOpen) return;
        var toolbarY = footerBottom + Dpi(13);
        collapse.SetBounds(width - Dpi(53), toolbarY, Dpi(40), Dpi(36));
        openLogs.SetBounds(collapse.Left - Dpi(15 + 194), toolbarY, Dpi(194), Dpi(36));
        copy.SetBounds(openLogs.Left - Dpi(17 + 157), toolbarY, Dpi(157), Dpi(36));
        logHeading.SetBounds(Dpi(22), toolbarY, Math.Max(0, copy.Left - Dpi(35)), Dpi(36));

        var wellTop = toolbarY + Dpi(45);
        logWell = new Rectangle(Dpi(13), wellTop, Math.Max(0, width - Dpi(26)),
            Math.Max(0, height - wellTop - Dpi(17)));
        log.SetBounds(logWell.Left + Dpi(15), logWell.Top + Dpi(10),
            Math.Max(0, logWell.Width - Dpi(24)), Math.Max(0, logWell.Height - Dpi(20)));
    }

    private void LayoutActivity()
    {
        var left = statusDot.Right + Dpi(14);
        var available = Math.Max(0, terminal.Left - Dpi(17) - left);
        var top = footerTop + 1;
        var height = Math.Max(0, footerBottom - top);
        if (!metrics.Visible)
        {
            statusText.SetBounds(left, top, available, height);
            return;
        }

        var gap = Dpi(14);
        var details = Math.Min(available / 2, Dpi(182));
        var status = Math.Min(Math.Max(0, available - details - 2 * gap),
            Math.Min(Dpi(235), statusText.GetPreferredSize(Size.Empty).Width + Dpi(7)));
        statusText.SetBounds(left, top, status, height);
        metrics.SetBounds(left + available - details, top, details, height);
        var progressWidth = Math.Max(0, metrics.Left - statusText.Right - 2 * gap);
        rail.SetBounds(statusText.Right + gap, footerTop + (height - Dpi(11)) / 2, progressWidth, Dpi(11));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (maximize is null) return;
        var expanded = WindowState == FormWindowState.Maximized;
        var glyph = expanded ? Glyph.Restore : Glyph.Maximize;
        if (!maximize.SetGlyph(glyph)) return;
        Identify(maximize, expanded ? "Восстановить окно" : "Развернуть окно");
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        using var fill = new SolidBrush(Well);
        graphics.FillRectangle(fill, e.ClipRectangle);
        fill.Color = Surface;
        graphics.FillRectangle(fill, 0, 0, Width, Dpi(48));
        if (consoleOpen) graphics.FillRectangle(fill, 0, footerBottom, Width, Height - footerBottom);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var graphics = e.Graphics;
        using var line = new Pen(Line);
        graphics.DrawLine(line, 0, Dpi(48), Width, Dpi(48));
        graphics.DrawLine(line, 0, footerTop, Width, footerTop);
        graphics.DrawLine(line, dividerX, Dpi(75), dividerX, Math.Max(Dpi(75), footerTop - Dpi(26)));
        if (captionBounds.IntersectsWith(e.ClipRectangle))
            TextRenderer.DrawText(graphics, Text, captionFont, captionBounds, Ink,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        if (statusDot.IntersectsWith(e.ClipRectangle))
        {
            using var dot = new SolidBrush(statusError ? Error : Ready);
            graphics.FillEllipse(dot, statusDot);
        }
        if (consoleOpen && logWell.Width > 1 && logWell.Height > 1)
        {
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.DrawLine(line, 0, footerBottom, Width, footerBottom);
            if (logWell.IntersectsWith(e.ClipRectangle))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using var outline = Rounded(logWell, Dpi(8));
                using var fill = new SolidBrush(Well);
                graphics.FillPath(fill, outline);
                graphics.DrawPath(line, outline);
            }
        }
        if (WindowState != FormWindowState.Maximized)
        {
            graphics.SmoothingMode = SmoothingMode.None;
            graphics.DrawRectangle(line, 0, 0, Width - 1, Height - 1);
        }
    }

    private int Dpi(int value) => (int)Math.Round(value * DeviceDpi / 96d);

    private void UpdateMinimumSize(Rectangle area) =>
        MinimumSize = new Size(Math.Min(Dpi(660), area.Width),
            Math.Min(Dpi(consoleOpen ? 448 : 346), area.Height));

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        SuspendLayout();
        logExpansion = (int)Math.Round(logExpansion * (double)e.DeviceDpiNew / e.DeviceDpiOld);
        ApplyFonts();
        UpdateMinimumSize(Screen.FromControl(this).WorkingArea);
        ResumeLayout(performLayout: true);
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DwmSetWindowAttribute(Handle, 20, 1, sizeof(int)); // Dark system menu and frame.
        DwmSetWindowAttribute(Handle, 33, 2, sizeof(int)); // Rounded corners on Windows 11.
        DwmSetWindowAttribute(Handle, 34, unchecked((int)0xfffffffe), sizeof(int)); // Draw our own border.
    }

    protected override void WndProc(ref Message message)
    {
        const int WmNcCalcSize = 0x0083, WmNcHitTest = 0x0084;
        if (message.Msg == WmNcCalcSize)
        {
            // Keep the system's resizable window styles while drawing the whole client area.
            if (message.WParam != 0 && IsZoomed(message.HWnd))
            {
                var proposed = Marshal.PtrToStructure<NativeRect>(message.LParam);
                var monitor = Screen.FromRectangle(Rectangle.FromLTRB(
                    proposed.Left, proposed.Top, proposed.Right, proposed.Bottom));
                var area = monitor.WorkingArea;
                Marshal.StructureToPtr(new NativeRect(area.Left, area.Top, area.Right, area.Bottom),
                    message.LParam, false);
            }
            message.Result = 0;
            return;
        }
        if (message.Msg == WmNcHitTest && minimize is not null)
        {
            var coordinates = message.LParam.ToInt64();
            var point = PointToClient(new Point(unchecked((short)coordinates), unchecked((short)(coordinates >> 16))));
            if (ClientRectangle.Contains(point))
            {
                message.Result = HitTest(point);
                return;
            }
        }
        base.WndProc(ref message);
    }

    private int HitTest(Point point)
    {
        if (WindowState == FormWindowState.Normal)
        {
            var edge = Dpi(6);
            var left = point.X < edge;
            var right = point.X >= ClientSize.Width - edge;
            if (point.Y < edge) return left ? 13 : right ? 14 : 12; // Top-left, top-right, top.
            if (point.Y >= ClientSize.Height - edge) return left ? 16 : right ? 17 : 15;
            if (left) return 10;
            if (right) return 11;
        }
        return point.Y < Dpi(48) && point.X < minimize.Left ? 2 : 1; // Caption or client.
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(nint hwnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, in int value, int size);
}
