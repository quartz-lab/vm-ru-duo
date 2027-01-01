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

    internal static async Task<string> EnsureGaleAsync(ReleaseFeed feed, Action<LauncherStatus> status,
        CancellationToken cancel)
    {
        var gale = FindGale();
        if (gale is null)
        {
            var asset = new ReleaseAsset("Gale 1.24.0", new Uri(GaleMsi), GaleHash, null);
            var file = await feed.DownloadWithStatusAsync(asset, "Загрузка Gale 1.24.0", status, cancel);
            var installer = Path.Combine(Diagnostics.Root, "Gale-1.24.0.msi");
            File.Copy(file, installer, overwrite: true);
            status(new("Устанавливаем Gale…"));
            var exitCode = await RunProcessAsync(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                TimeSpan.FromMinutes(3), cancel, "/i", installer, "/passive", "/norestart",
                "ALLUSERS=2", "MSIINSTALLPERUSER=1", "LAUNCHAPP=0");
            gale = FindGale();
            if (exitCode is not (0 or 3010) || gale is null)
                throw new IOException($"Не удалось установить Gale 1.24.0. Код установщика: {exitCode}.");
        }
        var version = FileVersionInfo.GetVersionInfo(gale).ProductVersion;
        if (version != GaleVersion)
            throw new IOException($"Обнаружен Gale {version}. Для этой сборки нужен Gale {GaleVersion}.");
        Diagnostics.Write($"Обнаружен Gale {version}: {gale}");

        if (!File.Exists(Database))
        {
            status(new("Подготавливаем Gale…"));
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
        Action<LauncherStatus> status, CancellationToken cancel)
    {
        EnsureClosed();
        var log = Path.Combine(profilePath, "BepInEx", "LogOutput.log");
        var started = DateTime.UtcNow;
        await GaleAsync(gale, cancel, "--game", "valheim", "--profile", profile, "--launch", "--no-gui");
        var elapsed = Stopwatch.StartNew();
        var wasRunning = false;
        using var output = new GameLog(log, started);
        while (elapsed.Elapsed < TimeSpan.FromMinutes(3))
        {
            cancel.ThrowIfCancellationRequested();
            var running = IsExpectedGame(gamePath);
            if (output.Read() && running) return;
            if (wasRunning && !running)
                throw new IOException("Valheim завершился до загрузки модов. Подробности в журнале.");
            if (!wasRunning && running)
                status(new("Valheim запущен · ждём загрузки модов BepInEx…"));
            if (!wasRunning && elapsed.Elapsed > TimeSpan.FromSeconds(45))
                throw new IOException("Steam не запустил Valheim за 45 секунд. Подробности в журнале.");
            wasRunning |= running;
            await Task.Delay(350, cancel);
        }
        throw new IOException("Valheim не подтвердил загрузку модов за 3 минуты. Подробности в журнале.");
    }

    private sealed class GameLog(string path, DateTime started) : IDisposable
    {
        private StreamReader? reader;
        private bool loaded;

        internal bool Read()
        {
            try
            {
                if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < started) return false;
                reader ??= new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete));
                for (var index = 0; index < 250 && reader.ReadLine() is string line; index++)
                {
                    if (line.Contains("Chainloader startup complete", StringComparison.OrdinalIgnoreCase)) loaded = true;
                    if (line.StartsWith("[Error")) Diagnostics.Error("BepInEx · " + line);
                    else if (line.StartsWith("[Warning")) Diagnostics.Warn("BepInEx · " + line);
                    else if (line.Contains(":   BepInEx]")) Diagnostics.Write("BepInEx · " + line);
                }
            }
            catch (IOException) { }
            return loaded;
        }

        public void Dispose() => reader?.Dispose();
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
        var start = DateTime.UtcNow;
        try
        {
            var result = await RunProcessAsync(gale, TimeSpan.FromSeconds(30), cancel, arguments);
            if (result != 0) throw new IOException($"Gale завершился с кодом {result}. Журнал: {GaleLog}");
        }
        finally
        {
            try
            {
                if (File.Exists(GaleLog) && File.GetLastWriteTimeUtc(GaleLog) >= start)
                    foreach (var line in File.ReadLines(GaleLog).TakeLast(60))
                    {
                        if (line.Contains("command=") || line.Contains("args:")) continue;
                        if (line.Contains(" ERROR ")) Diagnostics.Error("Gale · " + line);
                        else if (line.Contains(" WARN ")) Diagnostics.Warn("Gale · " + line);
                        else if (line.Contains("gale::profile::launch")) Diagnostics.Write("Gale · " + line);
                    }
            }
            catch (IOException ex) { Diagnostics.Warn("Журнал Gale: " + ex.Message); }
        }
    }

    private static async Task<int> RunProcessAsync(string path, TimeSpan limit, CancellationToken cancel,
        params string[] args)
    {
        var info = StartInfo(path, args);
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        var name = Path.GetFileName(path);
        Diagnostics.Write($"> {name} {string.Join(" ", args.Select(arg => arg.Contains(' ') ? $"\"{arg}\"" : arg))}");
        // Gale uses its own log. Its child Steam may inherit pipe handles after Gale exits.
        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => { if (e.Data is string line) Diagnostics.Write($"{name} · {line}"); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is string line) Diagnostics.Warn($"{name} · {line}"); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var elapsed = Stopwatch.StartNew();
        try
        {
            while (!process.HasExited)
            {
                if (elapsed.Elapsed > limit) throw new TimeoutException($"{name}: истекло время выполнения.");
                await Task.Delay(120, cancel);
            }
            Diagnostics.Write($"{name} · код выхода {process.ExitCode}.");
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception kill) { Diagnostics.Warn(kill.Message); }
            }
            if (ex is TimeoutException) throw new IOException(ex.Message, ex);
            throw;
        }
    }

    internal static Process Start(string path, params string[] args) =>
        Process.Start(StartInfo(path, args)) ?? throw new IOException($"Не удалось запустить {Path.GetFileName(path)}.");

    private static ProcessStartInfo StartInfo(string path, string[] args)
    {
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex VdfPath();
}
