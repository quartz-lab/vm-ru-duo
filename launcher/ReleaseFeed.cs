using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace Duo;

internal sealed record ReleaseAsset(string Name, Uri Url, string Sha256, long? SizeBytes);
internal sealed record ReleaseInfo(Manifest Manifest, ReleaseAsset? Payload, ReleaseAsset? Launcher,
    Version? LauncherVersion, string? LocalPayload, string? Notice);
internal sealed class PackageDownloadException(string name, Exception cause) :
    IOException($"Пакет «{name}»: {cause.Message}", cause)
{
    internal bool NetworkFailure => InnerException is HttpRequestException or HttpIOException or TimeoutException;
}

internal sealed class ReleaseFeed
{
    internal const string Repository = "quartz-lab/vm-ru-duo";
    private const int Attempts = 5;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(25);
    private static readonly HttpClient Http = CreateClient();
    private readonly string cache;
    private readonly string? galeData;

    internal ReleaseFeed(string cache, string? galeData = null) =>
        (this.cache, this.galeData) = (cache, galeData);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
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
                using var document = await GetLatestAsync(cancel);
                var release = document.RootElement;
                var tag = release.GetProperty("tag_name").GetString()!;
                var info = Asset(release, tag, "manifest.json");
                var path = await CachedAsync(info, cancel);
                using var file = File.OpenRead(path);
                var manifest = Storage.Read<Manifest>(file);
                if (tag != "v" + manifest.Version)
                    throw new InvalidDataException("Версия манифеста не совпадает с тегом GitHub.");
                var payload = Asset(release, tag, "pack.zip");
                if (payload.Sha256 != manifest.PayloadSha256)
                    throw new InvalidDataException("GitHub вернул несовместимый архив сборки.");
                var launcher = Asset(release, tag, "VM-RU-Duo.exe");
                var versionAsset = Asset(release, tag, "launcher-version.txt");
                var versionPath = await CachedAsync(versionAsset, cancel);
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

    private static async Task<JsonDocument> GetLatestAsync(CancellationToken cancel)
    {
        var url = $"https://api.github.com/repos/{Repository}/releases/latest";
        for (var attempt = 1; ; attempt++)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                using var response = await Http.GetAsync(url, deadline.Token);
                EnsureResponse(response);
                return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token));
            }
            catch (Exception ex) when (!cancel.IsCancellationRequested &&
                (ex is OperationCanceledException || IsTransient(ex)))
            {
                Diagnostics.Write($"GitHub releases/latest · попытка {attempt}/{Attempts} · {ex.Message}");
                if (attempt == Attempts) throw;
                await RetryAsync(attempt, ex, cancel);
            }
        }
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
            return new(name, new Uri(url), digest[7..].ToLowerInvariant(), asset.GetProperty("size").GetInt64());
        }
        throw new InvalidDataException($"В релизе отсутствует проверяемый файл {name}.");
    }

    internal async Task<string> PayloadAsync(ReleaseInfo release, CancellationToken cancel,
        Action<long, long?, int>? progress = null)
    {
        var hash = release.Manifest.PayloadSha256;
        if (release.LocalPayload is string local)
        {
            if (File.Exists(local) && Storage.Hash(local) == hash)
                return ReportLocal("pack.zip", local, "локальный релиз", progress);
            throw new PackageDownloadException("pack.zip", new IOException("Повреждён тестовый архив сборки."));
        }
        var cached = CachedPath(hash);
        if (File.Exists(cached) && Storage.Hash(cached) == hash)
            return ReportLocal("pack.zip", cached, "кэш лаунчера", progress);
        using var seed = Assembly.GetExecutingAssembly().GetManifestResourceStream("pack.zip");
        if (seed is null || Storage.Hash(seed) != hash)
        {
            if (release.Payload is ReleaseAsset asset) return await CachedAsync(asset, cancel, progress);
            throw new PackageDownloadException("pack.zip",
                new IOException("Для восстановления этой сборки нужно подключение к GitHub."));
        }
        Directory.CreateDirectory(cache);
        seed.Position = 0;
        var temporary = cached + ".tmp";
        try
        {
            using (var file = File.Create(temporary)) await seed.CopyToAsync(file, cancel);
            File.Move(temporary, cached, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return ReportLocal("pack.zip", cached, "встроенный архив", progress);
    }

    internal async Task<string> CachedAsync(ReleaseAsset asset, CancellationToken cancel,
        Action<long, long?, int>? progress = null, bool useGale = false)
    {
        try
        {
            return await DownloadAsync(asset, progress, useGale, cancel);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException
            or TimeoutException or UnauthorizedAccessException)
        {
            Diagnostics.Write($"{asset.Name} · {asset.Url} · окончательная ошибка · {ex.Message}");
            throw new PackageDownloadException(asset.Name, ex);
        }
    }

    private string CachedPath(string hash) => Path.Combine(cache, hash);

    private async Task<string> DownloadAsync(ReleaseAsset asset, Action<long, long?, int>? progress,
        bool useGale, CancellationToken cancel)
    {
        Directory.CreateDirectory(cache);
        var path = CachedPath(asset.Sha256);
        var partial = path + ".partial";
        if (File.Exists(path) && Storage.Hash(path) == asset.Sha256)
            return ReportLocal(asset.Name, path, "кэш лаунчера", progress);
        if (useGale && TryGale(asset, path))
            return ReportLocal(asset.Name, path, "кэш Gale", progress);

        for (var attempt = 1; ; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            var offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (offset > 0 && asset.SizeBytes is long size && offset >= size)
            {
                if (offset == size && Storage.Hash(partial) == asset.Sha256)
                {
                    File.Move(partial, path, overwrite: true);
                    return ReportLocal(asset.Name, path, "проверенный .partial", progress);
                }
                Diagnostics.Write($"{asset.Name} · .partial отклонён, размер {offset} байт");
                File.Delete(partial);
                offset = 0;
            }
            progress?.Invoke(offset, asset.SizeBytes, 0);
            Diagnostics.Write($"{asset.Name} · {asset.Url} · начало {attempt}/{Attempts} · " +
                $"размер {asset.SizeBytes?.ToString() ?? "неизвестен"} байт · смещение {offset} байт");
            try
            {
                await TransferAsync(asset, partial, offset, progress, cancel);
                if (Storage.Hash(partial) != asset.Sha256)
                    throw new InvalidDataException("Контрольная сумма SHA-256 не совпала.");
                File.Move(partial, path, overwrite: true);
                Diagnostics.Write($"{asset.Name} · завершён, SHA-256 подтверждена · {new FileInfo(path).Length} байт");
                return path;
            }
            catch (Exception ex) when (IsTransient(ex) || ex is InvalidDataException)
            {
                if (ex is InvalidDataException)
                {
                    File.Delete(partial);
                    progress?.Invoke(0, asset.SizeBytes, 0);
                }
                cancel.ThrowIfCancellationRequested();
                if (attempt == Attempts) throw;
                Diagnostics.Write($"{asset.Name} · попытка {attempt}/{Attempts} · {ex.Message} · повтор");
                await RetryAsync(attempt, ex, cancel);
            }
        }
    }

    private static async Task TransferAsync(ReleaseAsset asset, string partial, long offset,
        Action<long, long?, int>? progress, CancellationToken cancel)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        idle.CancelAfter(IdleTimeout);
        using var request = new HttpRequestMessage(HttpMethod.Get, asset.Url);
        request.Headers.AcceptEncoding.ParseAdd("identity");
        if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
        try
        {
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, idle.Token);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
                throw new InvalidDataException("Сервер отклонил диапазон HTTP Range. Загрузка начнётся заново.");
            EnsureResponse(response);
            var headers = response.Content.Headers;
            var length = headers.ContentLength;
            long? total;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = headers.ContentRange;
                if (offset == 0 || range?.Unit != "bytes" || range.From != offset || range.Length is not long full ||
                    full <= offset || range.To != full - 1 || (length.HasValue && length != full - offset))
                    throw new InvalidDataException("Сервер вернул неверный диапазон HTTP Range.");
                total = full;
            }
            else
            {
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new InvalidDataException($"Неожиданный ответ HTTP {(int)response.StatusCode}.");
                offset = 0;
                total = length;
            }
            if (headers.ContentEncoding.Any(encoding => encoding != "identity") ||
                asset.SizeBytes is long expected && total.HasValue && total != expected)
                throw new InvalidDataException("Сервер вернул архив в неожиданном формате или с другим размером.");
            total ??= asset.SizeBytes;
            Diagnostics.Write($"{asset.Name} · HTTP {(int)response.StatusCode} от {response.RequestMessage?.RequestUri?.Host}" +
                $" · размер {total?.ToString() ?? "неизвестен"} байт · смещение {offset} байт");
            progress?.Invoke(offset, total, 0);
            await using var stream = await response.Content.ReadAsStreamAsync(idle.Token);
            await using var file = new FileStream(partial, offset == 0 ? FileMode.Create : FileMode.Append,
                FileAccess.Write, FileShare.Read, 128 * 1024, FileOptions.Asynchronous);
            var buffer = new byte[128 * 1024];
            var bytes = offset;
            var time = Stopwatch.StartNew();
            while (true)
            {
                idle.CancelAfter(IdleTimeout);
                int count;
                try { count = await stream.ReadAsync(buffer, idle.Token); }
                catch (IOException ex)
                {
                    idle.Token.ThrowIfCancellationRequested();
                    throw new HttpRequestException("Соединение прервалось при получении архива.", ex);
                }
                idle.CancelAfter(Timeout.InfiniteTimeSpan);
                if (count == 0) break;
                bytes += count;
                if (bytes > total) throw new InvalidDataException("Получено больше байт, чем указано в размере архива.");
                await file.WriteAsync(buffer.AsMemory(0, count), cancel);
                progress?.Invoke(bytes, total, count);
            }
            if (bytes < total) throw new HttpIOException(HttpRequestError.ResponseEnded, "Архив получен не полностью.");
            progress?.Invoke(bytes, bytes, 0);
            Diagnostics.Write($"{asset.Name} · получено {bytes - offset} байт за {time.Elapsed.TotalSeconds:F2} с" +
                $" · {(bytes - offset) / Math.Max(0.001, time.Elapsed.TotalSeconds) / 1_000_000:F2} МБ/с");
        }
        catch (OperationCanceledException ex) when (!cancel.IsCancellationRequested)
        {
            throw new TimeoutException(idle.IsCancellationRequested
                ? "Сервер не присылал данные 25 секунд."
                : "Не удалось вовремя соединиться с сервером.", ex);
        }
    }

    private static void EnsureResponse(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        var error = new HttpRequestException($"Сервер вернул HTTP {(int)response.StatusCode} {response.ReasonPhrase}.",
            null, response.StatusCode);
        var retry = response.Headers.RetryAfter;
        if (retry is not null) error.Data["RetryAfter"] = retry.Delta ?? retry.Date - DateTimeOffset.UtcNow;
        throw error;
    }

    private static bool IsTransient(Exception error) => error is TimeoutException or HttpIOException ||
        error is HttpRequestException http && (http.StatusCode is null or HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests || (int?)http.StatusCode >= 500 || http.Data.Contains("RetryAfter"));

    private static Task RetryAsync(int attempt, Exception error, CancellationToken cancel)
    {
        var delay = TimeSpan.FromSeconds(1 << (attempt - 1)) + TimeSpan.FromMilliseconds(Random.Shared.Next(250));
        if (error.Data["RetryAfter"] is TimeSpan retry && retry > delay)
            delay = TimeSpan.FromSeconds(Math.Min(retry.TotalSeconds, 30));
        return Task.Delay(delay, cancel);
    }

    private bool TryGale(ReleaseAsset asset, string path)
    {
        if (galeData is null) return false;
        var hash = asset.Sha256;
        var http = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "com.kesomannen.gale", "http", "content-v2", "sha256", hash[..2], hash[2..4], hash[4..]);
        var temporary = path + ".tmp";
        if (asset.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
        foreach (var source in new[] { http, Path.Combine(galeData, "cache", asset.Name + ".zip") })
        {
            if (!File.Exists(source)) continue;
            try
            {
                File.Copy(source, temporary, overwrite: true);
                if (Storage.Hash(temporary) != hash)
                {
                    Diagnostics.Write($"{asset.Name} · кэш Gale · SHA-256 не совпала · {source}");
                    continue;
                }
                File.Move(temporary, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Diagnostics.Write($"{asset.Name} · кэш Gale · {ex.Message}");
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Diagnostics.Write($"{asset.Name} · кэш Gale · {ex.Message}"); }
            }
        }
        return false;
    }

    private static string ReportLocal(string name, string path, string source, Action<long, long?, int>? progress)
    {
        var bytes = new FileInfo(path).Length;
        Diagnostics.Write($"{name} · {source} · завершён, SHA-256 подтверждена · {bytes} байт");
        progress?.Invoke(bytes, bytes, 0);
        return path;
    }
}

internal static class Diagnostics
{
    private static readonly object LogLock = new();
    internal static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VM-RU Duo");

    internal static void Write(string message)
    {
        lock (LogLock)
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
