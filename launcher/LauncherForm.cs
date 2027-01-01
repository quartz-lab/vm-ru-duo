using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Duo;

internal sealed partial class LauncherForm : Form
{
    private static readonly Color Ink = Color.FromArgb(248, 234, 205);
    private static readonly Color Muted = Color.FromArgb(208, 194, 169);
    private static readonly Color Gold = Color.FromArgb(224, 172, 88);
    private static readonly Color PanelColor = Color.FromArgb(29, 27, 24);
    private static readonly string[] LocalNews =
        ["Надёжная докачка модов", "Журнал запуска с копированием", "Обновление лаунчера из окна"];
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 140 };
    private readonly Bitmap backdrop;
    private readonly Bitmap detail;
    private readonly Font titleFont = new("Georgia", 39, FontStyle.Bold);
    private readonly Font compactTitleFont = new("Georgia", 30, FontStyle.Bold);
    private readonly Font headingFont = new("Georgia", 17, FontStyle.Bold);
    private readonly Font bodyFont = new("Segoe UI", 10);
    private readonly Font buttonFont = new("Georgia", 21, FontStyle.Bold);
    private readonly Font consoleFont = new("Consolas", 9);
    private readonly Button play = new();
    private readonly Button terminal = new();
    private readonly Button update = new();
    private readonly Button copy = new();
    private readonly Button openLog = new();
    private readonly Label title = new();
    private readonly Label status = new();
    private readonly Label newsHeader = new();
    private readonly Label[] newsItems = [new(), new(), new()];
    private readonly ToolTip newsTips = new();
    private readonly Label newsVersion = new();
    private readonly PictureBox thumbnail = new();
    private readonly Panel news = new();
    private readonly Panel console = new();
    private readonly RichTextBox log = new();
    private readonly CancellationTokenSource cancellation = new();
    private readonly ReleaseFeed updates = new(Path.Combine(Diagnostics.Root, "release-metadata"));
    private LauncherRelease? offer;
    private bool busy;
    private bool closing;
    private bool laidOut;
    private int? progress = 0;
    private int phase;

    internal LauncherForm(bool resume, bool previous)
    {
        using (var stream = Asset("shore.jpg"))
        using (var image = Image.FromStream(stream))
            backdrop = new Bitmap(image);
        detail = backdrop.Clone(new Rectangle(backdrop.Width / 2, backdrop.Height / 2,
            backdrop.Width / 2, backdrop.Height / 3), backdrop.PixelFormat);
        using (var stream = Asset("duo.ico")) Icon = new Icon(stream);

        AutoScaleMode = AutoScaleMode.None;
        Text = $"VM-RU Duo  ·  v{LauncherUpdate.Current}";
        ClientSize = new Size(1040, 585);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = PanelColor;
        DoubleBuffered = true;

        Configure(title, "VM-RU Duo", titleFont, Ink);
        Configure(status, previous ? "Открыта предыдущая версия. Подробности в журнале." : "Готов к запуску", bodyFont, Ink);
        status.AccessibleName = "Этап запуска";
        Configure(play, "Играть", buttonFont);
        play.Click += async (_, _) => await RunAsync();
        AcceptButton = play;
        Configure(terminal, ">_", consoleFont);
        terminal.AccessibleName = "Показать или скрыть журнал";
        terminal.Click += (_, _) => ToggleLog();
        Configure(update, "Обновить", bodyFont);
        update.Visible = false;
        update.Click += async (_, _) => await UpdateAsync();

        news.BackColor = PanelColor;
        news.BorderStyle = BorderStyle.FixedSingle;
        news.AccessibleName = "Что нового";
        Configure(newsHeader, "Что нового", headingFont, Ink);
        Configure(newsVersion, "v1.2.0", bodyFont, Gold);
        newsVersion.TextAlign = ContentAlignment.MiddleRight;
        foreach (var label in newsItems)
        {
            Configure(label, "", bodyFont, Ink);
            label.AutoEllipsis = true;
        }
        SetNews(LocalNews);
        thumbnail.Image = detail;
        thumbnail.SizeMode = PictureBoxSizeMode.StretchImage;
        news.Controls.AddRange([newsHeader, newsVersion, .. newsItems, thumbnail, update]);

        console.BackColor = PanelColor;
        console.BorderStyle = BorderStyle.FixedSingle;
        console.AccessibleName = "Журнал запуска";
        Configure(copy, "Копировать", bodyFont);
        Configure(openLog, "Папка журналов", bodyFont);
        copy.Click += (_, _) => CopyLog();
        openLog.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(Diagnostics.LogDirectory);
                using var process = Process.Start(new ProcessStartInfo(Diagnostics.LogDirectory) { UseShellExecute = true });
            }
            catch (Exception ex) { Diagnostics.Warn(ex.Message); }
        };
        log.ReadOnly = true;
        log.DetectUrls = false;
        log.WordWrap = false;
        log.BackColor = Color.FromArgb(18, 19, 18);
        log.ForeColor = Ink;
        log.BorderStyle = BorderStyle.None;
        log.Font = consoleFont;
        log.AccessibleName = "Журнал запуска";
        console.Controls.AddRange([log, copy, openLog]);
        console.Visible = false;
        Controls.AddRange([title, play, status, terminal, news, console]);
        console.BringToFront();

        laidOut = true;
        LayoutScreen();
        refresh.Tick += (_, _) =>
        {
            AppendLog();
            phase = (phase + 5) % 512;
            if (progress is null) Invalidate(ProgressTrack());
        };
        Shown += async (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(Math.Min(Dpi(1040), area.Width - Dpi(38)), Math.Min(Dpi(585), area.Height - Dpi(72)));
            CenterToScreen();
            refresh.Start();
            Diagnostics.Write($"VM-RU Duo {LauncherUpdate.Current} · Windows {Environment.OSVersion.Version} · {DeviceDpi} DPI");
            var check = CheckUpdatesAsync();
            if (resume) await RunAsync();
            await check;
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var enabled = 1;
        DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (laidOut) LayoutScreen();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        LayoutScreen();
    }

    private void LayoutScreen()
    {
        var width = ClientSize.Width;
        var height = ClientSize.Height;
        var edge = Dpi(35);
        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(Dpi(740), area.Width), Math.Min(Dpi(420), area.Height));
        var newsWidth = Math.Min(width * 36 / 100, Dpi(430));
        var newsHeight = Dpi(238);
        var newsTop = Math.Max(Dpi(18), (height - newsHeight) / 2);
        news.SetBounds(width - edge - newsWidth, newsTop, newsWidth, newsHeight);
        newsHeader.SetBounds(Dpi(16), Dpi(12), newsWidth - Dpi(106), Dpi(34));
        newsVersion.SetBounds(newsWidth - Dpi(92), Dpi(13), Dpi(72), Dpi(31));
        for (var index = 0; index < newsItems.Length; index++)
            newsItems[index].SetBounds(Dpi(16), Dpi(55 + 27 * index), newsWidth - Dpi(34), Dpi(24));
        thumbnail.SetBounds(Dpi(16), Dpi(150), newsWidth - Dpi(34), Dpi(72));
        update.SetBounds(Dpi(16), Dpi(171), newsWidth - Dpi(34), Dpi(46));

        var contentWidth = Math.Min(Dpi(410), news.Left - edge - Dpi(9));
        var top = Math.Max(Dpi(26), height * 34 / 100);
        title.Font = contentWidth < Dpi(335) ? compactTitleFont : titleFont;
        title.SetBounds(edge - Dpi(4), top, contentWidth, Dpi(78));
        play.SetBounds(edge, title.Bottom + Dpi(22), Math.Min(contentWidth, Dpi(290)), Dpi(64));
        terminal.SetBounds(edge, height - Dpi(68), Dpi(45), Dpi(39));
        status.SetBounds(terminal.Right + Dpi(13), height - Dpi(91),
            width - terminal.Right - edge - Dpi(13), Dpi(48));

        console.SetBounds(edge, Math.Max(Dpi(12), height * 29 / 100), width - edge * 2,
            Math.Max(Dpi(140), height - status.Height - Dpi(52) - Math.Max(Dpi(12), height * 29 / 100)));
        copy.SetBounds(Dpi(11), Dpi(9), Dpi(110), Dpi(31));
        openLog.SetBounds(copy.Right + Dpi(8), Dpi(9), Dpi(151), Dpi(31));
        log.SetBounds(Dpi(12), Dpi(48), console.Width - Dpi(26), console.Height - Dpi(62));
        Invalidate();
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (ClientSize.Width < 1 || ClientSize.Height < 1) return;
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        var factor = Math.Max((double)ClientSize.Width / backdrop.Width, (double)ClientSize.Height / backdrop.Height);
        var width = (int)Math.Ceiling(backdrop.Width * factor);
        var height = (int)Math.Ceiling(backdrop.Height * factor);
        e.Graphics.DrawImage(backdrop, (ClientSize.Width - width) / 2, (ClientSize.Height - height) / 2, width, height);
        using var shade = new LinearGradientBrush(ClientRectangle, Color.FromArgb(50, 9, 8, 7),
            Color.FromArgb(65, 14, 11, 8), LinearGradientMode.Horizontal);
        e.Graphics.FillRectangle(shade, ClientRectangle);
        var footer = new Rectangle(0, Math.Max(0, ClientSize.Height - Dpi(120)), ClientSize.Width, Dpi(120));
        using var dark = new LinearGradientBrush(footer, Color.Transparent,
            Color.FromArgb(235, 13, 12, 9), LinearGradientMode.Vertical);
        e.Graphics.FillRectangle(dark, footer);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var track = ProgressTrack();
        using var rail = new SolidBrush(Color.FromArgb(78, 65, 48));
        using var fill = new LinearGradientBrush(track, Color.FromArgb(155, 101, 42), Gold, 0f);
        e.Graphics.FillRectangle(rail, track);
        if (progress is int value)
            e.Graphics.FillRectangle(fill, track.X, track.Y, track.Width * value / 100, track.Height);
        else
        {
            var extent = track.Width * 3 / 4;
            var step = Math.Min(phase, 512 - phase);
            e.Graphics.FillRectangle(fill, track.X + extent * step / 256, track.Y, track.Width - extent, track.Height);
        }
        if (console.Visible) return;
        using var pen = new Pen(Gold);
        var y = play.Top - Dpi(11);
        var x = play.Left + play.Width / 2;
        e.Graphics.DrawLine(pen, play.Left, y, x - Dpi(11), y);
        e.Graphics.DrawLine(pen, x + Dpi(11), y, play.Right, y);
        e.Graphics.DrawPolygon(pen, [new Point(x, y - Dpi(5)), new Point(x + Dpi(5), y),
            new Point(x, y + Dpi(5)), new Point(x - Dpi(5), y)]);
    }

    private Rectangle ProgressTrack() => new(status.Left, ClientSize.Height - Dpi(35),
        Math.Max(1, Math.Min(Dpi(435), status.Width)), Dpi(6));

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        closing = true;
        cancellation.Cancel();
        e.Cancel = busy && e.CloseReason == CloseReason.UserClosing;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refresh.Dispose();
            newsTips.Dispose();
            backdrop.Dispose();
            detail.Dispose();
            titleFont.Dispose();
            compactTitleFont.Dispose();
            headingFont.Dispose();
            bodyFont.Dispose();
            buttonFont.Dispose();
            consoleFont.Dispose();
        }
        base.Dispose(disposing);
    }

    private Task RunAsync() => WorkAsync(() =>
        Task.Run(() => Play.RunAsync(FromWorker, null, cancellation.Token), cancellation.Token));

    private async Task CheckUpdatesAsync()
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(24));
            var release = await Task.Run(() => updates.CheckLauncherAsync(timeout.Token), timeout.Token);
            if (IsDisposed || closing || release.Version < LauncherUpdate.Current) return;
            offer = release;
            newsVersion.Text = release.Tag;
            var notes = Notes(release.Notes);
            if (notes.Length > 0) SetNews(notes);
            if (release.Asset is not null)
            {
                thumbnail.Visible = false;
                update.Text = $"Обновить до {release.Version}…";
                update.Visible = true;
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or
            System.Text.Json.JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            if (!closing) Diagnostics.Warn($"Проверка обновления лаунчера: {ex.Message}");
        }
    }

    private async Task UpdateAsync()
    {
        if (busy || offer is not { Asset: not null } release) return;
        var notes = string.Join("\n", Notes(release.Notes).Take(6).Select(line => "• " + Short(line)));
        if (MessageBox.Show(this, $"Установить VM-RU Duo {release.Version}?\n\n{notes}",
            "Обновление лаунчера", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2)
            != DialogResult.Yes) return;
        await WorkAsync(() => Task.Run(() => LauncherUpdate.BeginAsync(release, FromWorker, cancellation.Token)));
    }

    private async Task WorkAsync(Func<Task> action)
    {
        if (busy || closing) return;
        busy = true;
        play.Enabled = update.Enabled = false;
        SetStatus("Подготавливаем запуск…", null);
        try
        {
            await action();
            closing = true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Diagnostics.Error(ex.ToString());
            if (!IsDisposed)
            {
                SetStatus(ex is IOException or TimeoutException ? ex.Message :
                    "Операция не завершена. Подробности в журнале.", 0);
                status.ForeColor = Color.Salmon;
            }
        }
        finally
        {
            busy = false;
            if (!IsDisposed)
            {
                play.Enabled = update.Enabled = true;
                if (closing) Close();
            }
        }
    }

    private void ToggleLog()
    {
        console.Visible = !console.Visible;
        if (console.Visible) AppendLog();
        Invalidate();
    }

    private void AppendLog()
    {
        foreach (var line in Diagnostics.Drain())
        {
            log.SelectionStart = log.TextLength;
            log.SelectionColor = line.Level switch
            {
                LogLevel.Error => Color.Salmon, LogLevel.Warning => Gold, _ => Ink
            };
            log.AppendText(line.Format() + Environment.NewLine);
        }
        if (log.TextLength > 300_000)
        {
            log.Select(0, log.TextLength - 240_000);
            log.SelectedText = "";
        }
        if (console.Visible)
        {
            log.SelectionStart = log.TextLength;
            log.ScrollToCaret();
        }
    }

    private void CopyLog()
    {
        try
        {
            var contents = File.Exists(Diagnostics.SessionPath) ? File.ReadAllText(Diagnostics.SessionPath) : log.Text;
            if (contents.Length > 0) Clipboard.SetText(contents);
        }
        catch (Exception ex) when (ex is IOException or ExternalException or UnauthorizedAccessException)
        { Diagnostics.Warn($"Не удалось скопировать журнал: {ex.Message}"); }
    }

    private void FromWorker(string message, int? value)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => SetStatus(message, value)); }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
    }

    private void SetStatus(string message, int? value)
    {
        status.ForeColor = Ink;
        status.Text = message;
        progress = value;
        Invalidate();
    }

    private int Dpi(int value) => (int)Math.Round(value * (DeviceDpi / 96.0));

    private static void Configure(Label label, string text, Font font, Color color)
    {
        label.Text = text;
        label.Font = font;
        label.ForeColor = color;
        label.BackColor = Color.Transparent;
        label.UseMnemonic = false;
    }

    private static void Configure(Button button, string text, Font font)
    {
        var primary = text == "Играть";
        button.Text = text;
        button.Font = font;
        button.ForeColor = primary ? Color.FromArgb(33, 22, 12) : Ink;
        button.BackColor = primary ? Gold : PanelColor;
        button.Cursor = Cursors.Hand;
        button.UseVisualStyleBackColor = false;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderColor = primary ? Color.FromArgb(252, 205, 124) : Color.FromArgb(143, 111, 69);
        button.FlatAppearance.BorderSize = primary ? 2 : 1;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(245, 196, 115) : Color.FromArgb(62, 49, 33);
    }

    private static string[] Notes(string text) => text.Split('\n')
        .Select(line => line.Trim().TrimStart('-', '*', '•').Trim())
        .Where(line => line.Length > 0 && !line.StartsWith('#') && !line.StartsWith("!["))
        .Select(line => MarkdownLink().Replace(line, "$1").Replace("**", "").Replace("`", ""))
        .ToArray();

    private void SetNews(string[] items)
    {
        for (var index = 0; index < newsItems.Length; index++)
        {
            var line = index < items.Length ? "• " + items[index] : "";
            newsItems[index].Text = line;
            newsTips.SetToolTip(newsItems[index], line);
        }
    }

    private static string Short(string text) => text.Length <= 94 ? text : text[..91] + "…";

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    private static Stream Asset(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int enabled, int size);
}
