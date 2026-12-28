using System.Reflection;

namespace Duo;

internal sealed record InstalledLauncher(string Version, string Sha256);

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
            var download = await feed.CachedAsync(asset.Url, asset.Sha256, cancel);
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
        if (!Guid.TryParseExact(token, "N", out _) ||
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
}
