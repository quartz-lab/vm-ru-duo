using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Duo;

internal sealed record SteamGame(string Path, string Build);

internal static partial class GameEnvironment
{
    internal static readonly string GaleRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "com.kesomannen.gale");
    internal static string Database => Path.Combine(GaleRoot, "data.sqlite3");
    internal static string GaleLog => Path.Combine(GaleRoot, "latest.log");
    private const string GaleVersion = "1.24.0";
    private const string GaleMsi = "https://github.com/Kesomannen/gale/releases/download/1.24.0/Gale_1.24.0_x64_en-US.msi";
    private const string GaleHash = "3e721f6f6b03e318a5b72730290c4e4d11752bff9c7ddafbe5553f7bae7742bc";

    internal static bool Running(string image)
    {
        var matches = Process.GetProcessesByName(image);
        foreach (var process in matches) process.Dispose();
        return matches.Length > 0;
    }

    internal static void EnsureClosed()
    {
        if (Running("valheim") || Running("valheim_server"))
            throw new IOException("Закройте Valheim и локальный сервер, затем нажмите «Играть».");
        if (Running("gale"))
            throw new IOException("Закройте Gale, затем нажмите «Играть».");
    }

    internal static async Task<string> EnsureGaleAsync(ReleaseFeed feed, Action<string, int?> status,
        CancellationToken cancel)
    {
        var gale = FindGale();
        if (gale is null)
        {
            status("Загружаем Gale 1.24.0…", null);
            var file = await feed.CachedAsync(new ReleaseAsset("Gale 1.24.0", new Uri(GaleMsi), GaleHash, null), cancel);
            var installer = Path.Combine(Diagnostics.Root, "Gale-1.24.0.msi");
            File.Copy(file, installer, overwrite: true);
            status("Устанавливаем Gale…", null);
            using var install = Start(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                "/i", installer, "/passive", "/norestart", "ALLUSERS=2", "MSIINSTALLPERUSER=1", "LAUNCHAPP=0");
            await install.WaitForExitAsync(cancel);
            gale = FindGale();
            if (install.ExitCode is not (0 or 3010) || gale is null)
                throw new IOException("Не удалось установить Gale 1.24.0. Проверьте, завершился ли установщик.");
        }
        var version = FileVersionInfo.GetVersionInfo(gale).ProductVersion;
        if (version != GaleVersion)
            throw new IOException($"Обнаружен Gale {version}. Для этой сборки нужен Gale {GaleVersion}.");

        if (!File.Exists(Database))
        {
            status("Подготавливаем Gale…", null);
            await GaleAsync(gale, cancel, "--game", "valheim", "--no-gui");
            if (!File.Exists(Database)) throw new IOException("Gale не создал базу профилей.");
        }
        return gale;
    }

    private static string? FindGale()
    {
        var possible = new List<string?>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Gale", "gale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Gale", "gale.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Gale", "gale.exe")
        };
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using var apps = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            if (apps is null) continue;
            foreach (var key in apps.GetSubKeyNames())
            {
                using var app = apps.OpenSubKey(key);
                if (app?.GetValue("DisplayName") as string != "Gale") continue;
                if (app.GetValue("InstallLocation") is string directory)
                    possible.Add(Path.Combine(directory, "gale.exe"));
            }
        }
        return possible.FirstOrDefault(File.Exists);
    }

    internal static SteamGame FindGame(GaleEnvironment settings)
    {
        if (settings.Platform is not (null or "steam" or "Steam"))
            throw new IOException("Выберите Steam как платформу Valheim в Gale.");
        var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string ??
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        var roots = new HashSet<string>(Storage.Paths) { Path.GetFullPath(steam) };
        var libraries = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(libraries))
            foreach (Match match in VdfPath().Matches(File.ReadAllText(libraries)))
                roots.Add(Path.GetFullPath(match.Groups[1].Value.Replace(@"\\", @"\")));

        foreach (var root in roots)
        {
            var acf = Path.Combine(root, "steamapps", "appmanifest_892970.acf");
            if (!File.Exists(acf)) continue;
            var contents = File.ReadAllText(acf);
            var install = VdfValue("installdir", contents);
            if (install is null || install.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                install is "." or "..") continue;
            var path = Path.Combine(root, "steamapps", "common", install);
            if (settings.GamePath is string chosen && !Storage.Paths.Equals(Path.GetFullPath(chosen), path))
                continue;
            if (!File.Exists(Path.Combine(path, "valheim.exe"))) continue;
            var build = VdfValue("buildid", contents);
            if (build is not null) return new(path, build);
        }
        throw new IOException("Valheim не найден в библиотеках Steam. Проверьте установку игры и путь в Gale.");
    }

    private static string? VdfValue(string key, string text)
    {
        var match = Regex.Match(text, "\"" + key + "\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    internal static async Task LaunchAsync(string gale, string profile, string profilePath, string gamePath,
        CancellationToken cancel)
    {
        EnsureClosed();
        var log = Path.Combine(profilePath, "BepInEx", "LogOutput.log");
        var started = DateTime.UtcNow;
        await GaleAsync(gale, cancel, "--game", "valheim", "--profile", profile, "--launch", "--no-gui");
        var until = DateTime.UtcNow.AddSeconds(100);
        while (DateTime.UtcNow < until)
        {
            cancel.ThrowIfCancellationRequested();
            if (IsExpectedGame(gamePath) && Booted(log, started))
                return;
            await Task.Delay(350, cancel);
        }
        throw new IOException("Gale не подтвердил запуск Valheim с модами. Проверьте журнал Gale.");
    }

    private static bool Booted(string log, DateTime started)
    {
        if (!File.Exists(log) || File.GetLastWriteTimeUtc(log) < started) return false;
        try
        {
            using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 256_000) stream.Seek(-256_000, SeekOrigin.End);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Contains("Chainloader startup complete", StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
    }

    private static bool IsExpectedGame(string directory)
    {
        var result = false;
        foreach (var process in Process.GetProcessesByName("valheim"))
        {
            using (process)
            {
                try
                {
                    if (Storage.Paths.Equals(process.MainModule?.FileName, Path.Combine(directory, "valheim.exe")))
                        result = true;
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        return result;
    }

    private static async Task GaleAsync(string gale, CancellationToken cancel, params string[] arguments)
    {
        using var process = Start(gale, arguments);
        await process.WaitForExitAsync(cancel).WaitAsync(TimeSpan.FromSeconds(60), cancel);
        if (process.ExitCode != 0)
            throw new IOException($"Gale завершился с кодом {process.ExitCode}. Журнал: {GaleLog}");
    }

    internal static Process Start(string path, params string[] args)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new IOException($"Не удалось запустить {Path.GetFileName(path)}.");
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPath();
}
