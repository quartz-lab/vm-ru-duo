using System.Reflection;
using System.Diagnostics;

namespace Duo;

internal sealed record InstalledLauncher(string Version, string Sha256);
internal sealed record UpdateRequest(int Parent, string Previous, string Version, string Sha256);

internal static class LauncherUpdate
{
    internal static Version Current
    {
        get
        {
            var version = Assembly.GetExecutingAssembly().GetName().Version!;
            return new(version.Major, version.Minor, version.Build);
        }
    }

    private static string AppRoot => Path.Combine(Diagnostics.Root, "app");
    private static string Active => Path.Combine(AppRoot, "active.json");
    private static string Executable(Version version) => Path.Combine(AppRoot, version.ToString(), "VM-RU-Duo.exe");

    internal static bool Redirect()
    {
        try
        {
            var saved = Storage.ReadIfPresent<InstalledLauncher>(Active);
            if (saved is null || !Version.TryParse(saved.Version, out var version) || version <= Current)
                return false;
            var path = Executable(version);
            if (!File.Exists(path) || Storage.Hash(path) != saved.Sha256) return false;
            using var process = GameEnvironment.Start(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
            or System.ComponentModel.Win32Exception)
        {
            Diagnostics.Write(ex.ToString());
            return false;
        }
    }

    internal static async Task BeginAsync(LauncherRelease release, Action<string, int?> status,
        CancellationToken cancel)
    {
        var asset = release.Asset ?? throw new IOException("Файл обновления отсутствует в релизе.");
        if (release.Version <= Current) throw new IOException("Лаунчер уже обновлён.");
        var staging = Path.Combine(AppRoot, "downloads");
        var feed = new ReleaseFeed(staging);
        status("Загружаем обновление лаунчера…", 0);
        var downloaded = await feed.CachedAsync(asset, cancel, (bytes, total, _) =>
            status($"Обновление лаунчера · {bytes / 1_000_000d:0.0} МБ",
                total > 0 ? (int)Math.Clamp(bytes * 100d / total.Value, 0, 100) : null));
        cancel.ThrowIfCancellationRequested();
        var token = Guid.NewGuid().ToString("N");
        var helper = Signal(token, "exe");
        File.Copy(downloaded, helper);
        try
        {
            if (Storage.Hash(helper, cancel) != asset.Sha256)
                throw new IOException("Не совпала контрольная сумма обновления.");
            Storage.Write(Signal(token, "json"), new UpdateRequest(Environment.ProcessId,
                Environment.ProcessPath!, release.Version.ToString(), asset.Sha256));
            using var process = GameEnvironment.Start(helper, "--apply-update", token);
            Diagnostics.Write($"Запущен процесс установки лаунчера {release.Version}, PID {process.Id}.");
        }
        catch
        {
            File.Delete(Signal(token, "json"));
            File.Delete(helper);
            throw;
        }
    }

    internal static int Apply(string token)
    {
        if (!ValidToken(token) || !Storage.Paths.Equals(Environment.ProcessPath, Signal(token, "exe"))) return 2;
        var requestPath = Signal(token, "json");
        var request = Storage.ReadIfPresent<UpdateRequest>(requestPath);
        if (request is null) return 2;
        try
        {
            Process? parent = null;
            try { parent = Process.GetProcessById(request.Parent); }
            catch (ArgumentException) { }
            using (parent)
                if (parent is not null && !parent.WaitForExit(30_000))
                    throw new TimeoutException("Предыдущий лаунчер не завершился.");
            if (Current.ToString() != request.Version || Storage.Hash(Environment.ProcessPath!) != request.Sha256)
                throw new InvalidDataException("Установщик не прошёл проверку версии и SHA-256.");
            using var updateLock = new FileStream(Path.Combine(AppRoot, "update.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var active = Storage.ReadIfPresent<InstalledLauncher>(Active);
            if (active is not null && Version.TryParse(active.Version, out var newer) && newer > Current)
                throw new IOException("Уже установлена более новая версия лаунчера.");
            var destination = Executable(Current);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temporary = destination + "." + token + ".tmp";
            try
            {
                if (!File.Exists(destination) || Storage.Hash(destination) != request.Sha256)
                {
                    File.Copy(Environment.ProcessPath!, temporary);
                    if (Storage.Hash(temporary) != request.Sha256)
                        throw new IOException("Установленный EXE не прошёл проверку SHA-256.");
                    File.Move(temporary, destination, overwrite: true);
                }
            }
            finally { File.Delete(temporary); }
            using var updated = GameEnvironment.Start(destination, "--updated", token);
            try
            {
                var elapsed = Stopwatch.StartNew();
                while (elapsed.Elapsed < TimeSpan.FromSeconds(35) && !updated.HasExited)
                {
                    if (File.Exists(Signal(token, "ready")))
                    {
                        Storage.Write(Active, new InstalledLauncher(request.Version, request.Sha256));
                        Diagnostics.Write($"Лаунчер обновлён до {Current} и открыт.");
                        return 0;
                    }
                    Thread.Sleep(150);
                }
                throw new IOException("Новая версия не открыла окно.");
            }
            catch
            {
                if (!updated.HasExited) updated.Kill();
                throw;
            }
        }
        catch (Exception ex)
        {
            Diagnostics.Error($"Обновление лаунчера не установлено: {ex.Message}");
            using var previous = GameEnvironment.Start(request.Previous, "--previous");
            return 1;
        }
        finally
        {
            File.Delete(Signal(token, "ready"));
            File.Delete(requestPath);
        }
    }

    internal static void MarkShown(string token)
    {
        if (!ValidToken(token) || !Storage.Paths.Equals(Environment.ProcessPath, Executable(Current))) return;
        File.WriteAllText(Signal(token, "ready"), "");
    }

    // The 1.0.1 launcher uses this handshake when moving to the first interactive updater.

    internal static async Task<bool> TryAsync(ReleaseInfo release, ReleaseFeed feed,
        Action<string, int?> status, CancellationToken cancel, string? testProfile)
    {
        if (release.Launcher is not ReleaseAsset asset || release.LauncherVersion is not Version version ||
            version <= Current) return false;
        status("Обновляем лаунчер…", null);
        var path = Executable(version);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path) || Storage.Hash(path) != asset.Sha256)
        {
            var download = await feed.CachedAsync(asset, cancel);
            File.Copy(download, path + ".tmp", overwrite: true);
            File.Move(path + ".tmp", path, overwrite: true);
        }

        var token = Guid.NewGuid().ToString("N");
        var arguments = testProfile is null ? new[] { "--resume-update", token } :
            new[] { "--resume-update", token, "--test", testProfile, ".", "public" };
        using var updated = GameEnvironment.Start(path, arguments);
        var deadline = DateTime.UtcNow.AddSeconds(35);
        try
        {
            while (!updated.HasExited && DateTime.UtcNow < deadline)
            {
                if (File.Exists(Signal(token, "ready")))
                {
                    if (File.ReadAllText(Signal(token, "ready")) != version.ToString())
                        throw new IOException("Версия нового лаунчера отличается от версии релиза.");
                    Storage.Write(Active, new InstalledLauncher(version.ToString(), asset.Sha256));
                    File.WriteAllText(Signal(token, "go"), "");
                    Diagnostics.Write($"Лаунчер обновлён с {Current} до {version}");
                    return true;
                }
                await Task.Delay(150, cancel);
            }
            throw new IOException("Обновлённый лаунчер не запустился.");
        }
        finally { File.Delete(Signal(token, "ready")); }
    }

    internal static bool Resume(string token)
    {
        if (!ValidToken(token) ||
            !Storage.Paths.Equals(Environment.ProcessPath, Executable(Current)))
            return false;
        var ready = Signal(token, "ready");
        var go = Signal(token, "go");
        try
        {
            File.WriteAllText(ready, Current.ToString());
            var deadline = DateTime.UtcNow.AddSeconds(40);
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(go))
                {
                    File.Delete(go);
                    return true;
                }
                Thread.Sleep(150);
            }
            return false;
        }
        finally { File.Delete(ready); }
    }

    private static string Signal(string token, string type) => Path.Combine(AppRoot, token + "." + type);
    private static bool ValidToken(string token) => Guid.TryParseExact(token, "N", out _);
}
