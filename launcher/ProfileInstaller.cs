using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace Duo;

internal sealed record ProfilePaths(string Name, string Live, string Work)
{
    internal string Stage => Path.Combine(Work, "stage");
    internal string Backup => Path.Combine(Work, "previous");
    internal string Journal => Path.Combine(Work, "pending.json");
    internal string Previous => Path.Combine(Work, "previous.json");
    internal string State => Storage.Under(Live, StateFile);
    internal const string StateFile = "BepInEx/.vmru-state.json";
}

internal sealed record Journal(string Profile, string Path, bool HadDirectory, GaleProfile? OldRecord);

internal sealed class ProfileInstaller(GaleDatabase db, ProfilePaths paths, ReleaseFeed feed)
{
    internal ProfileState? State()
    {
        var state = Storage.ReadIfPresent<ProfileState>(paths.State);
        if (state is null) return null;
        if (state.Profile != paths.Name) throw new IOException("Профиль имеет другую метку сборки.");
        Storage.Validate(state.Manifest);
        return state;
    }

    internal void Recover()
    {
        Storage.CheckLink(paths.Work);
        if (Storage.ReadIfPresent<Journal>(paths.Journal) is not Journal journal) return;
        if (journal.Path != paths.Live || journal.Profile != paths.Name)
            throw new IOException("Путь к резервной копии профиля изменился.");
        var savedFolder = Directory.Exists(paths.Backup);
        var newFolder = !journal.HadDirectory && Directory.Exists(paths.Live) && File.Exists(paths.State);
        if (!savedFolder && !newFolder)
        {
            File.Delete(paths.Journal);
            return;
        }
        Diagnostics.Warn($"Восстанавливаем профиль «{paths.Name}» после прерванной установки.");
        db.Transaction(() =>
        {
            var actual = db.Profile(paths.Name);
            if (actual is null) return;
            if (actual.Path != paths.Live || journal.OldRecord is GaleProfile old && old.Id != actual.Id)
                throw new IOException("Запись Gale была изменена во время обновления.");
            if (journal.OldRecord is GaleProfile record)
                db.UpdateProfile(paths.Name, paths.Live, record.Mods, record.Id, null);
            else
                db.DeleteProfile(paths.Name, paths.Live);
        });
        if (Directory.Exists(paths.Live))
        {
            if (!File.Exists(paths.State)) throw new IOException("Не удалось опознать профиль для отката.");
            Storage.RemoveFolder(paths.Live);
        }
        if (savedFolder)
        {
            Storage.CheckLink(paths.Backup);
            Directory.Move(paths.Backup, paths.Live);
        }
        File.Delete(paths.Journal);
    }

    internal void RollBackLaunch()
    {
        GameEnvironment.EnsureClosed();
        if (!File.Exists(paths.Previous) || !Directory.Exists(paths.Backup))
            throw new IOException("Резервная копия профиля не найдена.");
        File.Move(paths.Previous, paths.Journal);
        Recover();
    }

    internal async Task<bool> InstallAsync(ReleaseInfo release, ProfileState? previous, string? testSave,
        Action<LauncherStatus> status, CancellationToken cancel)
    {
        var desired = release.Manifest;
        var expected = GaleDatabase.Mods(desired, paths.Live);
        var record = db.Profile(paths.Name);
        if (record is not null && !Storage.Paths.Equals(record.Path, paths.Live) ||
            previous is null && (record is not null || Directory.Exists(paths.Live)))
            throw new IOException("Имя профиля уже используется в Gale.");
        var remove = RemovedFiles(previous?.Manifest, desired);
        status(new($"Проверяем файлы · {desired.Packages.Count} модов"));
        var change = Changes(paths.Live, desired, cancel);
        var retired = RetiredSettings(previous?.Manifest, desired);
        var changedPaths = change.Select(file => file.Path).ToHashSet(Storage.Paths);
        change.AddRange(desired.Files.Where(file => retired.ContainsKey(file.Path) && changedPaths.Add(file.Path)));

        var extras = ExtraBinaries(paths.Live, desired, remove).ToList();
        var metadataCurrent = record is not null && GaleDatabase.Matches(record.Mods, expected);
        LogPlan(desired, record, change);
        if (change.Count == 0 && remove.Count == 0 && extras.Count == 0 && metadataCurrent &&
            SameManifest(previous?.Manifest, desired))
            return false;

        var fromGale = new Dictionary<string, string>(Storage.Paths);
        var packages = desired.Packages.ToDictionary(package => package.Id);
        foreach (var item in change.Where(item => item.Package != "payload"))
        {
            cancel.ThrowIfCancellationRequested();
            if (feed.ExtractedGaleFile(packages[item.Package], item, cancel) is string source)
                fromGale.Add(item.Path, source);
        }
        var sources = await FetchAsync(change.Where(item => !fromGale.ContainsKey(item.Path)).ToList(),
            release, status, cancel);
        status(new("Подготавливаем профиль Gale…"));
        GameEnvironment.EnsureClosed();
        Storage.CheckLink(paths.Work);
        Directory.CreateDirectory(paths.Work);
        Storage.RemoveFolder(paths.Stage);
        try
        {
            if (Directory.Exists(paths.Live)) await Storage.CopyFolderAsync(paths.Live, paths.Stage, cancel);
            else Directory.CreateDirectory(paths.Stage);
            foreach (var extra in extras)
            {
                var name = extra + "." + Guid.NewGuid().ToString("N");
                var saved = Storage.Under(paths.Stage, ".vmru-disabled/" + name);
                Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                File.Move(Storage.Under(paths.Stage, extra), saved);
                Diagnostics.Warn($"Дополнительный мод отключён и сохранён в .vmru-disabled: {extra}");
            }
            foreach (var old in remove)
            {
                cancel.ThrowIfCancellationRequested();
                var target = Storage.Under(paths.Stage, old.Path);
                if (old.Policy is null) File.Delete(target);
                if (old.Policy == "settings" && File.Exists(target))
                    ConfigFile.RemoveOwned(target, old.Settings!);
            }
            var groups = change.GroupBy(item => item.Package).ToList();
            for (var index = 0; index < groups.Count; index++)
            {
                var group = groups[index];
                var cached = group.Count(item => fromGale.ContainsKey(item.Path));
                var label = group.Key == "payload" ? "моды VM-RU и общие настройки" : group.Key;
                status(new($"Установка · {index + 1}/{groups.Count} пакетов"));
                Diagnostics.Write($"Устанавливаем {label}: {group.Count()} файлов, из кэша Gale {cached}.");
                using var zip = sources.TryGetValue(group.Key, out var archive) ? ZipFile.OpenRead(archive) : null;
                foreach (var item in group)
                {
                    cancel.ThrowIfCancellationRequested();
                    var target = Storage.Under(paths.Stage, item.Path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var data = fromGale.TryGetValue(item.Path, out var source)
                        ? File.OpenRead(source)
                        : (zip?.GetEntry(item.Entry) ??
                           throw new InvalidDataException($"Файл отсутствует в пакете. {item.Entry}")).Open();
                    if (item.Policy == "settings" && File.Exists(target))
                    {
                        using var reader = new StreamReader(data);
                        if (retired.TryGetValue(item.Path, out var keys)) ConfigFile.RemoveOwned(target, keys, keepFile: true);
                        ConfigFile.Merge(target, reader.ReadToEnd(), item.Settings!);
                    }
                    else
                    {
                        using var file = File.Create(target);
                        await data.CopyToAsync(file, cancel);
                    }
                }
            }
            status(new("Проверяем файлы и версии…"));
            if (Changes(paths.Stage, desired, cancel).Count != 0)
                throw new InvalidDataException("Проверка подготовленного профиля не прошла.");
            if (ExtraBinaries(paths.Stage, desired, []).Any())
                throw new InvalidDataException("В подготовленном профиле обнаружена посторонняя DLL.");
            Storage.Write(Storage.Under(paths.Stage, ProfilePaths.StateFile), new ProfileState(paths.Name, desired));
            cancel.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(paths.Live)!);
            Commit(record, expected, testSave);
            return true;
        }
        finally { Storage.RemoveFolder(paths.Stage); }
    }

    private static void LogPlan(Manifest desired, GaleProfile? record, List<ManagedFile> changes)
    {
        using var installed = JsonDocument.Parse(record?.Mods ?? "[]");
        var staleFiles = changes.Select(item => item.Package).ToHashSet();
        var updates = 0;
        foreach (var package in desired.Packages)
        {
            var identity = package.Gale.TryGetProperty("packageUuid", out _) ? "packageUuid" : "uuid";
            var id = package.Gale.GetProperty(identity).GetString();
            var matches = installed.RootElement.EnumerateArray().Where(item =>
                item.TryGetProperty(identity, out var key) && key.GetString() == id).ToList();
            var actual = matches.Count == 1 ? matches[0] : default;
            var version = package.Gale.TryGetProperty("versionUuid", out _) ? "versionUuid" : "version";
            var correct = actual.ValueKind == JsonValueKind.Object &&
                actual.TryGetProperty(version, out var value) && value.GetString() == package.Gale.GetProperty(version).GetString() &&
                actual.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True;
            var iconPath = package.Url is null && package.Gale.TryGetProperty("icon", out var icon)
                ? icon.GetString() : null;
            var localDirectory = iconPath?[..(iconPath.LastIndexOf('/') + 1)];
            var filesChanged = staleFiles.Contains(package.Id) || !string.IsNullOrEmpty(localDirectory) &&
                changes.Any(file => file.Path.StartsWith(localDirectory, StringComparison.OrdinalIgnoreCase));
            var needed = !correct || filesChanged;
            if (needed) updates++;
            var current = actual.ValueKind == JsonValueKind.Object &&
                (actual.TryGetProperty("fullName", out var name) || actual.TryGetProperty("version", out name))
                    ? name.GetString() : "отсутствует";
            Diagnostics.Write($"{package.Label} · {current} · {(needed ? "требуется установка или восстановление" : "проверен")}");
        }
        Diagnostics.Write($"План: {updates} из {desired.Packages.Count} модов, {changes.Count} файлов к установке.");
    }

    internal bool IsIntact(Manifest manifest, CancellationToken cancel)
    {
        var record = db.Profile(paths.Name);
        if (record is null || !Storage.Paths.Equals(record.Path, paths.Live) ||
            !GaleDatabase.Matches(record.Mods, GaleDatabase.Mods(manifest, paths.Live)) ||
            Changes(paths.Live, manifest, cancel).Count != 0)
            return false;
        return !ExtraBinaries(paths.Live, manifest, []).Any();
    }

    private void Commit(GaleProfile? record, string expected, string? testSave)
    {
        GameEnvironment.EnsureClosed();
        if (db.Profile(paths.Name) != record)
            throw new IOException("Профиль был изменён в Gale во время загрузки.");
        Storage.RemoveFolder(paths.Backup);
        var hadDirectory = Directory.Exists(paths.Live);
        Storage.Write(paths.Journal, new Journal(paths.Name, paths.Live, hadDirectory, record));
        try
        {
            db.Transaction(() =>
            {
                if (db.Profile(paths.Name) != record)
                    throw new IOException("Профиль был изменён в Gale во время загрузки.");
                if (hadDirectory) Directory.Move(paths.Live, paths.Backup);
                Directory.Move(paths.Stage, paths.Live);
                db.UpdateProfile(paths.Name, paths.Live, expected, record?.Id, testSave);
                var installed = db.Profile(paths.Name) ?? throw new IOException("Gale не зарегистрировал профиль.");
                if (!GaleDatabase.Matches(installed.Mods, expected))
                    throw new IOException("Gale не подтвердил состав профиля.");
            });
            File.Move(paths.Journal, paths.Previous, overwrite: true);
        }
        catch
        {
            Recover();
            throw;
        }
    }

    private async Task<Dictionary<string, string>> FetchAsync(List<ManagedFile> changes, ReleaseInfo release,
        Action<LauncherStatus> status, CancellationToken cancel)
    {
        var ids = changes.Select(item => item.Package).Distinct().ToList();
        if (ids.Count == 0) return [];
        var packages = release.Manifest.Packages.ToDictionary(package => package.Id);
        var archives = ids.ToDictionary(id => id, id => new ArchiveProgress(
            id == "payload" ? release.Manifest.PayloadSizeBytes : packages[id].SizeBytes));
        var downloaded = new Dictionary<string, string>();
        var gate = new object();
        long transferred = 0;
        long lastBytes = 0;
        var sample = Stopwatch.StartNew();
        var finished = 0;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));

        void Report()
        {
            lock (gate)
            {
                var rate = (transferred - lastBytes) / Math.Max(0.001, sample.Elapsed.TotalSeconds);
                sample.Restart();
                lastBytes = transferred;
                var received = archives.Values.Sum(archive => archive.Received);
                var total = archives.Values.Any(archive => archive.Total is null)
                    ? (long?)null : archives.Values.Sum(archive => archive.Total!.Value);
                status(new("Загрузка пакетов", new(finished, ids.Count, received, total, rate)));
            }
        }

        async Task ReportPeriodicallyAsync()
        {
            while (await timer.WaitForNextTickAsync()) Report();
        }

        Report();
        var reporter = ReportPeriodicallyAsync();
        try
        {
            await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cancel },
                async (id, token) =>
                {
                    void Update(long bytes, long? total, int networkBytes)
                    {
                        lock (gate)
                        {
                            archives[id].Received = bytes;
                            archives[id].Total = total ?? archives[id].Total;
                            transferred += networkBytes;
                        }
                    }

                    string path;
                    if (id == "payload") path = await feed.PayloadAsync(release, token, Update);
                    else
                    {
                        var package = packages[id];
                        var asset = new ReleaseAsset(id, new Uri(package.Url!), package.Sha256!, package.SizeBytes);
                        path = await feed.CachedAsync(asset, token, Update, useGale: true, offline: release.Offline);
                    }
                    lock (gate)
                    {
                        downloaded[id] = path;
                        finished++;
                    }
                });
        }
        finally
        {
            timer.Dispose();
            await reporter;
        }
        Report();
        return downloaded;
    }

    private sealed class ArchiveProgress(long? total)
    {
        internal long Received { get; set; }
        internal long? Total { get; set; } = total;
    }

    private static bool SameManifest(Manifest? a, Manifest b) => a is not null &&
        a.Version == b.Version && a.PayloadSha256 == b.PayloadSha256 &&
        a.Files.SequenceEqual(b.Files, new FileComparer()) && a.SteamBuild == b.SteamBuild;

    private sealed class FileComparer : IEqualityComparer<ManagedFile>
    {
        public bool Equals(ManagedFile? a, ManagedFile? b) =>
            a?.Path == b?.Path && a?.Sha256 == b?.Sha256 && a?.Policy == b?.Policy &&
            (a?.Settings is null || b?.Settings is not null && a.Settings.Count == b.Settings.Count &&
                a.Settings.All(pair => b.Settings.TryGetValue(pair.Key, out var value) && pair.Value == value));
        public int GetHashCode(ManagedFile file) => HashCode.Combine(file.Path, file.Sha256, file.Policy);
    }

    private static Dictionary<string, Dictionary<string, string>> RetiredSettings(Manifest? previous, Manifest desired)
    {
        var next = desired.Files.Where(file => file.Settings is not null).ToDictionary(file => file.Path, Storage.Paths);
        var result = new Dictionary<string, Dictionary<string, string>>(Storage.Paths);
        foreach (var old in previous?.Files ?? [])
        {
            if (old.Settings is null || !next.TryGetValue(old.Path, out var newer)) continue;
            var retired = old.Settings.Where(pair => !newer.Settings!.ContainsKey(pair.Key)).ToDictionary();
            if (retired.Count > 0) result.Add(old.Path, retired);
        }
        return result;
    }

    private static List<ManagedFile> RemovedFiles(Manifest? previous, Manifest desired)
    {
        var active = desired.Files.Select(item => item.Path).ToHashSet(Storage.Paths);
        return previous?.Files.Where(item => !active.Contains(item.Path)).ToList() ?? [];
    }

    private static List<ManagedFile> Changes(string folder, Manifest manifest, CancellationToken cancel)
    {
        var differences = new List<ManagedFile>();
        foreach (var item in manifest.Files)
        {
            cancel.ThrowIfCancellationRequested();
            var file = Storage.Under(folder, item.Path);
            if (!File.Exists(file) || (item.Policy switch
            {
                "once" => false,
                "settings" => !ConfigFile.Matches(file, item.Settings!),
                _ => Storage.Hash(file, cancel) != item.Sha256
            })) differences.Add(item);
        }
        return differences;
    }

    private static IEnumerable<string> ExtraBinaries(string root, Manifest manifest, List<ManagedFile> removed)
    {
        var managed = manifest.Files.Concat(removed).Select(item => item.Path).ToHashSet(Storage.Paths);
        foreach (var relative in new[] { "BepInEx/core", "BepInEx/plugins", "BepInEx/patchers", "BepInEx/monomod" })
        {
            var folder = Storage.Under(root, relative);
            if (!Directory.Exists(folder)) continue;
            foreach (var file in EnumerateSafe(folder))
            {
                var name = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && !managed.Contains(name))
                    yield return name;
            }
        }
    }

    internal static IEnumerable<string> EnumerateSafe(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            Storage.CheckLink(file);
            yield return file;
        }
        foreach (var subfolder in Directory.EnumerateDirectories(folder))
        {
            Storage.CheckLink(subfolder);
            foreach (var file in EnumerateSafe(subfolder)) yield return file;
        }
    }
}

internal static class ConfigFile
{
    internal static bool Matches(string path, Dictionary<string, string> expected)
    {
        var values = Values(File.ReadAllLines(path));
        return expected.All(pair => values.TryGetValue(pair.Key, out var value) && value == pair.Value);
    }

    internal static void Merge(string target, string template, Dictionary<string, string> shared)
    {
        var existing = File.ReadAllLines(target);
        var lines = template.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList();
        var locations = Settings(lines);
        var valueMap = Values(existing);
        foreach (var setting in locations)
            if (!shared.ContainsKey(setting.Key) && valueMap.TryGetValue(setting.Key, out var personal))
                lines[setting.Value] = setting.Key.Split('\n')[1] + " = " + personal;

        // Keep values from keys unknown to the template, including values created by the mod.
        foreach (var group in valueMap.Where(pair => !locations.ContainsKey(pair.Key))
            .GroupBy(pair => pair.Key.Split('\n')[0]))
        {
            // BepInEx accepts duplicate section headings and reads subsequent keys into the same section.
            if (group.Key.Length == 0)
                lines.InsertRange(0, group.Select(pair => pair.Key.Split('\n')[1] + " = " + pair.Value));
            else
            {
                lines.Add("");
                lines.Add("[" + group.Key + "]");
                lines.AddRange(group.Select(pair => pair.Key.Split('\n')[1] + " = " + pair.Value));
            }
        }
        File.WriteAllLines(target, lines);
    }

    internal static void RemoveOwned(string path, Dictionary<string, string> owned, bool keepFile = false)
    {
        var lines = File.ReadAllLines(path);
        var remove = Settings(lines).Where(pair => owned.ContainsKey(pair.Key)).Select(pair => pair.Value).ToHashSet();
        var remaining = lines.Where((_, index) => !remove.Contains(index)).ToList();
        if (!keepFile && Settings(remaining).Count == 0) File.Delete(path);
        else File.WriteAllLines(path, remaining);
    }

    internal static Dictionary<string, string> Values(IReadOnlyList<string> lines) =>
        Settings(lines).ToDictionary(pair => pair.Key,
            pair => lines[pair.Value][(lines[pair.Value].IndexOf('=') + 1)..].Trim());

    private static Dictionary<string, int> Settings(IReadOnlyList<string> lines)
    {
        var keys = new Dictionary<string, int>(StringComparer.Ordinal);
        var section = "";
        for (var index = 0; index < lines.Count; index++)
        {
            var line = lines[index].Trim();
            if (line.StartsWith('[') && line.EndsWith(']')) section = line[1..^1];
            else if (!line.StartsWith('#') && !line.StartsWith(';') && line.IndexOf('=') is > 0 and var split)
                keys[section + "\n" + line[..split].Trim()] = index;
        }
        return keys;
    }
}
