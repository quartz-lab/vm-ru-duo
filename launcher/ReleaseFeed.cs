using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text.Json;

namespace Duo;

internal sealed record ReleaseAsset(string Name, Uri Url, string Sha256);
internal sealed record ReleaseInfo(Manifest Manifest, ReleaseAsset? Payload, ReleaseAsset? Launcher,
    Version? LauncherVersion, string? LocalPayload, string? Notice);

internal sealed class ReleaseFeed
{
    internal const string Repository = "quartz-lab/vm-ru-duo";
    internal static readonly HttpClient Http = CreateClient();
    private readonly string cache;

    internal ReleaseFeed(string cache) => this.cache = cache;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(7)
        }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("VM-RU-Duo/1");
        return client;
    }

    internal async Task<ReleaseInfo> GetAsync(Manifest? installed, string? testRelease, bool offline,
        CancellationToken cancel)
    {
        if (testRelease is not null && !offline)
        {
            using var file = File.OpenRead(Path.Combine(testRelease, "manifest.json"));
            var manifest = Storage.Read<Manifest>(file);
            Storage.Validate(manifest);
            return new(manifest, null, null, null, Path.Combine(testRelease, "pack.zip"), null);
        }

        if (!offline && testRelease is null)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                using var response = await Http.GetAsync(
                    $"https://api.github.com/repos/{Repository}/releases/latest", deadline.Token);
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(deadline.Token));
                var release = document.RootElement;
                var tag = release.GetProperty("tag_name").GetString()!;
                var info = Asset(release, tag, "manifest.json");
                var path = await CachedAsync(info.Url, info.Sha256, deadline.Token);
                using var file = File.OpenRead(path);
                var manifest = Storage.Read<Manifest>(file);
                if (tag != "v" + manifest.Version)
                    throw new InvalidDataException("Версия манифеста не совпадает с тегом GitHub.");
                var payload = Asset(release, tag, "pack.zip");
                if (payload.Sha256 != manifest.PayloadSha256)
                    throw new InvalidDataException("GitHub вернул несовместимый архив сборки.");
                var launcher = Asset(release, tag, "VM-RU-Duo.exe");
                var versionAsset = Asset(release, tag, "launcher-version.txt");
                var versionPath = await CachedAsync(versionAsset.Url, versionAsset.Sha256, deadline.Token);
                var version = Version.Parse(File.ReadAllText(versionPath).Trim());
                if (installed is not null && Version.Parse(installed.Version) > Version.Parse(manifest.Version))
                    return new(installed, null, null, null, null, "Установленная сборка новее опубликованной.");
                return new(manifest, payload, launcher, version, null, null);
            }
            catch (Exception ex) when (!cancel.IsCancellationRequested &&
                (ex is HttpRequestException or OperationCanceledException or IOException or
                JsonException or InvalidOperationException or FormatException or KeyNotFoundException))
            {
                Diagnostics.Write(ex.ToString());
            }
        }

        if (installed is not null)
            return new(installed, null, null, null, null, "GitHub недоступен. Проверяем установленную сборку.");
        using var embedded = Assembly.GetExecutingAssembly().GetManifestResourceStream("manifest.json")
            ?? throw new IOException("Сборка ещё не опубликована в GitHub, либо GitHub недоступен.");
        var seed = Storage.Read<Manifest>(embedded);
        Storage.Validate(seed);
        return new(seed, null, null, null, null, "GitHub недоступен. Используем сборку из лаунчера.");
    }

    private static ReleaseAsset Asset(JsonElement release, string tag, string name)
    {
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name) continue;
            var digest = asset.GetProperty("digest").GetString() ?? "";
            var url = $"https://github.com/{Repository}/releases/download/{tag}/{name}";
            if (asset.GetProperty("browser_download_url").GetString() != url ||
                digest.Length != 71 || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !digest[7..].All(Uri.IsHexDigit))
                break;
            return new(name, new Uri(url), digest[7..].ToLowerInvariant());
        }
        throw new InvalidDataException($"В релизе отсутствует проверяемый файл {name}.");
    }

    internal async Task<string> PayloadAsync(ReleaseInfo release, CancellationToken cancel)
    {
        var hash = release.Manifest.PayloadSha256;
        if (release.LocalPayload is string local)
        {
            if (Storage.Hash(local) != hash) throw new InvalidDataException("Повреждён тестовый архив сборки.");
            return local;
        }
        if (release.Payload is ReleaseAsset asset) return await CachedAsync(asset.Url, hash, cancel);
        var cached = CachedPath(hash);
        if (File.Exists(cached) && Storage.Hash(cached) == hash) return cached;
        using var seed = Assembly.GetExecutingAssembly().GetManifestResourceStream("pack.zip");
        if (seed is null || Storage.Hash(seed) != hash)
            throw new IOException("Для восстановления этой сборки нужно подключение к GitHub.");
        seed.Position = 0;
        return await StoreAsync(seed, hash, cancel);
    }

    internal async Task<string> CachedAsync(Uri url, string hash, CancellationToken cancel)
    {
        var path = CachedPath(hash);
        if (File.Exists(path) && Storage.Hash(path) == hash) return path;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        return await StoreAsync(stream, hash, deadline.Token);
    }

    private string CachedPath(string hash) => Path.Combine(cache, hash);

    private async Task<string> StoreAsync(Stream stream, string hash, CancellationToken cancel)
    {
        Directory.CreateDirectory(cache);
        var path = CachedPath(hash);
        var partial = path + ".partial";
        try
        {
            using (var file = File.Create(partial))
                await stream.CopyToAsync(file, cancel);
            if (Storage.Hash(partial) != hash)
                throw new InvalidDataException("Контрольная сумма загруженного файла не совпала.");
            File.Move(partial, path, overwrite: true);
            return path;
        }
        finally { File.Delete(partial); }
    }
}

internal static class Diagnostics
{
    internal static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VM-RU Duo");

    internal static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(Root);
            var path = Path.Combine(Root, "launcher.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                File.Move(path, path + ".old", overwrite: true);
            File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
