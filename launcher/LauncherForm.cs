using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Duo.LauncherPalette;

namespace Duo;

internal sealed partial class LauncherForm : Form
{
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 180 };
    private readonly CancellationTokenSource cancellation = new();
    private readonly ReleaseFeed updates = new(Path.Combine(Diagnostics.Root, "release-metadata"));
    private readonly Bitmap backdrop = LoadBitmap("settlement.jpg");
    private readonly Bitmap plate = LoadBitmap("play-plate.png");
    private readonly Font headingFont = new("Georgia", 18, FontStyle.Bold);
    private readonly Font buttonFont = new("Georgia", 22, FontStyle.Bold);
    private readonly Font bodyFont = new("Segoe UI", 10);
    private readonly Font statusFont = new("Segoe UI Semibold", 10);
    private readonly Font consoleFont = new("Consolas", 10);
    private readonly Icon windowIcon;
    private readonly TableLayoutPanel root = Table(1, rows: 3);
    private readonly TableLayoutPanel hero = Table(2);
    private readonly TableLayoutPanel launchGroup = Table(1, rows: 4);
    private readonly TableLayoutPanel newsHost = Table(2, rows: 3);
    private readonly TableLayoutPanel newsLayout = Table(1, rows: 4);
    private readonly TableLayoutPanel band = Table(3);
    private readonly SceneTitle title = new();
    private readonly PlayButton play;
    private readonly Button terminal;
    private readonly Button developer;
    private readonly FlowLayoutPanel footerButtons = new()
    {
        AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new(16, 0, 0, 0)
    };
    private static string DeveloperPreference => Path.Combine(Diagnostics.Root, "developer-mode");
    private readonly Button update;
    private readonly Label statusText;
    private readonly Label metrics;
    private readonly Label statusIcon;
    private readonly Label newsVersion;
    private readonly DarkTextBox changelog = new() { BackColor = Surface };
    private readonly DownloadRail rail = new();
    private readonly Panel console;
    private readonly LogView log = new();
    private Font? titleFont;
    private LauncherRelease? offer;
    private bool busy;
    private bool closing;
    private bool consoleOpen;
    private string[] news = [];
    private int notesHeight;
    private readonly string bundledTag;

    internal LauncherForm(bool resume, bool previous, bool showDeveloper = false)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(1080, 620);
        MinimumSize = new Size(660, 410);
        StartPosition = FormStartPosition.CenterScreen;
        Text = $"VM-RU Duo  ·  v{LauncherUpdate.Current}";
        BackColor = Well;
        Font = bodyFont;
        DoubleBuffered = true;
        using (var stream = Asset("duo.ico")) windowIcon = new Icon(stream);
        Icon = windowIcon;

        title.Text = "VM-RU Duo";
        title.ForeColor = Ink;
        title.Margin = Padding.Empty;
        title.BackColor = Color.Transparent;
        title.Dock = DockStyle.Fill;
        play = new PlayButton(plate)
        {
            Text = "Играть", Font = buttonFont, Cursor = Cursors.Hand,
            Anchor = AnchorStyles.Left | AnchorStyles.Top, Margin = new Padding(3, 0, 0, 0)
        };
        play.Click += async (_, _) => await RunAsync();
        AcceptButton = play;
        update = MakeButton("Обновить");
        update.Visible = false;
        update.Anchor = AnchorStyles.Left;
        update.Margin = new Padding(0, 9, 0, 0);
        update.Click += async (_, _) => await UpdateAsync();

        newsVersion = MakeLabel("", Gold);
        var scene = BuildScene();

        statusText = MakeLabel("", Ink, statusFont);
        statusText.AccessibleName = "Этап запуска";
        statusIcon = MakeLabel("●", Ready);
        statusIcon.AccessibleRole = AccessibleRole.None;
        metrics = MakeLabel("", Muted);
        terminal = MakeButton(">_");
        terminal.Font = consoleFont;
        terminal.AccessibleName = "Открыть журнал запуска";
        terminal.MinimumSize = new Size(48, 34);
        terminal.Click += (_, _) => ToggleLog();
        developer = MakeButton("Для разработчика");
        developer.Margin = new Padding(0, 1, 8, 0);
        developer.Visible = showDeveloper || File.Exists(DeveloperPreference);
        developer.Click += (_, _) =>
        {
            if (busy || closing) return;
            using var form = new DeveloperForm();
            form.ShowDialog(this);
            _ = CheckPackNewsAsync();
        };
        if (showDeveloper) SetDeveloperPreference(true);
        var footer = BuildFooter();
        console = BuildConsole();
        console.Visible = false;

        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        root.Controls.Add(scene, 0, 0);
        root.Controls.Add(footer, 0, 1);
        root.Controls.Add(console, 0, 2);
        Controls.Add(root);

        using (var stream = Asset("release.json"))
        using (var metadata = JsonDocument.Parse(stream))
            bundledTag = "v" + metadata.RootElement.GetProperty("version").GetString();
        using (var stream = new StreamReader(Asset("release-notes.md")))
            SetNews(bundledTag, Notes(stream.ReadToEnd()));
        SetStatus(new(previous ? "Открыта предыдущая версия. Подробности в журнале." : "Готов к запуску"));
        hero.SizeChanged += (_, _) => FitHero();
        newsHost.SizeChanged += (_, _) => FitNews();
        root.SizeChanged += (_, _) => FitFooter();
        Resize += (_, _) => FitConsole();
        refresh.Tick += (_, _) => log.Append(Diagnostics.Drain());
        ResumeLayout(performLayout: true);

        Shown += async (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            ClientSize = new Size(Math.Min(Dpi(1080), area.Width - Dpi(22)),
                Math.Min(Dpi(620), area.Height - Dpi(56)));
            FitWindow();
            CenterToScreen();
            refresh.Start();
            Diagnostics.Write($"VM-RU Duo {LauncherUpdate.Current} · Windows {Environment.OSVersion.Version} · {DeviceDpi} DPI");
            var check = CheckUpdatesAsync();
            if (resume) await RunAsync();
            await check;
            await CheckPackNewsAsync();
        };
    }

    private ScenePanel BuildScene()
    {
        var scene = new ScenePanel(backdrop) { Dock = DockStyle.Fill, Margin = Padding.Empty };
        hero.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        hero.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 63));
        hero.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 37));
        hero.Controls.Add(launchGroup, 0, 0);
        hero.Controls.Add(newsHost, 1, 0);
        launchGroup.RowStyles.Add(new RowStyle(SizeType.Percent, 49));
        launchGroup.RowStyles.Add(new RowStyle(SizeType.Absolute, 83));
        launchGroup.RowStyles.Add(new RowStyle(SizeType.Absolute, 69));
        launchGroup.RowStyles.Add(new RowStyle(SizeType.Percent, 51));
        launchGroup.Controls.Add(title, 0, 1);
        launchGroup.Controls.Add(play, 0, 2);

        newsHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        newsHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 340));
        newsHost.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        newsHost.RowStyles.Add(new RowStyle(SizeType.Absolute, 248));
        newsHost.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        var newsCard = SurfacePanel();
        newsCard.Padding = new Padding(1, 1, 1, 2);
        newsLayout.BackColor = Surface;
        newsLayout.Padding = new Padding(20, 17, 18, 15);
        newsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        newsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        newsLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        newsLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        newsLayout.Controls.Add(MakeLabel("Что нового", Ink, headingFont), 0, 0);
        newsVersion.Margin = new Padding(0, 5, 0, 12);
        newsLayout.Controls.Add(newsVersion, 0, 1);
        changelog.Dock = DockStyle.Fill;
        changelog.Margin = Padding.Empty;
        changelog.Font = bodyFont;
        changelog.AccessibleName = "Список изменений сборки";
        changelog.TabStop = true;
        changelog.ContentsResized += (_, args) =>
        {
            if (notesHeight == args.NewRectangle.Height) return;
            notesHeight = args.NewRectangle.Height;
            if (IsHandleCreated) BeginInvoke(FitNews);
        };
        newsLayout.Controls.Add(changelog, 0, 2);
        newsLayout.Controls.Add(update, 0, 3);
        newsCard.Controls.Add(newsLayout);
        newsHost.Controls.Add(newsCard, 1, 1);
        scene.Controls.Add(hero);
        return scene;
    }

    private Panel BuildFooter()
    {
        var footer = SurfacePanel();
        band.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        band.BackColor = Well;
        band.Padding = new Padding(23, 12, 21, 12);
        band.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        band.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        band.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        statusIcon.Margin = new Padding(0, 0, 10, 0);
        statusIcon.Anchor = AnchorStyles.Top | AnchorStyles.Left;
        band.Controls.Add(statusIcon, 0, 0);

        var activity = Table(1, rows: 3);
        activity.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        activity.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        activity.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        statusText.Dock = DockStyle.Fill;
        metrics.Dock = DockStyle.Fill;
        metrics.Margin = new Padding(0, 4, 0, 0);
        rail.Dock = DockStyle.Top;
        rail.Height = 8;
        rail.Margin = new Padding(0, 8, 0, 0);
        activity.Controls.Add(statusText, 0, 0);
        activity.Controls.Add(metrics, 0, 1);
        activity.Controls.Add(rail, 0, 2);
        band.Controls.Add(activity, 1, 0);
        footerButtons.Anchor = AnchorStyles.Right;
        footerButtons.Controls.Add(developer);
        footerButtons.Controls.Add(terminal);
        band.Controls.Add(footerButtons, 2, 0);
        footer.Controls.Add(band);
        return footer;
    }

    private Panel BuildConsole()
    {
        var panel = SurfacePanel();
        var layout = Table(1, rows: 2);
        layout.Padding = new Padding(22, 8, 21, 12);
        layout.BackColor = Surface;
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var toolbar = Table(3, autoSize: true);
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var heading = MakeLabel("Журнал запуска", Ink, statusFont);
        heading.Anchor = AnchorStyles.Left;
        toolbar.Controls.Add(heading, 0, 0);
        var copy = MakeButton("Копировать");
        var openLogs = MakeButton("Папка журналов");
        copy.Margin = openLogs.Margin = new Padding(8, 0, 0, 0);
        copy.Click += (_, _) => CopyLog();
        openLogs.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(Diagnostics.LogDirectory);
                using var process = Process.Start(new ProcessStartInfo(Diagnostics.LogDirectory) { UseShellExecute = true });
            }
            catch (Exception ex) { Diagnostics.Warn(ex.Message); }
        };
        toolbar.Controls.Add(copy, 1, 0);
        toolbar.Controls.Add(openLogs, 2, 0);
        layout.Controls.Add(toolbar, 0, 0);
        var well = SurfacePanel();
        well.BackColor = Well;
        well.Padding = new Padding(10, 7, 5, 6);
        well.Margin = new Padding(0, 7, 0, 0);
        log.Dock = DockStyle.Fill;
        log.Font = consoleFont;
        log.AccessibleName = "Журнал запуска";
        well.Controls.Add(log);
        layout.Controls.Add(well, 0, 1);
        panel.Controls.Add(layout);
        return panel;
    }

    private void FitWindow()
    {
        var area = Screen.FromControl(this).WorkingArea;
        MinimumSize = new Size(Math.Min(Dpi(660), area.Width), Math.Min(Dpi(410), area.Height));
        FitHero();
        FitNews();
        FitFooter();
        FitConsole();
    }

    private void FitHero()
    {
        if (hero.Width < 1) return;
        var edge = Math.Clamp(hero.Width / 24, Dpi(20), Dpi(64));
        hero.Padding = new Padding(edge, Dpi(10), edge, Dpi(10));
        var width = Math.Max(1, (int)((hero.Width - hero.Padding.Horizontal) * 0.63) - Dpi(14));
        var points = Math.Clamp((int)(width * 96d / DeviceDpi / 12), 26, 56);
        var pixels = points * DeviceDpi / 72f;
        if (titleFont?.Size != pixels)
        {
            var previous = titleFont;
            title.Font = titleFont = new Font("Georgia", pixels, FontStyle.Bold, GraphicsUnit.Pixel);
            previous?.Dispose();
        }
        launchGroup.RowStyles[1].Height = Dpi(Math.Max(57, points * 3 / 2));
        var buttonWidth = Dpi(Math.Clamp((int)(width * 96d / DeviceDpi * 0.77), 211, 318));
        var buttonHeight = (int)Math.Ceiling(buttonWidth * (double)plate.Height / plate.Width);
        launchGroup.RowStyles[2].Height = buttonHeight + Dpi(4);
        play.Size = new Size(buttonWidth, buttonHeight);
    }

    private void FitNews()
    {
        if (newsHost.ClientSize.Width < 1) return;
        var width = Math.Min(Dpi(352), newsHost.ClientSize.Width);
        newsHost.ColumnStyles[1].Width = width;
        var compact = width < Dpi(270);
        newsLayout.Padding = compact ? new Padding(Dpi(12), Dpi(10), Dpi(10), Dpi(9)) :
            new Padding(Dpi(20), Dpi(17), Dpi(18), Dpi(15));
        var heading = newsLayout.Padding.Vertical + Dpi(65);
        var updateHeight = update.Visible ? update.GetPreferredSize(Size.Empty).Height + update.Margin.Vertical : 0;
        var target = heading + Math.Clamp(notesHeight, Dpi(65), Dpi(155)) + updateHeight;
        newsHost.RowStyles[1].Height = Math.Min(target, newsHost.ClientSize.Height);
    }

    private void FitFooter()
    {
        var buttonSize = footerButtons.GetPreferredSize(Size.Empty);
        var iconWidth = statusIcon.GetPreferredSize(Size.Empty).Width + statusIcon.Margin.Horizontal;
        var available = Math.Max(Dpi(170), root.ClientSize.Width - band.Padding.Horizontal - iconWidth -
            buttonSize.Width - footerButtons.Margin.Horizontal);
        var measure = new Size(available, 0);
        statusText.MaximumSize = metrics.MaximumSize = measure;
        var height = statusText.GetPreferredSize(measure).Height + rail.Height + rail.Margin.Vertical;
        if (metrics.Text.Length > 0) height += metrics.GetPreferredSize(measure).Height + metrics.Margin.Vertical;
        root.RowStyles[1].Height = Math.Max(buttonSize.Height, height) + band.Padding.Vertical + 1;
    }

    private void FitConsole()
    {
        if (console is null) return;
        root.RowStyles[2].Height = consoleOpen
            ? Math.Clamp(ClientSize.Height * 0.31f, Dpi(118), Dpi(290)) : 0;
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(() =>
        {
            FitWindow();
            RenderNews();
        });
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var enabled = 1;
        DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        closing = true;
        cancellation.Cancel();
        e.Cancel = busy && e.CloseReason == CloseReason.UserClosing;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing) return;
        refresh.Dispose();
        windowIcon.Dispose();
        backdrop.Dispose();
        plate.Dispose();
        titleFont?.Dispose();
        headingFont.Dispose();
        buttonFont.Dispose();
        consoleFont.Dispose();
        statusFont.Dispose();
        bodyFont.Dispose();
    }

    private Task RunAsync() => WorkAsync("Подготавливаем запуск…", () =>
        Task.Run(() => Play.RunAsync(FromWorker, null, cancellation.Token), cancellation.Token));

    private async Task CheckUpdatesAsync()
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(24));
            var release = await Task.Run(() => updates.CheckLauncherAsync(timeout.Token), timeout.Token);
            if (closing || IsDisposed || release.Version < LauncherUpdate.Current ||
                Version.Parse(release.Tag[1..]) < Version.Parse(bundledTag[1..])) return;
            offer = release;
            var notes = Notes(release.Notes);
            if (notes.Length > 0) SetNews(release.Tag, notes);
            else newsVersion.Text = $"Сборка {release.Tag}";
            if (release.Asset is not null)
            {
                update.Text = $"Обновить до {release.Version}…";
                update.Visible = true;
                FitNews();
            }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or
            JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            if (!closing) Diagnostics.Warn($"Проверка обновления лаунчера: {ex.Message}");
        }
    }

    private async Task CheckPackNewsAsync()
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(24));
            var channel = await ReleaseFeed.ReadChannelAsync(timeout.Token);
            if (channel is null) return;
            var latest = await updates.PublishedAsync(channel.Current, timeout.Token);
            if (closing || IsDisposed) return;
            var tag = "v" + latest.Release.Manifest.Version;
            var changes = Notes(latest.Notes);
            if (changes.Length > 0) SetNews(tag, changes);
            else newsVersion.Text = $"Сборка {tag}";
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or OperationCanceledException or
            JsonException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            if (!closing) Diagnostics.Warn($"Канал сборок: {ex.Message}");
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != (Keys.Control | Keys.Shift | Keys.D)) return base.ProcessCmdKey(ref msg, keyData);
        developer.Visible = !developer.Visible;
        SetDeveloperPreference(developer.Visible);
        FitFooter();
        return true;
    }

    private static void SetDeveloperPreference(bool enabled)
    {
        try
        {
            if (enabled)
            {
                Directory.CreateDirectory(Diagnostics.Root);
                File.WriteAllText(DeveloperPreference, "enabled");
            }
            else File.Delete(DeveloperPreference);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Warn(ex.Message); }
    }

    private async Task UpdateAsync()
    {
        if (busy || offer is not { Asset: not null } release) return;
        if (MessageBox.Show(this, $"Установить VM-RU Duo {release.Version}?",
            "Обновление лаунчера", MessageBoxButtons.YesNo, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2)
            != DialogResult.Yes) return;
        await WorkAsync("Проверяем файл обновления…",
            () => Task.Run(() => LauncherUpdate.BeginAsync(release, FromWorker, cancellation.Token)));
    }

    private async Task WorkAsync(string message, Func<Task> action)
    {
        if (busy || closing) return;
        busy = true;
        play.Enabled = update.Enabled = developer.Enabled = false;
        SetStatus(new(message));
        try
        {
            await action();
            closing = true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Diagnostics.Error(ex.ToString());
            if (!IsDisposed) SetStatus(new(ex is IOException or TimeoutException ? ex.Message :
                "Операция не завершена. Подробности в журнале.", IsError: true));
        }
        finally
        {
            busy = false;
            if (!IsDisposed)
            {
                play.Enabled = update.Enabled = developer.Enabled = true;
                if (closing) Close();
            }
        }
    }

    private void ToggleLog()
    {
        consoleOpen = !consoleOpen;
        console.Visible = consoleOpen;
        FitConsole();
        terminal.Text = consoleOpen ? "⌃" : ">_";
        terminal.AccessibleName = consoleOpen ? "Свернуть журнал запуска" : "Открыть журнал запуска";
        if (!consoleOpen) return;
        log.Append(Diagnostics.Drain());
        log.ScrollToEnd();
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

    private void FromWorker(LauncherStatus status)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(() => { if (busy && !closing) SetStatus(status); }); }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
    }

    private void SetStatus(LauncherStatus state)
    {
        statusIcon.ForeColor = state.IsError ? Error : busy ? Gold : Ready;
        statusText.ForeColor = state.IsError ? Error : Ink;
        statusText.Text = state.Message;
        metrics.Text = state.Download?.Details ?? "";
        metrics.Visible = state.Download is not null;
        rail.UpdateProgress(state.Download?.Fraction);
        FitFooter();
    }

    private static string[] Notes(string markdown)
    {
        var lines = markdown.Replace("\r", "").Split('\n');
        var items = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (Bullet().Match(line) is { Success: true } match)
                items.Add(CleanNote(match.Groups[1].Value));
            else if (items.Count > 0 && line.Length > 0)
            {
                if (!char.IsWhiteSpace(raw[0])) break;
                items[^1] += " " + CleanNote(line);
            }
        }
        if (items.Count > 0) return [.. items.Where(item => item.Length > 0)];
        return [.. lines.Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#') && !line.StartsWith("!["))
            .Select(CleanNote).Where(line => line.Length > 0)];
    }

    private static string CleanNote(string line) =>
        MarkdownLink().Replace(line, match => match.Value[0] == '!' ? "" : match.Groups[1].Value)
            .Replace("**", "").Replace("`", "").Trim();

    private void SetNews(string tag, string[] items)
    {
        newsVersion.Text = $"Сборка {tag}";
        if (news.SequenceEqual(items)) return;
        news = items;
        RenderNews();
    }

    private void RenderNews()
    {
        changelog.Clear();
        for (var index = 0; index < news.Length; index++)
        {
            if (index > 0) changelog.AppendText(Environment.NewLine);
            changelog.Select(changelog.TextLength, 0);
            changelog.SelectionHangingIndent = Dpi(20);
            changelog.SelectionColor = Gold;
            changelog.AppendText("◆  ");
            changelog.SelectionColor = Ink;
            changelog.AppendText(news[index]);
        }
        changelog.Select(0, 0);
        changelog.ScrollToCaret();
    }

    private int Dpi(int value) => LauncherPalette.Scale(value, DeviceDpi);

    private static TableLayoutPanel Table(int columns, bool autoSize = false, int rows = 1)
    {
        var table = new TableLayoutPanel
        {
            AutoSize = autoSize, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Color.Transparent, Dock = DockStyle.Fill, Margin = Padding.Empty,
            ColumnCount = columns, RowCount = rows
        };
        if (columns == 1) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return table;
    }

    private static Label MakeLabel(string text, Color color, Font? font = null)
    {
        var label = new Label
        {
            AutoSize = true, Text = text, ForeColor = color, BackColor = Color.Transparent,
            Margin = Padding.Empty, UseMnemonic = false
        };
        if (font is not null) label.Font = font;
        return label;
    }

    private static Button MakeButton(string text)
    {
        var button = new Button
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(0, 30), Padding = new Padding(9, 1, 9, 1),
            Text = text, UseMnemonic = false, Margin = Padding.Empty, Cursor = Cursors.Hand,
            ForeColor = Ink, BackColor = Color.FromArgb(36, 41, 47), FlatStyle = FlatStyle.Flat
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(88, 85, 80);
        button.FlatAppearance.MouseOverBackColor = Color.FromArgb(53, 56, 59);
        button.FlatAppearance.MouseDownBackColor = Color.FromArgb(41, 40, 37);
        return button;
    }

    private static Panel SurfacePanel() => new()
    {
        Dock = DockStyle.Fill, Padding = new Padding(0, 1, 0, 0), Margin = Padding.Empty,
        BackColor = Line
    };

    private static Stream Asset(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;

    private static Bitmap LoadBitmap(string name)
    {
        using var stream = Asset(name);
        using var image = Image.FromStream(stream);
        return new Bitmap(image);
    }

    [GeneratedRegex(@"^(?:[-*•]|\d+\.)\s+(.+)$")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int enabled, int size);
}
