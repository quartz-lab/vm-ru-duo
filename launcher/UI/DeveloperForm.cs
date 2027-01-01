namespace Duo;

internal sealed class DeveloperForm : Form
{
    private readonly PackPublisher publisher = new();
    private readonly CancellationTokenSource cancellation = new();
    private readonly ComboBox profiles = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly ComboBox history = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly Button compare = ButtonFor("Сравнить профиль");
    private readonly Button login = ButtonFor("Войти в GitHub");
    private readonly Button rollback = ButtonFor("Подготовить откат");
    private readonly Button publish = ButtonFor("Опубликовать на GitHub");
    private readonly Button discard = ButtonFor("Сбросить сохранённую публикацию");
    private readonly Label status = new() { Dock = DockStyle.Fill, AutoEllipsis = true, Padding = new(0, 7, 0, 0) };
    private readonly TextBox details = TextArea(readOnly: true);
    private readonly TextBox notes = TextArea(readOnly: false);
    private readonly CheckedListBox addedConfigs = new() { Dock = DockStyle.Fill, CheckOnClick = true };
    private readonly Button preview = ButtonFor("Просмотреть файл");
    private readonly CheckBox localRights = new()
    {
        Text = "Подтверждаю право публиковать изменённые локальные файлы",
        AutoSize = true, Visible = false
    };
    private readonly TabControl review = new() { Dock = DockStyle.Fill };
    private PackSnapshot? snapshot;
    private PublishedPack? current;
    private PublishedPack? restore;
    private PackPublication? pending;
    private bool busy;
    private string generatedNotes = "";
    private string[] changesForNotes = [];

    internal DeveloperForm()
    {
        Text = "VM-RU Duo · Для разработчика";
        StartPosition = FormStartPosition.CenterParent;
        Size = new(870, 690);
        MinimumSize = new(720, 535);
        Font = new("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new(15), ColumnCount = 1, RowCount = 6 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 58));
        layout.RowStyles.Add(new(SizeType.Percent, 42));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Absolute, 36));

        layout.Controls.Add(Bar(Caption("Профиль Valheim в Gale"), profiles, compare, login), 0, 0);
        layout.Controls.Add(Bar(Caption("Версия для отката"), history, rollback), 0, 1);
        var summary = new TabPage("Список изменений") { Padding = new(6) };
        summary.Controls.Add(details);
        review.TabPages.Add(summary);

        var configurations = new TabPage("Конфигурации") { Padding = new(8) };
        var options = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        options.ColumnStyles.Add(new(SizeType.Percent, 100));
        options.RowStyles.Add(new(SizeType.AutoSize));
        options.RowStyles.Add(new(SizeType.Percent, 100));
        options.RowStyles.Add(new(SizeType.AutoSize));
        options.Controls.Add(Caption("Отметьте новые файлы для публикации. Общие настройки обновятся автоматически."), 0, 0);
        options.Controls.Add(addedConfigs, 0, 1);
        options.Controls.Add(preview, 0, 2);
        configurations.Controls.Add(options);
        review.TabPages.Add(configurations);
        layout.Controls.Add(review, 0, 2);

        var notesGroup = new GroupBox { Text = "Описание релиза на GitHub", Dock = DockStyle.Fill, Padding = new(8) };
        notesGroup.Controls.Add(notes);
        layout.Controls.Add(notesGroup, 0, 3);
        layout.Controls.Add(Bar(publish, discard, localRights), 0, 4);
        layout.Controls.Add(status, 0, 5);
        Controls.Add(layout);

        profiles.AccessibleName = "Профиль Valheim в Gale";
        history.AccessibleName = "Версия для отката";
        notes.AccessibleName = "Описание релиза на GitHub";
        addedConfigs.AccessibleName = "Новые конфигурации";
        compare.Click += async (_, _) => await LoadSnapshotAsync();
        rollback.Click += async (_, _) => await PrepareRollbackAsync();
        publish.Click += async (_, _) => await PublishAsync();
        discard.Click += async (_, _) => await DiscardAsync();
        login.Click += (_, _) =>
        {
            try
            {
                PackPublisher.Login();
                status.Text = "Завершите вход в GitHub CLI. Доступ проверится при публикации.";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        preview.Click += (_, _) => PreviewConfig();
        profiles.SelectedIndexChanged += (_, _) => ResetReview();
        history.SelectedIndexChanged += (_, _) => UpdateButtons();
        addedConfigs.SelectedIndexChanged += (_, _) => UpdateButtons();
        addedConfigs.ItemCheck += (_, args) =>
        {
            if (addedConfigs.Items[args.Index] is PackConfig { IncludeByDefault: true })
                args.NewValue = CheckState.Checked;
            BeginInvoke(() =>
            {
                if (notes.Text == generatedNotes && snapshot is not null) GenerateNotes();
                UpdateButtons();
            });
        };
        localRights.CheckedChanged += (_, _) => UpdateButtons();
        notes.TextChanged += (_, _) => UpdateButtons();
        Shown += async (_, _) => await LoadAsync();
    }

    private async Task LoadAsync() => await WorkAsync(async () =>
    {
        pending = publisher.Pending();
        if (pending is not null) notes.Text = pending.Notes;
        status.Text = "Читаем профили Gale и канал сборок…";
        await RefreshHistoryAsync();
        using var db = new GaleDatabase(GameEnvironment.Database, readOnly: true);
        var (names, active) = db.Profiles();
        profiles.Items.AddRange(names);
        if (active is not null && profiles.Items.Contains(active)) profiles.SelectedItem = active;
        else if (profiles.Items.Count > 0) profiles.SelectedIndex = 0;
        if (pending is not null)
        {
            notes.Text = pending.Notes;
            status.Text = $"Сохранена публикация сборки {PackChannel.VersionOf(pending.Tag)}. Её можно продолжить.";
        }
        else status.Text = $"Опубликована сборка {current!.Release.Manifest.Version}. Закройте Gale и сравните профиль.";
    });

    private async Task RefreshHistoryAsync()
    {
        current = await publisher.CurrentAsync(cancellation.Token);
        var channel = await ReleaseFeed.ReadChannelAsync(cancellation.Token);
        history.Items.Clear();
        if (channel?.Current == current.Tag)
            history.Items.AddRange(channel.History.Select(tag => new HistoryItem(tag)).ToArray());
        if (history.Items.Count > 0) history.SelectedIndex = 0;
    }

    private async Task LoadSnapshotAsync()
    {
        if (profiles.SelectedItem is not string profile) return;
        ResetReview();
        await WorkAsync(async () =>
        {
            await RefreshHistoryAsync();
            var baseline = current!;
            snapshot = await Task.Run(() => PackSnapshot.ReadAsync(profile, baseline, SetStatus, cancellation.Token),
                cancellation.Token);
            var changes = snapshot.ModChanges.Select(change => "- " + change).ToList();
            changes.AddRange(snapshot.Configs.Where(config => config.IncludeByDefault).Select(config => "- " + config.Description));
            if (snapshot.FileChanges.Length > 0 && snapshot.ModChanges.Length == 0)
                changes.Add($"- Изменено файлов модов: {snapshot.FileChanges.Length}");
            details.Text = $"Профиль «{profile}» · сравнение со сборкой {baseline.Release.Manifest.Version}" +
                Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, changes) +
                (snapshot.FileChanges.Length > 0 ? "\r\n\r\nФайлы модов\r\n" +
                    string.Join("\r\n", snapshot.FileChanges) : "") +
                (snapshot.PrivateConfigs.Count > 0 ? "\r\n\r\nПропущенные конфигурации\r\n" +
                    string.Join("\r\n", snapshot.PrivateConfigs) : "");
            foreach (var config in snapshot.Configs)
                addedConfigs.Items.Add(config, config.IncludeByDefault);
            changesForNotes = [.. changes];
            GenerateNotes();
            localRights.Visible = snapshot.LocalFilesChanged;
            status.Text = $"Следующая версия {PackSnapshot.NextVersion(baseline.Release.Manifest.Version)}. Проверьте изменения и описание.";
        });
    }

    private async Task PrepareRollbackAsync()
    {
        if (history.SelectedItem is not HistoryItem selection || current is null) return;
        var baseline = current;
        ResetReview();
        await WorkAsync(async () =>
        {
            status.Text = "Читаем сохранённую сборку…";
            restore = await publisher.PreviousAsync(selection.Tag, cancellation.Token);
            var target = restore.Release.Manifest;
            var old = baseline.Release.Manifest;
            var previousFiles = old.Files.ToDictionary(file => file.Path, Storage.Paths);
            var nextFiles = target.Files.ToDictionary(file => file.Path, Storage.Paths);
            var changes = PackSnapshot.CompareMods(old, target.Packages);
            var configs = previousFiles.Keys.Union(nextFiles.Keys, Storage.Paths)
                .Where(path => path.StartsWith("BepInEx/config/", StringComparison.Ordinal) &&
                    previousFiles.GetValueOrDefault(path)?.Sha256 != nextFiles.GetValueOrDefault(path)?.Sha256);
            var message = $"Возврат к составу {target.Version} в новой версии {PackSnapshot.NextVersion(old.Version)}";
            details.Text = string.Join("\r\n", new[] { message, "" }.Concat(changes).Concat(configs));
            notes.Text = string.Join("\r\n", new[] { "- " + message }.Concat(changes.Select(change => "- " + change)));
            status.Text = "Проверьте состав отката и описание релиза.";
        });
    }

    private async Task PublishAsync()
    {
        if (pending is PackPublication saved)
        {
            await RunPublicationAsync(() => publisher.ResumeAsync(saved.Tag, SetStatus, cancellation.Token));
            return;
        }

        if (current is not PublishedPack baseline) return;
        var reviewed = snapshot;
        var target = restore;
        var version = PackSnapshot.NextVersion(baseline.Release.Manifest.Version);
        var changelog = notes.Text.Trim();
        var selected = addedConfigs.CheckedItems.Cast<PackConfig>().Select(config => config.Path).ToHashSet(Storage.Paths);
        var temporary = Path.Combine(Diagnostics.Root, "publisher", Guid.NewGuid().ToString("N"));
        if (MessageBox.Show(this, $"Опубликовать сборку {version} в quartz-lab/vm-ru-duo?",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;

        await RunPublicationAsync(async () =>
        {
            SetStatus("1/6 · Подготавливаем снимок проверенного состава сборки…");
            try
            {
                var draft = target is null ? reviewed!.Build(selected, cancellation.Token) :
                    await publisher.BuildRollbackAsync(baseline, target, temporary, cancellation.Token);
                return await publisher.PublishAsync(baseline, draft, changelog, SetStatus, cancellation.Token);
            }
            finally
            {
                try { Storage.RemoveFolder(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Warn(ex.Message); }
            }
        });
    }

    private async Task RunPublicationAsync(Func<Task<PublishedPack>> run) => await WorkAsync(async () =>
    {
        PublishedPack released;
        try { released = await Task.Run(run, cancellation.Token); }
        finally
        {
            pending = publisher.Pending();
            if (pending is not null) notes.Text = pending.Notes;
        }

        ResetReview();
        current = released;
        try { await RefreshHistoryAsync(); }
        catch (Exception ex) when (ex is IOException or HttpRequestException or
            OperationCanceledException or System.Text.Json.JsonException)
        {
            Diagnostics.Warn($"Не удалось обновить список отката: {ex.Message}");
        }
        status.Text = $"Сборка {released.Release.Manifest.Version} опубликована и доступна для скачивания.";
    });

    private async Task DiscardAsync()
    {
        if (pending is not PackPublication saved) return;
        if (MessageBox.Show(this, $"Сбросить сохранённую попытку публикации {PackChannel.VersionOf(saved.Tag)}? " +
            "Черновик или релиз, уже созданный на GitHub, сохранится.",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        await WorkAsync(async () =>
        {
            publisher.DiscardPending(saved.Tag);
            pending = null;
            ResetReview();
            await RefreshHistoryAsync();
            status.Text = "Сохранённая попытка сброшена. Сравните профиль или подготовьте откат.";
        });
    }

    private void PreviewConfig()
    {
        if (snapshot is null || addedConfigs.SelectedItem is not PackConfig config) return;
        using var dialog = new Form { Text = config.Path, Size = new(760, 500), StartPosition = FormStartPosition.CenterParent };
        var content = TextArea(readOnly: true);
        content.Text = snapshot.PreviewConfig(config);
        dialog.Controls.Add(content);
        dialog.ShowDialog(this);
    }

    private void ResetReview()
    {
        snapshot?.Dispose();
        snapshot = null;
        restore = null;
        details.Clear();
        notes.Clear();
        generatedNotes = "";
        changesForNotes = [];
        addedConfigs.Items.Clear();
        localRights.Checked = localRights.Visible = false;
        UpdateButtons();
    }

    private void GenerateNotes()
    {
        var additions = addedConfigs.CheckedItems.Cast<PackConfig>().Where(config => !config.IncludeByDefault);
        generatedNotes = string.Join(Environment.NewLine, changesForNotes.Concat(additions.Select(config => "- " + config.Description)));
        notes.Text = generatedNotes;
    }

    private async Task WorkAsync(Func<Task> work)
    {
        if (busy) return;
        busy = true;
        UseWaitCursor = true;
        UpdateButtons();
        try { await work(); }
        catch (Exception ex)
        {
            status.Text = ex is OperationCanceledException ? "Истекло время операции. Повторите попытку." : ex.Message;
            MessageBox.Show(this, status.Text, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            busy = false;
            UseWaitCursor = false;
            UpdateButtons();
        }
    }

    private void SetStatus(string text)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(() => status.Text = text);
    }

    private void UpdateButtons()
    {
        var canReview = !busy && pending is null;
        login.Enabled = !busy;
        profiles.Enabled = history.Enabled = review.Enabled = notes.Enabled = localRights.Enabled = canReview;
        compare.Enabled = canReview && profiles.SelectedItem is not null;
        rollback.Enabled = canReview && history.SelectedItem is not null;
        preview.Enabled = canReview && addedConfigs.SelectedItem is not null;
        discard.Visible = pending is not null;
        discard.Enabled = !busy;
        publish.Text = pending is null ? "Опубликовать на GitHub" : "Продолжить публикацию";
        var changed = snapshot is not null && (snapshot.ModChanges.Length > 0 || snapshot.FileChanges.Length > 0 ||
            snapshot.Configs.Any(config => config.IncludeByDefault) || addedConfigs.CheckedItems.Count > 0);
        publish.Enabled = !busy && (pending is not null || !string.IsNullOrWhiteSpace(notes.Text) &&
            (restore is not null || changed && (!snapshot!.LocalFilesChanged || localRights.Checked)));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
        else cancellation.Cancel();
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            snapshot?.Dispose();
            cancellation.Dispose();
        }
        base.Dispose(disposing);
    }

    private static FlowLayoutPanel Bar(params Control[] controls)
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false };
        bar.Controls.AddRange(controls);
        return bar;
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Margin = new(3, 8, 8, 3) };

    private static Button ButtonFor(string text) =>
        new() { Text = text, AutoSize = true, Padding = new(5, 1, 5, 1), MinimumSize = new(0, 30) };

    private static TextBox TextArea(bool readOnly) =>
        new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = readOnly, ScrollBars = ScrollBars.Vertical };

    private sealed record HistoryItem(string Tag)
    {
        public override string ToString() => PackChannel.VersionOf(Tag);
    }
}
