namespace Duo;

internal sealed record TestOptions(string Profile, string? Release, bool InstallOnly, bool Offline, bool Upgrade,
    bool ColdCache);

internal static class Play
{
    internal static async Task RunAsync(Action<LauncherStatus> status, TestOptions? test, CancellationToken cancel)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        try { await RunCoreAsync(status, test, deadline.Token); }
        catch (OperationCanceledException ex) when (!cancel.IsCancellationRequested)
        { throw new IOException("Истекло время подготовки Valheim. Повторите запуск.", ex); }
    }

    private static async Task RunCoreAsync(Action<LauncherStatus> status, TestOptions? test, CancellationToken cancel)
    {
        Directory.CreateDirectory(Diagnostics.Root);
        using var instance = await LockAsync(cancel);
        status(new("Проверяем Valheim и Gale…"));
        GameEnvironment.EnsureClosed();
        var cache = test is { ColdCache: true } ?
            Path.Combine(Diagnostics.Root, "test-cache", test.Profile) : Path.Combine(Diagnostics.Root, "packages");
        // Check the Steam installation first so a PC without Valheim need not download Gale.
        if (!File.Exists(GameEnvironment.Database))
            GameEnvironment.FindGame(new GaleEnvironment(GameEnvironment.GaleRoot, null, null));
        var gale = await GameEnvironment.EnsureGaleAsync(new ReleaseFeed(cache), status, cancel);
        using var db = new GaleDatabase(GameEnvironment.Database);
        var location = db.Environment(GameEnvironment.GaleRoot);
        var feed = new ReleaseFeed(cache, test?.ColdCache == true ? null : location.Data);
        var steam = GameEnvironment.FindGame(location);
        var paths = ChooseProfile(db, location.Data, test);
        Diagnostics.Write($"Steam Valheim {steam.Build} · профиль Gale «{paths.Name}».");
        var installer = new ProfileInstaller(db, paths, feed);
        installer.Recover();
        var state = installer.State();

        status(new("Проверяем версию сборки…"));
        var release = await feed.GetAsync(state?.Manifest, test?.Release, test?.Offline == true, cancel,
            includeLauncher: test?.Upgrade == true);
        if (test is { Release: null } && release.Payload is null)
            throw new IOException("Для теста требуется публичный релиз GitHub.");
        if (test?.Upgrade == true)
        {
            if (await LauncherUpdate.TryAsync(release, feed, status, cancel, test.Profile)) return;
            throw new InvalidOperationException("В GitHub нет более новой версии лаунчера.");
        }
        Storage.Validate(release.Manifest);
        CheckBuild(release.Manifest, steam);
        status(new(release.Notice ?? "Проверяем установленные файлы…"));
        var saves = test is null ? null : Path.Combine(Diagnostics.Root, "test-saves", paths.Name);
        if (saves is not null) Directory.CreateDirectory(saves);
        var changed = await installer.InstallAsync(release, state, saves, status, cancel);
        if (!installer.IsIntact(release.Manifest, cancel))
            throw new InvalidDataException("Состав профиля изменился. Повторите проверку.");
        Diagnostics.Write(changed ? $"Установлена сборка {release.Manifest.Version} в {paths.Name}" :
            $"Профиль {paths.Name} проверен. Сборка {release.Manifest.Version}");
        if (test?.InstallOnly == true)
        {
            status(new("Тестовый профиль готов."));
            return;
        }
        status(new("Запускаем Valheim через Gale…"));
        try
        {
            await GameEnvironment.LaunchAsync(gale, paths.Name, paths.Live, steam.Path, status, cancel);
        }
        catch (Exception ex) when (changed && state is not null && !GameEnvironment.Running("valheim") &&
            !GameEnvironment.Running("gale") &&
            (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception))
        {
            Diagnostics.Error(ex.Message);
            installer.RollBackLaunch();
            throw new IOException("Не удалось запустить Valheim. Восстановлена предыдущая копия профиля.", ex);
        }
        Diagnostics.Write($"Valheim запущен через профиль {paths.Name}");
    }

    private static async Task<FileStream> LockAsync(CancellationToken cancel)
    {
        var path = Path.Combine(Diagnostics.Root, "launcher.lock");
        for (var attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (attempt < 15) { await Task.Delay(150, cancel); }
            catch (IOException) { throw new IOException("Лаунчер уже проверяет сборку в другом окне."); }
        }
    }

    private static void CheckBuild(Manifest manifest, SteamGame steam)
    {
        if (manifest.SteamBuild != steam.Build)
            throw new IOException($"Для совместной игры нужна версия Valheim {manifest.GameVersion} " +
                $"(Steam {manifest.SteamBuild}). Установлена Steam-сборка {steam.Build}.");
    }

    private static ProfilePaths ChooseProfile(GaleDatabase db, string data, TestOptions? test)
    {
        var game = Path.GetFullPath(Path.Combine(data, "valheim"));
        Storage.CheckLink(data);
        Storage.CheckLink(game);
        var profiles = Path.Combine(game, "profiles");
        var work = Path.Combine(game, ".vmru-launcher");
        Storage.CheckLink(profiles);
        Storage.CheckLink(work);
        var names = test is null ? new[] { "VM-RU Duo", "VM-RU Duo (лаунчер)" } : [test.Profile];
        var candidates = names.Select(name => new ProfilePaths(name, Path.Combine(profiles, name),
            Path.Combine(work, name))).ToList();
        foreach (var paths in candidates)
            if (File.Exists(paths.Journal) || File.Exists(paths.State)) return paths;
        foreach (var paths in candidates)
            if (db.Profile(paths.Name) is null && !Directory.Exists(paths.Live) && !File.Exists(paths.Live))
                return paths;
        throw new IOException("Имена профилей VM-RU Duo уже заняты. Переименуйте один из профилей в Gale.");
    }
}
