namespace Duo;

internal sealed record TestOptions(string Profile, string? Release, bool InstallOnly, bool Offline, bool Upgrade);

internal static class Play
{
    internal static async Task RunAsync(Action<string, int?> status, TestOptions? test, CancellationToken cancel)
    {
        Directory.CreateDirectory(Diagnostics.Root);
        using var instance = await LockAsync(cancel);
        status("Проверяем Valheim и Gale…", null);
        GameEnvironment.EnsureClosed();
        var cache = Path.Combine(Diagnostics.Root, "packages");
        // Check the Steam installation first so a PC without Valheim need not download Gale.
        if (!File.Exists(GameEnvironment.Database))
            GameEnvironment.FindGame(new GaleEnvironment(GameEnvironment.GaleRoot, null, null));
        var gale = await GameEnvironment.EnsureGaleAsync(new ReleaseFeed(cache), status, cancel);
        using var db = new GaleDatabase(GameEnvironment.Database);
        var location = db.Environment(GameEnvironment.GaleRoot);
        var feed = new ReleaseFeed(cache, location.Data);
        var steam = GameEnvironment.FindGame(location);
        var paths = ChooseProfile(db, location.Data, test);
        var installer = new ProfileInstaller(db, paths, feed);
        installer.Recover();
        var state = installer.State();

        status("Проверяем версию сборки…", null);
        var release = await feed.GetAsync(state?.Manifest, test?.Release, test?.Offline == true, cancel);
        if (test is { Release: null } && release.Payload is null)
            throw new IOException("Для теста требуется публичный релиз GitHub.");
        if (test is null || test.Upgrade)
        {
            try
            {
                if (await LauncherUpdate.TryAsync(release, feed, status, cancel, test?.Profile)) return;
                if (test?.Upgrade == true) throw new InvalidOperationException("В GitHub нет более новой версии лаунчера.");
            }
            catch (Exception ex) when (test is null && !cancel.IsCancellationRequested &&
                (ex is IOException or HttpRequestException or UnauthorizedAccessException or
                System.ComponentModel.Win32Exception or OperationCanceledException))
            {
                Diagnostics.Write(ex.ToString());
            }
        }
        Storage.Validate(release.Manifest);
        CheckBuild(release.Manifest, steam);
        status(release.Notice ?? "Проверяем установленные файлы…", null);
        var saves = test is null ? null : Path.Combine(Diagnostics.Root, "test-saves", paths.Name);
        if (saves is not null) Directory.CreateDirectory(saves);
        string? warning = release.Notice;
        var changed = false;
        try
        {
            changed = await installer.InstallAsync(release, state, saves, status, cancel);
            Diagnostics.Write(changed ? $"Установлена сборка {release.Manifest.Version} в {paths.Name}" :
                $"Профиль {paths.Name} проверен. Сборка {release.Manifest.Version}");
        }
        catch (PackageDownloadException ex) when (!cancel.IsCancellationRequested && test is null && ex.NetworkFailure
            && state is not null && state.Manifest.SteamBuild == steam.Build && installer.IsIntact(state.Manifest, cancel))
        {
            Diagnostics.Write(ex.ToString());
            warning = ex.Message + " Запускаем установленную сборку.";
        }
        if (test?.InstallOnly == true)
        {
            status("Тестовый профиль готов.", 100);
            return;
        }
        status(warning is null ? "Запускаем Valheim через Gale…" :
            warning + " Запускаем Valheim…", 100);
        if (warning is not null) await Task.Delay(1200, cancel);
        try
        {
            await GameEnvironment.LaunchAsync(gale, paths.Name, paths.Live, steam.Path, cancel);
        }
        catch (Exception ex) when (changed && state is not null && !GameEnvironment.Running("valheim") &&
            !GameEnvironment.Running("gale") &&
            (ex is IOException or TimeoutException or System.ComponentModel.Win32Exception))
        {
            Diagnostics.Write(ex.ToString());
            installer.RollBackLaunch();
            if (state.Manifest.SteamBuild != steam.Build || !installer.IsIntact(state.Manifest, cancel))
                throw new IOException("Обновление отменено. Для запуска нужно восстановить сборку.", ex);
            status("Обновление отменено. Запускаем прежнюю сборку…", 100);
            await GameEnvironment.LaunchAsync(gale, paths.Name, paths.Live, steam.Path, cancel);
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
