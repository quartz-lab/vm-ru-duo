using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace Duo;

internal sealed record ReleaseAsset(string Name, Uri Url, string Sha256, long? SizeBytes);
internal sealed record ReleaseInfo(Manifest Manifest, ReleaseAsset? Payload, ReleaseAsset? Launcher,
    Version? LauncherVersion, string? LocalPayload, string? Notice, bool Offline = false);
internal sealed record LauncherRelease(string Tag, string Notes, ReleaseAsset? Asset, Version Version);
internal sealed class PackageDownloadException(string name, Exception cause) :
    IOException($"Пакет «{name}»: {cause.Message}", cause);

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
        CancellationToken cancel, bool includeLauncher = false)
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
                Diagnostics.Write("Проверяем сборку на GitHub Releases.");
                var published = includeLauncher ? await PublishedAsync(null, cancel, includeLauncher: true) :
                    await CurrentPackAsync(cancel);
                var remote = published.Release;
                var manifest = remote.Manifest;
                Diagnostics.Success($"GitHub подтвердил состав сборки {manifest.Version}.");
                if (installed is not null && Version.Parse(installed.Version) > Version.Parse(manifest.Version))
                    return new(installed, null, null, null, null, "Установленная сборка новее опубликованной.");
                return remote;
            }
            catch (Exception ex) when (!cancel.IsCancellationRequested &&
                (ex is HttpRequestException or OperationCanceledException or IOException or
                JsonException or InvalidOperationException or FormatException or KeyNotFoundException))
            {
                Diagnostics.Warn($"Не удалось проверить сборку GitHub: {ex.Message}");
            }
        }

        if (installed is not null)
            return new(installed, null, null, null, null, "Проверяем установленную сборку без GitHub.", offline);
        using var embedded = Assembly.GetExecutingAssembly().GetManifestResourceStream("manifest.json")
            ?? throw new IOException("Сборка ещё не опубликована в GitHub, либо GitHub недоступен.");
        var seed = Storage.Read<Manifest>(embedded);
        Storage.Validate(seed);
        return new(seed, null, null, null, null, "GitHub недоступен. Используем сборку из лаунчера.", offline);
    }

    internal async Task<LauncherRelease> CheckLauncherAsync(CancellationToken cancel)
    {
        Diagnostics.Write("Проверяем стабильный релиз лаунчера на GitHub.");
        using var document = await GetReleaseAsync(null, cancel);
        var release = document.RootElement;
        var tag = release.GetProperty("tag_name").GetString()!;
        var versionAsset = Asset(release, tag, "launcher-version.txt");
        var file = await CachedAsync(versionAsset, cancel);
        var version = Version.Parse(File.ReadAllText(file).Trim());
        var asset = version > LauncherUpdate.Current ? Asset(release, tag, "VM-RU-Duo.exe") : null;
        var notes = release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
        Diagnostics.Write($"GitHub: сборка {tag}, лаунчер {version}; установлен {LauncherUpdate.Current}.");
        return new(tag, notes, asset, version);
    }

    internal async Task<PublishedPack> CurrentPackAsync(CancellationToken cancel)
    {
        var channel = await ReadChannelAsync(cancel);
        return await PublishedAsync(channel?.Current, cancel);
    }

    internal static async Task<PackChannel?> ReadChannelAsync(CancellationToken cancel)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var url = $"https://api.github.com/repos/{Repository}/contents/{PackChannel.FileName}?ref={PackChannel.Branch}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/vnd.github.raw+json");
        request.Headers.CacheControl = new() { NoCache = true };
        using var response = await Http.SendAsync(request, deadline.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        EnsureResponse(response);
        using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
        var channel = await JsonSerializer.DeserializeAsync<PackChannel>(stream, Storage.Json, deadline.Token)
            ?? throw new InvalidDataException("Канал сборок пуст.");
        channel.Validate();
        return channel;
    }

    internal async Task<PublishedPack> PublishedAsync(string? tag, CancellationToken cancel, bool includeLauncher = false)
    {
        using var document = await GetReleaseAsync(tag, cancel);
        var release = document.RootElement;
        tag = release.GetProperty("tag_name").GetString()!;
        var manifestAsset = Asset(release, tag, "manifest.json");
        var path = await CachedAsync(manifestAsset, cancel);
        using var file = File.OpenRead(path);
        var manifest = Storage.Read<Manifest>(file);
        Storage.Validate(manifest);
        if (PackChannel.VersionOf(tag) != manifest.Version)
            throw new InvalidDataException("Версия манифеста не совпадает с тегом GitHub.");
        var payload = Asset(release, tag, "pack.zip");
        if (payload.Sha256 != manifest.PayloadSha256 || manifest.PayloadSizeBytes is long bytes && bytes != payload.SizeBytes)
            throw new InvalidDataException("GitHub вернул несовместимый архив сборки.");
        ReleaseAsset? launcher = null;
        Version? version = null;
        if (includeLauncher)
        {
            launcher = Asset(release, tag, "VM-RU-Duo.exe");
            var versionPath = await CachedAsync(Asset(release, tag, "launcher-version.txt"), cancel);
            version = Version.Parse(File.ReadAllText(versionPath).Trim());
        }
        var notes = release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "";
        return new(tag, notes, new(manifest, payload, launcher, version, null, null), manifestAsset.Sha256);
    }

    private static async Task<JsonDocument> GetReleaseAsync(string? requestedTag, CancellationToken cancel)
    {
        if (requestedTag is not null && !PackChannel.IsReleaseTag(requestedTag))
            throw new InvalidDataException("Недопустимый тег релиза.");
        var suffix = requestedTag is null ? "latest" : $"tags/{requestedTag}";
        var url = $"https://api.github.com/repos/{Repository}/releases/{suffix}";
        for (var attempt = 1; ; attempt++)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                using var response = await Http.GetAsync(url, deadline.Token);
                EnsureResponse(response);
                var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(deadline.Token));
                var release = document.RootElement;
                var tag = release.TryGetProperty("tag_name", out var value) ? value.GetString() : null;
                if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean() ||
                    !PackChannel.IsReleaseTag(tag) || (requestedTag is null ? tag![0] != 'v' : tag != requestedTag))
                {
                    document.Dispose();
                    throw new InvalidDataException("GitHub вернул неподдерживаемый тег стабильного релиза.");
                }
                return document;
            }
            catch (Exception ex) when (!cancel.IsCancellationRequested &&
                (ex is OperationCanceledException || IsTransient(ex)))
            {
                Diagnostics.Warn($"GitHub releases/latest · попытка {attempt}/{Attempts} · {ex.Message}");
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
        Action<long, long?, int>? progress = null, bool useGale = false, bool offline = false)
    {
        try
        {
            return await DownloadAsync(asset, progress, useGale, offline, cancel);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException
            or TimeoutException or UnauthorizedAccessException)
        {
            Diagnostics.Error($"{asset.Name} · {asset.Url.Host} · окончательная ошибка · {ex.Message}");
            throw new PackageDownloadException(asset.Name, ex);
        }
    }

    internal async Task<string> DownloadWithStatusAsync(ReleaseAsset asset, string message,
        Action<LauncherStatus> status, CancellationToken cancel)
    {
        long received = 0;
        var total = asset.SizeBytes;
        long networkBytes = 0;
        var gate = new object();
        var sample = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));

        async Task ReportAsync()
        {
            while (await timer.WaitForNextTickAsync())
            {
                lock (gate)
                {
                    status(new(message, new(0, 1, received, total,
                        networkBytes / Math.Max(0.001, sample.Elapsed.TotalSeconds))));
                    networkBytes = 0;
                    sample.Restart();
                }
            }
        }

        status(new(message, new(0, 1, received, total, 0)));
        var reporter = ReportAsync();
        string path;
        try
        {
            path = await CachedAsync(asset, cancel, (bytes, length, network) =>
            {
                lock (gate)
                {
                    received = bytes;
                    total = length ?? total;
                    networkBytes += network;
                }
            });
        }
        finally
        {
            timer.Dispose();
            await reporter;
        }
        var size = new FileInfo(path).Length;
        status(new(message, new(1, 1, size, size, networkBytes / Math.Max(0.001, sample.Elapsed.TotalSeconds))));
        return path;
    }

    private string CachedPath(string hash) => Path.Combine(cache, hash);

    internal string? ExtractedGaleFile(Package package, ManagedFile item, CancellationToken cancel)
    {
        if (galeData is null || package.Url is null) return null;
        var split = package.Id.LastIndexOf('-');
        var root = Path.Combine(galeData, "cache");
        var key = package.Id[..split] + "/" + package.Id[(split + 1)..];
        // Gale's BepInEx installer strips the ZIP's wrapper folder. The standard
        // installer extracts to the same relative paths it will install in the profile.
        var relative = package.Id.StartsWith("denikson-BepInExPack_Valheim-", StringComparison.Ordinal)
            ? item.Entry[(item.Entry.IndexOf('/') + 1)..]
            : item.Path;
        try
        {
            var source = Storage.Under(root, key + "/" + relative);
            return File.Exists(source) && Storage.Hash(source, cancel) == item.Sha256 ? source : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Warn($"Кэш Gale пропущен для {package.Id}: {ex.Message}");
            return null;
        }
    }

    private async Task<string> DownloadAsync(ReleaseAsset asset, Action<long, long?, int>? progress,
        bool useGale, bool offline, CancellationToken cancel)
    {
        Directory.CreateDirectory(cache);
        var path = CachedPath(asset.Sha256);
        var partial = path + ".partial";
        if (File.Exists(path) && Storage.Hash(path, cancel) == asset.Sha256)
            return ReportLocal(asset.Name, path, "кэш лаунчера", progress);
        if (useGale && TryGale(asset, path))
            return ReportLocal(asset.Name, path, "кэш Gale", progress);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(8));
        if (offline) throw new IOException("Пакета нет в локальном кэше.");
        for (var attempt = 1; ; attempt++)
        {
            cancel.ThrowIfCancellationRequested();
            var offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (offset > 0 && asset.SizeBytes is long size && offset >= size)
            {
                if (offset == size && Storage.Hash(partial, cancel) == asset.Sha256)
                {
                    File.Move(partial, path, overwrite: true);
                    return ReportLocal(asset.Name, path, "проверенный .partial", progress);
                }
                Diagnostics.Write($"{asset.Name} · .partial отклонён, размер {offset} байт");
                File.Delete(partial);
                offset = 0;
            }
            progress?.Invoke(offset, asset.SizeBytes, 0);
            Diagnostics.Write($"{asset.Name} · {asset.Url.Host} · начало {attempt}/{Attempts} · " +
                $"размер {asset.SizeBytes?.ToString() ?? "неизвестен"} байт · смещение {offset} байт");
            try
            {
                for (var segment = 0; ; segment++)
                {
                    if (await TransferAsync(asset, partial, offset, progress, deadline.Token)) break;
                    if (segment == 127)
                        throw new InvalidDataException("Сервер разделил архив на слишком много диапазонов.");
                    offset = new FileInfo(partial).Length;
                }
                if (Storage.Hash(partial, deadline.Token) != asset.Sha256)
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
                Diagnostics.Warn($"{asset.Name} · попытка {attempt}/{Attempts} · {ex.Message} · повтор");
                try { await RetryAsync(attempt, ex, deadline.Token); }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                { throw new TimeoutException("Истекло общее время загрузки пакета.", ex); }
            }
            catch (OperationCanceledException ex) when (!cancel.IsCancellationRequested)
            { throw new TimeoutException("Истекло общее время загрузки пакета.", ex); }
        }
    }

    internal async Task<(string Path, string Hash)> PublisherArchiveAsync(string id, string url, CancellationToken cancel)
    {
        if (!Storage.IsPackageUrl(url)) throw new InvalidDataException($"Недопустимый URL пакета {id}.");
        Directory.CreateDirectory(cache);
        var temporary = Path.Combine(cache, Guid.NewGuid().ToString("N") + ".download");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromMinutes(8));
            // The archive is verified against the installed files before its digest enters the lock.
            var source = new ReleaseAsset(id, new Uri(url), "", null);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    for (var segment = 0; ; segment++)
                    {
                        var offset = File.Exists(temporary) ? new FileInfo(temporary).Length : 0;
                        if (await TransferAsync(source, temporary, offset, null, timeout.Token)) break;
                        if (segment == 127) throw new InvalidDataException("Слишком много диапазонов ZIP.");
                    }
                    break;
                }
                catch (Exception ex) when (attempt < Attempts && !timeout.IsCancellationRequested && IsTransient(ex))
                {
                    await RetryAsync(attempt, ex, timeout.Token);
                }
            }
            var hash = Storage.Hash(temporary, timeout.Token);
            var path = CachedPath(hash);
            File.Move(temporary, path, overwrite: true);
            return (path, hash);
        }
        finally { File.Delete(temporary); }
    }

    private static async Task<bool> TransferAsync(ReleaseAsset asset, string partial, long offset,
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
            long? end;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = headers.ContentRange;
                if (offset == 0 || range?.Unit != "bytes" || range.From != offset || range.Length is not long full ||
                    full <= offset || range.To is not long last || last < offset || last >= full ||
                    (length.HasValue && length != last - offset + 1))
                    throw new InvalidDataException("Сервер вернул неверный диапазон HTTP Range.");
                total = full;
                end = last + 1;
            }
            else
            {
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new InvalidDataException($"Неожиданный ответ HTTP {(int)response.StatusCode}.");
                offset = 0;
                total = length;
                end = length ?? asset.SizeBytes;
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
                if (bytes > end || bytes > (total ?? 1_000_000_000))
                    throw new InvalidDataException("Получено больше байт, чем ожидалось.");
                idle.CancelAfter(IdleTimeout);
                await file.WriteAsync(buffer.AsMemory(0, count), idle.Token);
                progress?.Invoke(bytes, total, count);
            }
            if (bytes < end) throw new HttpIOException(HttpRequestError.ResponseEnded, "Диапазон получен не полностью.");
            await file.FlushAsync(idle.Token);
            progress?.Invoke(bytes, total ?? bytes, 0);
            Diagnostics.Write($"{asset.Name} · получено {bytes - offset} байт за {time.Elapsed.TotalSeconds:F2} с" +
                $" · {(bytes - offset) / Math.Max(0.001, time.Elapsed.TotalSeconds) / 1_000_000:F2} МБ/с");
            return total is null || bytes == total;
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
