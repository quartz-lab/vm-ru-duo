using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Duo;

internal sealed record PackConfig(string Path, ManagedFile? File, string Description, bool IncludeByDefault)
{
    public override string ToString() => Description;
}

internal sealed record PackDraft(string Directory, Manifest Manifest);

internal sealed class PackSnapshot : IDisposable
{
    private static readonly string[] ModDirectories = ["plugins", "patchers", "core", "monomod"];
    private static readonly Regex Personal = new(
        @"hotkey|shortcut|keybind|joystick|gamepad|keyboard|zoom|fov|vignette|fullscreen|resolution|graphics|refresh\s*rate|sensitivity|input|(?<!global)(?<!global )key\b|(?:^|\s)alt[+\s]|назначение клавиш|клавиш|туманность",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Secret = new(
        """(?im)^\s*["']?[^#\r\n"':=]*(?:password|passwd|пароль|token|secret|webhook|api[_ -]?key|private[_ -]?key)["']?\s*[:=]\s*(.+)$""",
        RegexOptions.CultureInvariant);
    private static readonly string[] ConfigExtensions = [".cfg", ".json", ".yml", ".yaml", ".toml", ".ini", ".xml", ".txt", ".loc"];
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private readonly string directory = Path.Combine(Diagnostics.Root, "publisher", Guid.NewGuid().ToString("N"));
    private readonly Manifest previous;
    private readonly List<Package> packages = [];
    private readonly Dictionary<string, ManagedFile> files = new(Storage.Paths);
    private readonly Dictionary<string, string> payload = new(Storage.Paths);
    private readonly List<PackConfig> configs = [];
    private readonly List<string> privateConfigs = [];

    internal IReadOnlyList<PackConfig> Configs => configs;
    internal IReadOnlyList<string> PrivateConfigs => privateConfigs;
    internal string[] ModChanges { get; private set; } = [];
    internal string[] FileChanges { get; private set; } = [];
    internal bool LocalFilesChanged { get; private set; }
    private PackSnapshot(Manifest previous) => this.previous = previous;

    internal static async Task<PackSnapshot> ReadAsync(string name, PublishedPack published,
        Action<string> status, CancellationToken cancel)
    {
        EnsureProfileClosed();
        using var db = new GaleDatabase(GameEnvironment.Database, readOnly: true);
        var gale = db.Profile(name) ?? throw new IOException("Профиль Valheim не найден в Gale.");
        var game = db.Environment(GameEnvironment.GaleRoot);
        var manifest = published.Release.Manifest;
        var steam = GameEnvironment.FindGame(game);
        if (steam.Build != manifest.SteamBuild)
            throw new IOException($"Профиль нужно проверить на Valheim {manifest.GameVersion} (Steam {manifest.SteamBuild}).");
        var snapshot = new PackSnapshot(manifest);
        try
        {
            await snapshot.ReadProfileAsync(gale, published.Release, game.Data, status, cancel);
            EnsureProfileClosed();
            if (db.Profile(name) != gale) throw new IOException("Профиль изменился. Повторите сравнение.");
            return snapshot;
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    private async Task ReadProfileAsync(GaleProfile profile, ReleaseInfo published, string galeData,
        Action<string> status, CancellationToken cancel)
    {
        var feed = new ReleaseFeed(Path.Combine(Diagnostics.Root, "publish-cache"), galeData);
        status("Загружаем опубликованные настройки…");
        using var oldZip = ZipFile.OpenRead(await feed.PayloadAsync(published, cancel));
        foreach (var license in oldZip.Entries.Where(entry => entry.FullName.StartsWith("licenses/", StringComparison.Ordinal) &&
            entry.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)))
        {
            using var stream = license.Open();
            Stage(license.FullName, stream, cancel);
        }

        var previousFiles = previous.Files.ToDictionary(file => file.Path, Storage.Paths);
        var oldPackages = previous.Packages.ToDictionary(Key, Storage.Paths);
        var selectedFolders = new HashSet<string>(Storage.Paths);
        var localPaths = new HashSet<string>(Storage.Paths);
        var mods = JsonSerializer.Deserialize<JsonElement[]>(profile.Mods, Storage.Json) ?? [];
        foreach (var mod in mods.Where(mod => mod.GetProperty("enabled").GetBoolean()))
        {
            cancel.ThrowIfCancellationRequested();
            var remote = mod.TryGetProperty("fullName", out var fullName);
            var name = remote ? Split(fullName.GetString()!).Name : StringValue(mod, "name");
            Storage.Relative(name);
            if (name.Contains('/') || !selectedFolders.Add(name))
                throw new InvalidDataException($"В профиле повторяется папка мода «{name}».");
            var old = oldPackages.GetValueOrDefault(name);
            status($"Проверяем {name}…");
            if (remote)
            {
                var id = fullName.GetString()!;
                if (old?.Id == id && old.Url is not null &&
                    new[] { "backend", "packageUuid", "versionUuid" }
                        .All(key => old.Gale.GetProperty(key).GetString() == mod.GetProperty(key).GetString()))
                {
                    packages.Add(old);
                    CheckInstalled(profile.Path, old, cancel);
                }
                else
                    await ReadRemoteAsync(profile.Path, mod, id, feed, cancel);
            }
            else
            {
                var uuid = Guid.Parse(StringValue(mod, "uuid"));
                if (!Version.TryParse(StringValue(mod, "version"), out _))
                    throw new InvalidDataException($"У локального мода «{name}» нет версии.");
                var record = JsonNode.Parse(mod.GetRawText())!.AsObject();
                if (record["icon"] is JsonNode icon)
                {
                    var path = Path.GetRelativePath(profile.Path, icon.GetValue<string>()).Replace('\\', '/');
                    if (!ModDirectories.Any(dir => path.StartsWith($"BepInEx/{dir}/{name}/", StringComparison.OrdinalIgnoreCase)) ||
                        !File.Exists(Storage.Under(profile.Path, path)))
                        throw new IOException($"Иконка «{name}» находится вне папки мода.");
                    record["icon"] = path;
                }
                var package = old?.Url is not null ? old with { Gale = Serialize(record) } :
                    new(old?.Id ?? $"local-{uuid:N}", null, null, Serialize(record));
                packages.Add(package);
                if (old?.Url is not null) CheckInstalled(profile.Path, package, cancel);
                else
                {
                    var before = localPaths.Count;
                    foreach (var parent in ModDirectories)
                    foreach (var path in Enumerate(profile.Path, $"BepInEx/{parent}/{name}"))
                    {
                        if (IgnoredLocal(path)) continue;
                        AddLocal(profile.Path, path, localPaths, cancel);
                    }
                    if (before == localPaths.Count) throw new IOException($"Нет файлов включённого мода «{name}».");
                }
            }
        }

        // Preserve the reviewed translations and localized cards in the legacy pack.
        foreach (var item in previous.Files.Where(file => file.Package == "payload" &&
            file.Path.StartsWith("BepInEx/plugins/", StringComparison.Ordinal)))
        {
            var owner = item.Path.Split('/')[2];
            if (selectedFolders.Contains(owner) && oldPackages.GetValueOrDefault(owner)?.Url is not null &&
                File.Exists(Storage.Under(profile.Path, item.Path)))
                AddLocal(profile.Path, item.Path, localPaths, cancel);
        }
        foreach (var parent in ModDirectories)
        foreach (var path in Enumerate(profile.Path, $"BepInEx/{parent}"))
            if (IsExecutable(path) && !files.ContainsKey(path) && path != "BepInEx/plugins/Valheim.DisplayBepInExInfo.dll")
                throw new IOException($"Файл {path} не принадлежит включённому моду Gale. Проверьте профиль.");

        status("Сравниваем общие настройки…");
        var configPaths = Enumerate(profile.Path, "BepInEx/config")
            .Concat(previous.Files.Where(file => IsConfig(file.Path)).Select(file => file.Path))
            .Distinct(Storage.Paths).Order(Storage.Paths);
        foreach (var path in configPaths)
        {
            cancel.ThrowIfCancellationRequested();
            var old = previousFiles.GetValueOrDefault(path);
            if (old?.Policy == "once")
            {
                CopyPublishedConfig(old, oldZip, cancel);
                continue;
            }
            ReadConfig(profile.Path, path, old, oldZip, cancel);
        }
        ModChanges = CompareMods(previous, packages);
        var oldRuntime = previous.Files.Where(file => !IsConfig(file.Path)).ToDictionary(file => file.Path, Storage.Paths);
        var runtimePaths = files.Keys.Where(path => !IsConfig(path)).Concat(oldRuntime.Keys).Distinct(Storage.Paths);
        FileChanges = runtimePaths.Where(path => files.GetValueOrDefault(path)?.Sha256 != oldRuntime.GetValueOrDefault(path)?.Sha256)
            .Order(Storage.Paths).ToArray();
        LocalFilesChanged = localPaths.Any(path => files[path].Sha256 != previousFiles.GetValueOrDefault(path)?.Sha256);
        // Reject inconsistent packages before the review, even if no configuration is selected.
        Storage.Validate(previous with { Packages = packages, Files = [.. files.Values] });
    }

    private void CheckInstalled(string root, Package package, CancellationToken cancel)
    {
        foreach (var file in previous.Files.Where(file => file.Package == package.Id && !IsConfig(file.Path)))
        {
            var source = Storage.Under(root, file.Path);
            if (!File.Exists(source) || Storage.Hash(source, cancel) != file.Sha256)
                throw new IOException($"Файл {file.Path} отличается от закреплённого пакета {package.Id}. Переустановите мод в Gale.");
            files.Add(file.Path, file);
        }
    }

    private async Task ReadRemoteAsync(string root, JsonElement mod, string id, ReleaseFeed feed, CancellationToken cancel)
    {
        var (name, version) = Split(id);
        var split = name.IndexOf('-');
        if (split < 1) throw new InvalidDataException($"Некорректный идентификатор Gale: {id}.");
        var owner = name[..split];
        var project = name[(split + 1)..];
        var url = StringValue(mod, "backend") switch
        {
            "Thunderstore" => $"https://thunderstore.io/package/download/{owner}/{project}/{version}/",
            "Hexium" => $"https://cdn.hexium.gg/uploads/{owner}/{project}/{version}.zip",
            _ => throw new InvalidDataException($"Неизвестный источник пакета {id}.")
        };
        var downloaded = await feed.PublisherArchiveAsync(id, url, cancel);
        using var zip = ZipFile.OpenRead(downloaded.Path);
        var metadata = zip.Entries.SingleOrDefault(entry => entry.FullName == "manifest.json") ??
            throw new InvalidDataException($"В оригинальном архиве {id} нет manifest.json.");
        using var stream = metadata.Open();
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
        var dependencies = document.RootElement.GetProperty("dependencies").Deserialize<string[]>(Storage.Json) ?? [];
        var record = JsonSerializer.SerializeToElement(new
        {
            enabled = true, installTime = "2026-12-28T00:00:00Z", fullName = id,
            packageUuid = Guid.Parse(StringValue(mod, "packageUuid")),
            versionUuid = Guid.Parse(StringValue(mod, "versionUuid")), backend = StringValue(mod, "backend")
        }, Storage.Json);

        var mapped = new Dictionary<string, ZipArchiveEntry>(Storage.Paths);
        foreach (var entry in zip.Entries.Where(entry => entry.Name.Length > 0))
        {
            cancel.ThrowIfCancellationRequested();
            var entryPath = entry.FullName.Replace('\\', '/');
            var path = GaleDestination(entryPath, name);
            if (path is not null && Storage.AllowedTarget(path) && !IsConfig(path))
                mapped[path] = entry;
        }
        if (mapped.Count == 0) throw new IOException($"Пакет {id} не содержит файлов Valheim.");
        foreach (var (path, entry) in mapped)
        {
            cancel.ThrowIfCancellationRequested();
            if (entry.FullName.Contains('\\'))
                throw new InvalidDataException($"Пакет {id} содержит нестандартный путь ZIP: {entry.FullName}.");
            Storage.Relative(entry.FullName);
            var local = Storage.Under(root, path);
            using var data = entry.Open();
            var hash = Storage.Hash(data);
            if (!File.Exists(local) || Storage.Hash(local, cancel) != hash)
                throw new IOException($"Файл {path} отличается от оригинального архива {id}. Переустановите мод в Gale.");
            files.Add(path, new(path, id, entry.FullName, hash, null, null));
        }
        packages.Add(new(id, url, downloaded.Hash, record, new FileInfo(downloaded.Path).Length, dependencies));
    }

    internal static string? GaleDestination(string entry, string name)
    {
        var parts = entry.Split('/');
        if (name == "denikson-BepInExPack_Valheim")
            return parts.Length == 1 || Path.GetExtension(entry) is ".so" or ".dylib"
                ? null : string.Join('/', parts[1..]);

        for (var index = 0; index < parts.Length; index++)
        {
            var part = parts[index].ToLowerInvariant();
            if (!ModDirectories.Contains(part) && part != "config" && !part.EndsWith(".mm.dll", StringComparison.Ordinal))
                continue;
            if (part.EndsWith(".mm.dll", StringComparison.Ordinal)) part = "monomod";
            var tail = index == parts.Length - 1 ? parts[^1] : string.Join('/', parts[(index + 1)..]);
            return part == "config" ? $"BepInEx/config/{tail}" : $"BepInEx/{part}/{name}/{tail}";
        }
        return $"BepInEx/plugins/{name}/{parts[^1]}";
    }

    private void AddLocal(string root, string path, HashSet<string> localPaths, CancellationToken cancel)
    {
        var file = Storage.Under(root, path);
        if (ConfigExtensions.Contains(Path.GetExtension(file), Storage.Paths)) CheckSecret(path, ReadText(file));
        using var stream = File.OpenRead(file);
        var hash = Stage(path, stream, cancel);
        files[path] = new(path, "payload", path, hash, null, null);
        localPaths.Add(path);
    }

    private void ReadConfig(string root, string path, ManagedFile? old, ZipArchive oldZip, CancellationToken cancel)
    {
        if (!IsConfig(path) || !ConfigExtensions.Contains(Path.GetExtension(path), Storage.Paths)) return;
        var file = Storage.Under(root, path);
        if (!File.Exists(file))
        {
            if (old is not null) configs.Add(new(path, null, $"Удалить {ConfigName(path)}", true));
            return;
        }
        if (previous.Files.Any(item => item.Path == path && item.Package != "payload") &&
            Storage.Hash(file, cancel) == old?.Sha256 && packages.Any(package => package.Id == old.Package))
        {
            files.Add(path, old);
            return;
        }
        string text;
        try
        {
            text = ReadText(file);
            CheckSecret(path, text);
        }
        catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException)
        {
            privateConfigs.Add(path);
            if (old is not null && old.Package == "payload") CopyPublishedConfig(old, oldZip, cancel);
            else if (old is not null && packages.Any(package => package.Id == old.Package)) files.Add(path, old);
            return;
        }

        Dictionary<string, string>? settings = null;
        if (path.EndsWith(".cfg", StringComparison.OrdinalIgnoreCase))
        {
            settings = ConfigFile.Values(text.Split('\n'))
                .Where(pair => !Personal.IsMatch(pair.Key.Split('\n')[1]) ||
                    pair.Key.Contains("global key", StringComparison.OrdinalIgnoreCase))
                .ToDictionary();
            if (old?.Settings is not null && settings.Count == old.Settings.Count &&
                settings.All(pair => old.Settings.TryGetValue(pair.Key, out var value) && pair.Value == value))
            {
                if (old.Package == "payload") CopyPublishedConfig(old, oldZip, cancel);
                else if (packages.Any(package => package.Id == old.Package)) files.Add(path, old);
                else AddConfig(path, text, settings, old, cancel);
                return;
            }

            // Start from published personal defaults, then write only the tested shared values.
            var defaults = new Dictionary<string, string>();
            if (old?.Package == "payload" && oldZip.GetEntry(old.Entry) is ZipArchiveEntry entry)
            {
                using var reader = new StreamReader(entry.Open());
                defaults = ConfigFile.Values(reader.ReadToEnd().Split('\n'))
                    .Where(pair => old.Settings?.ContainsKey(pair.Key) == false && !settings.ContainsKey(pair.Key))
                    .ToDictionary();
            }
            text = FormatSettings(defaults.Concat(settings));
        }
        else if (old is not null && Storage.Hash(file, cancel) == old.Sha256 && old.Package == "payload")
        {
            CopyPublishedConfig(old, oldZip, cancel);
            return;
        }
        AddConfig(path, text, settings, old, cancel);
    }

    private void AddConfig(string path, string text, Dictionary<string, string>? settings, ManagedFile? old,
        CancellationToken cancel)
    {
        using var stream = new MemoryStream(Utf8.GetBytes(text));
        var hash = Stage(path, stream, cancel);
        var file = new ManagedFile(path, "payload", path, hash, settings is null ? null : "settings", settings);
        var changes = settings is not null && old?.Settings is not null
            ? $" · ключей: {settings.Keys.Union(old.Settings.Keys).Count(key => settings.GetValueOrDefault(key) != old.Settings.GetValueOrDefault(key))}"
            : "";
        var action = old is null ? "Добавить" : "Изменить";
        configs.Add(new(path, file, $"{action} {ConfigName(path)}{changes}", old is not null));
    }

    private void CopyPublishedConfig(ManagedFile file, ZipArchive zip, CancellationToken cancel)
    {
        using var stream = (zip.GetEntry(file.Entry) ?? throw new InvalidDataException($"Нет {file.Entry} в архиве.")).Open();
        Stage(file.Path, stream, cancel);
        files.Add(file.Path, file);
    }

    internal string PreviewConfig(PackConfig config) => config.File is null ? "Файл будет удалён." :
        ReadText(payload[config.Path]);

    internal PackDraft Build(ISet<string> selected, CancellationToken cancel)
    {
        var final = new Dictionary<string, ManagedFile>(files, Storage.Paths);
        // New paths are opt-in. Existing shared changes are reviewed together and applied.
        foreach (var config in configs.Where(config => config.IncludeByDefault || selected.Contains(config.Path)))
            if (config.File is ManagedFile file) final.Add(file.Path, file);
        var result = Path.Combine(directory, "release");
        Directory.CreateDirectory(result);
        var archive = Path.Combine(result, "pack.zip");
        File.Delete(archive);
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            foreach (var path in payload.Keys.Where(path => final.ContainsKey(path) || path.StartsWith("licenses/"))
                .Order(StringComparer.Ordinal))
            {
                cancel.ThrowIfCancellationRequested();
                var entry = zip.CreateEntry(path);
                using var output = entry.Open();
                using var input = File.OpenRead(payload[path]);
                input.CopyTo(output);
            }
        }
        var manifest = previous with
        {
            Version = NextVersion(previous.Version), Packages = packages, Files = [.. final.Values.OrderBy(file => file.Path)],
            PayloadSha256 = Storage.Hash(archive, cancel), PayloadSizeBytes = new FileInfo(archive).Length
        };
        Storage.Validate(manifest);
        Storage.Write(Path.Combine(result, "manifest.json"), manifest);
        return new(result, manifest);
    }

    internal static string[] CompareMods(Manifest old, List<Package> selected)
    {
        var before = old.Packages.ToDictionary(Key, Storage.Paths);
        var after = selected.ToDictionary(Key, Storage.Paths);
        var result = new List<string>();
        foreach (var key in before.Keys.Union(after.Keys, Storage.Paths).Order(Storage.Paths))
        {
            var a = before.GetValueOrDefault(key);
            var b = after.GetValueOrDefault(key);
            if (a is null) result.Add($"Добавлен {Display(b!)}");
            else if (b is null) result.Add($"Удалён {Display(a)}");
            else if (ModVersion(a) != ModVersion(b))
                result.Add($"Версия {key}: {ModVersion(a)} → {ModVersion(b)}");
            else if (a.Url != b.Url ||
                a.Gale.TryGetProperty("versionUuid", out var av) && b.Gale.TryGetProperty("versionUuid", out var bv) &&
                av.GetString() != bv.GetString())
                result.Add($"Обновлён источник {Display(b)}");
        }
        return [.. result];
    }

    internal static string NextVersion(string version)
    {
        var value = Version.Parse(version);
        return new Version(value.Major, value.Minor, checked(value.Build + 1)).ToString(3);
    }

    internal static void EnsureProfileClosed()
    {
        if (GameEnvironment.Running("gale") || GameEnvironment.Running("valheim") || GameEnvironment.Running("valheim_server"))
            throw new IOException("Закройте Gale, Valheim и локальный сервер, затем повторите сравнение.");
    }

    private string Stage(string path, Stream data, CancellationToken cancel)
    {
        var file = Storage.Under(directory, "files/" + path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using (var output = File.Create(file)) data.CopyTo(output);
        payload[path] = file;
        return Storage.Hash(file, cancel);
    }

    private static string FormatSettings(IEnumerable<KeyValuePair<string, string>> settings)
    {
        var text = new StringBuilder();
        foreach (var group in settings.GroupBy(pair => pair.Key.Split('\n')[0]).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            if (group.Key.Length > 0) text.AppendLine($"[{group.Key}]");
            foreach (var pair in group.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                text.AppendLine($"{pair.Key.Split('\n')[1]} = {pair.Value}");
            text.AppendLine();
        }
        return text.ToString();
    }

    private static string ReadText(string path)
    {
        if (new FileInfo(path).Length > 16_000_000) throw new InvalidDataException("Слишком большой текстовый файл.");
        using var reader = new StreamReader(path, Utf8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static void CheckSecret(string path, string text)
    {
        foreach (Match match in Secret.Matches(text))
        {
            var value = match.Groups[1].Value.Trim().TrimEnd(',').Trim('"', '\'');
            if (value.Length > 0 && value is not ("true" or "false" or "null" or "0" or "1"))
                throw new InvalidDataException($"Проверьте конфиденциальное значение в {path}.");
        }
    }

    private static IEnumerable<string> Enumerate(string root, string parent)
    {
        var path = Storage.Under(root, parent);
        return Directory.Exists(path) ? ProfileInstaller.EnumerateSafe(path)
            .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/')) : [];
    }

    private static bool IsConfig(string path) => path.StartsWith("BepInEx/config/", StringComparison.Ordinal);
    private static bool IsExecutable(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".dll" or ".exe" or ".so" or ".dylib" or ".asi" or ".ps1" or ".bat" or ".cmd";
    private static bool IgnoredLocal(string path) => path.EndsWith(".old", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".log", StringComparison.OrdinalIgnoreCase);
    private static string ConfigName(string path) => path["BepInEx/config/".Length..];
    private static string StringValue(JsonElement element, string key) =>
        element.GetProperty(key).GetString() ?? throw new InvalidDataException($"В записи Gale нет {key}.");
    private static JsonElement Serialize(JsonNode node) => JsonSerializer.SerializeToElement(node, Storage.Json);
    private static string Key(Package package) => package.Gale.TryGetProperty("name", out var local) ?
        local.GetString()! : Split(package.Id).Name;
    private static string Display(Package package) => $"{Key(package)} {ModVersion(package)}";
    private static string ModVersion(Package package) => package.Gale.TryGetProperty("version", out var local) ?
        local.GetString()! : Split(package.Id).Version;

    private static (string Name, string Version) Split(string id)
    {
        var split = id.LastIndexOf('-');
        if (split < 1 || !Version.TryParse(id[(split + 1)..], out var version) || version.Build < 0 ||
            version.Revision >= 0)
            throw new InvalidDataException($"Пакет {id} не содержит точной версии.");
        return (id[..split], id[(split + 1)..]);
    }

    public void Dispose()
    {
        try { Storage.RemoveFolder(directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Warn(ex.Message); }
    }
}
