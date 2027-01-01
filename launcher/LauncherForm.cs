using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Duo.LauncherPalette;

namespace Duo;

internal sealed partial class LauncherForm : Form
{
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 120 };
    private readonly CancellationTokenSource cancellation = new();
    private readonly ReleaseFeed updates = new(Path.Combine(Diagnostics.Root, "release-metadata"));
    private readonly ToolTip hints = new();
    private readonly Icon windowIcon;
    private readonly string bundledTag;
    private static string DeveloperPreference => Path.Combine(Diagnostics.Root, "developer-mode");
    private LauncherRelease? offer;
    private LauncherStatus? pendingStatus;
    private string[] news = [];
    private bool busy;
    private bool closing;
    private bool consoleOpen;
    private int logExpansion;

    internal LauncherForm(bool resume, bool previous, bool showDeveloper = false)
    {
        SuspendLayout();
        // Layout uses DeviceDpi directly, including when moving between displays.
        AutoScaleMode = AutoScaleMode.None;
        Text = $"VM-RU Duo v{LauncherUpdate.Current}";
        BackColor = Well;
        ForeColor = Ink;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw, true);
        using (var stream = Asset("duo.ico")) windowIcon = new Icon(stream);
        Icon = windowIcon;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(960, 370);
        BuildControls(showDeveloper);

        using (var stream = Asset("release.json"))
        using (var metadata = JsonDocument.Parse(stream))
            bundledTag = "v" + metadata.RootElement.GetProperty("version").GetString();
        using (var stream = new StreamReader(Asset("release-notes.md")))
            SetNews(bundledTag, Notes(stream.ReadToEnd()));
        SetStatus(new(previous ? "Открыта предыдущая версия. Подробности в журнале." : "Готов к запуску"));
        refresh.Tick += (_, _) =>
        {
            if (Interlocked.Exchange(ref pendingStatus, null) is { } status && busy && !closing)
                SetStatus(status);
            if (consoleOpen) log.Append(Diagnostics.Drain());
        };
        ResumeLayout(performLayout: true);

        Shown += async (_, _) =>
        {
            var area = Screen.FromControl(this).WorkingArea;
            UpdateMinimumSize(area);
            Size = new Size(Math.Min(Dpi(960), area.Width), Math.Min(Dpi(370), area.Height));
            CenterToScreen();
            refresh.Start();
            var dpi = DeviceDpi;
            _ = Task.Run(() => Diagnostics.Write(
                $"VM-RU Duo {LauncherUpdate.Current} · Windows {Environment.OSVersion.Version} · {dpi} DPI"));
            var check = CheckUpdatesAsync();
            if (resume) await RunAsync();
            await check;
            await CheckPackNewsAsync();
        };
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
        if (disposing)
        {
            refresh.Dispose();
            hints.Dispose();
        }
        base.Dispose(disposing);
        if (!disposing) return;
        windowIcon.Dispose();
        foreach (var font in fonts) font.Dispose();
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
                PerformLayout();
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
        if (closing || IsDisposed) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(24));
            var latest = await Task.Run(async () =>
            {
                var channel = await ReleaseFeed.ReadChannelAsync(timeout.Token);
                return channel is null ? null : await updates.PublishedAsync(channel.Current, timeout.Token);
            }, timeout.Token);
            if (latest is null || closing || IsDisposed) return;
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
        PerformLayout();
        return true;
    }

    private static void SetDeveloperPreference(bool enabled)
    {
        try
        {
            Directory.CreateDirectory(Diagnostics.Root);
            File.WriteAllText(DeveloperPreference, enabled ? "enabled" : "disabled");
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
        if (ActiveControl == play || ActiveControl == update || ActiveControl == developer) terminal.Select();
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
            await Task.Run(() => Diagnostics.Error(ex.ToString()));
            if (!IsDisposed) SetStatus(new(ex is IOException or TimeoutException ? ex.Message :
                "Операция не завершена. Подробности в журнале.", IsError: true));
        }
        finally
        {
            Interlocked.Exchange(ref pendingStatus, null);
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
        SuspendLayout();
        consoleOpen = !consoleOpen;
        terminal.AccessibleName = consoleOpen ? "Свернуть журнал запуска" : "Открыть журнал запуска";
        hints.SetToolTip(terminal, terminal.AccessibleName);
        if (!consoleOpen) terminal.Focus();

        var area = Screen.FromControl(this).WorkingArea;
        if (!consoleOpen) UpdateMinimumSize(area);
        if (WindowState == FormWindowState.Normal)
        {
            if (consoleOpen)
            {
                logExpansion = Math.Max(0, Math.Min(Dpi(183), area.Height - Height));
                var height = Height + logExpansion;
                SetBounds(Left, Math.Min(Top, area.Bottom - height), Width, height);
            }
            else
            {
                Height = Math.Max(MinimumSize.Height, Height - logExpansion);
                logExpansion = 0;
            }
        }

        if (consoleOpen) UpdateMinimumSize(area);
        ShowLogControls(consoleOpen);
        ResumeLayout(performLayout: true);
        Invalidate();
        if (!consoleOpen) return;
        log.Append(Diagnostics.Drain());
        log.ScrollToEnd();
    }

    private async Task CopyLogAsync()
    {
        try
        {
            var contents = await Task.Run(() => File.Exists(Diagnostics.SessionPath) ?
                File.ReadAllText(Diagnostics.SessionPath) : null);
            if (IsDisposed) return;
            contents ??= log.Text;
            if (contents.Length > 0) Clipboard.SetText(contents);
        }
        catch (Exception ex) when (ex is IOException or ExternalException or UnauthorizedAccessException)
        { Diagnostics.Warn($"Не удалось скопировать журнал: {ex.Message}"); }
    }

    private void FromWorker(LauncherStatus status) => Interlocked.Exchange(ref pendingStatus, status);

    private void SetStatus(LauncherStatus state)
    {
        statusText.ForeColor = state.IsError ? Error : Ink;
        var activityChanged = metrics.Visible != (state.Download is not null) || statusText.Text != state.Message;
        statusText.Text = state.Message;
        metrics.Text = state.Download?.CompactDetails ?? "";
        metrics.AccessibleDescription = state.Download?.Details ?? "";
        rail.UpdateProgress(state.Download?.Fraction);
        if (activityChanged)
        {
            hints.SetToolTip(statusText, state.Message);
            metrics.Visible = rail.Visible = state.Download is not null;
            LayoutActivity();
        }
        if (statusError == state.IsError) return;
        statusError = state.IsError;
        Invalidate(statusDot);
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
        changelog.Text = string.Join(Environment.NewLine, news);
    }

    private static Stream Asset(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name)!;

    [GeneratedRegex(@"^(?:[-*•]|\d+\.)\s+(.+)$")]
    private static partial Regex Bullet();

    [GeneratedRegex(@"!?\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();

}
