using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Duo;

internal sealed record PackPublication(string Tag, string Baseline, string Notes, string ManifestSha256,
    string PayloadSha256, long? CheckRun = null);

internal sealed class PackPublisher
{
    private const string Repo = ReleaseFeed.Repository;
    private const string Workflow = "validate-pack.yml";
    private static readonly string[] Assets = ["manifest.json", "pack.zip"];
    private static readonly string[] Credentials =
        ["GH_TOKEN", "GITHUB_TOKEN", "GH_ENTERPRISE_TOKEN", "GITHUB_ENTERPRISE_TOKEN", "GH_HOST", "GH_DEBUG", "DEBUG"];
    private readonly ReleaseFeed feed = new(Path.Combine(Diagnostics.Root, "publish-cache"));
    private readonly string workspace;
    private string PendingDirectory => Path.Combine(workspace, "pending");
    private string PendingFile => Path.Combine(PendingDirectory, "publication.json");

    internal PackPublisher(string? workspace = null) =>
        this.workspace = workspace ?? Path.Combine(Diagnostics.Root, "publisher");

    internal PackPublication? Pending() => Storage.ReadIfPresent<PackPublication>(PendingFile);

    internal void DiscardPending(string tag)
    {
        using var publishLock = Lock();
        if (Pending()?.Tag != tag) throw new IOException("Сохранённая публикация изменилась.");
        Storage.RemoveFolder(PendingDirectory);
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(workspace);
        try { return new FileStream(Path.Combine(workspace, "publish.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) { throw new IOException("Публикация уже выполняется в другом окне.", ex); }
    }

    internal static void Login()
    {
        if (GhPath() is not string executable)
        {
            using var browser = Process.Start(new ProcessStartInfo("https://cli.github.com/") { UseShellExecute = true });
            throw new IOException("Установите GitHub CLI для Windows и снова нажмите «Войти в GitHub».");
        }
        var start = StartInfo(executable, ["auth", "login", "--hostname", "github.com", "--web", "--git-protocol", "https"],
            interactive: true);
        using var login = Process.Start(start) ?? throw new IOException("Не удалось открыть вход GitHub.");
    }

    internal static async Task CheckAccessAsync(CancellationToken cancel)
    {
        var result = await GhAsync(cancel, "auth", "status", "--hostname", "github.com", "--active");
        if (!(result.Output + result.Error).Contains("(keyring)", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Войдите через GitHub CLI с сохранением доступа в хранилище Windows.");
        var permission = await GhAsync(cancel, "api", $"repos/{Repo}", "--jq", ".permissions.push");
        if (permission.Output.Trim() != "true")
            throw new IOException("У учётной записи GitHub нет права записи в quartz-lab/vm-ru-duo.");
    }

    internal Task<PublishedPack> CurrentAsync(CancellationToken cancel) => feed.CurrentPackAsync(cancel);

    internal async Task<PublishedPack> PublishAsync(PublishedPack baseline, PackDraft draft, string notes,
        Action<string> status, CancellationToken cancel)
    {
        using var publishLock = Lock();
        if (Pending() is not null)
            throw new IOException("Сначала продолжите или сбросьте сохранённую публикацию.");

        status("1/6 · Сохраняем проверенный снимок и описание сборки…");
        var version = PackSnapshot.NextVersion(baseline.Release.Manifest.Version);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var tag = $"pack-{version}-{suffix}";
        notes = NormalizeNotes(notes);
        if (notes.Length == 0) throw new IOException("Добавьте описание изменений сборки.");
        Storage.RemoveFolder(PendingDirectory);
        Directory.CreateDirectory(PendingDirectory);
        foreach (var name in Assets)
            File.Copy(Path.Combine(draft.Directory, name), Path.Combine(PendingDirectory, name));
        var pending = new PackPublication(tag, baseline.Tag, notes,
            Storage.Hash(Path.Combine(PendingDirectory, "manifest.json"), cancel), draft.Manifest.PayloadSha256);
        VerifyDraft(PendingDirectory, tag, pending.ManifestSha256, pending.PayloadSha256, cancel);
        Storage.Write(PendingFile, pending);
        return await ContinueAsync(pending, status, cancel);
    }

    internal async Task<PublishedPack> ResumeAsync(string tag, Action<string> status, CancellationToken cancel)
    {
        using var publishLock = Lock();
        var pending = Pending();
        if (pending?.Tag != tag) throw new IOException("Сохранённая публикация изменилась.");
        VerifyDraft(PendingDirectory, pending.Tag, pending.ManifestSha256, pending.PayloadSha256, cancel);
        return await ContinueAsync(pending, status, cancel);
    }

    private async Task<PublishedPack> ContinueAsync(PackPublication pending, Action<string> status, CancellationToken cancel)
    {
        var version = PackChannel.VersionOf(pending.Tag);
        status("2/6 · Проверяем права GitHub и актуальную версию канала…");
        await CheckAccessAsync(cancel);
        var (head, channel) = await ReadHeadAsync(cancel);
        var current = channel?.Current ?? (await feed.PublishedAsync(null, cancel)).Tag;
        if (current != pending.Tag)
        {
            if (current != pending.Baseline || version != PackSnapshot.NextVersion(PackChannel.VersionOf(current)))
                throw StalePublication();

            status($"3/6 · Загружаем файлы и описание сборки {version} в черновик…");
            await EnsureDraftAsync(pending, head, cancel);

            status("4/6 · Ждём проверку архива и манифеста в GitHub Actions…");
            await WaitForChecksAsync(pending, cancel);

            status("5/6 · Публикуем релиз и проверяем скачивание файлов…");
            var (checkedHead, checkedChannel) = await ReadHeadAsync(cancel);
            if (checkedHead != head && checkedChannel?.Current != pending.Tag) throw StalePublication();
            var remote = await GetReleaseAsync(pending.Tag, cancel) ??
                throw new IOException("Черновик сборки недоступен.");
            VerifyRelease(remote, pending);
            if (remote.Draft)
                await GhAsync(cancel, "release", "edit", pending.Tag, "--draft=false", "--latest=false", "--repo", Repo);
        }

        status("5/6 · Проверяем публичное скачивание манифеста и архива…");
        // A separate cache forces a real, anonymous download even when the archive matches an older pack.
        var cache = Path.Combine(PendingDirectory, "public");
        Storage.RemoveFolder(cache);
        var publicFeed = new ReleaseFeed(cache);
        await WaitForPublicAsync(async token =>
        {
            var release = await publicFeed.PublishedAsync(pending.Tag, token);
            VerifyPublic(release, pending);
            await publicFeed.CachedAsync(release.Release.Payload!, token);
            return release;
        }, "Релиз пока не скачивается через публичный API GitHub.", cancel);

        status("6/6 · Переключаем канал и проверяем версию для игроков…");
        if (current != pending.Tag)
        {
            // The expected head closes the race between independent publishers.
            var (latestHead, latestChannel) = await ReadHeadAsync(cancel);
            if (latestChannel?.Current != pending.Tag)
            {
                if (latestHead != head) throw StalePublication();
                await UpdateChannelAsync(pending, head, current, channel, cancel);
            }
        }

        var published = await WaitForPublicAsync(async token =>
        {
            var active = await publicFeed.CurrentPackAsync(token);
            VerifyPublic(active, pending);
            await publicFeed.CachedAsync(active.Release.Payload!, token);
            return active;
        }, "Канал пока не отдаёт новую сборку. Повторите проверку публикации.", cancel);

        // Delete the receipt before cleaning up its files so cleanup errors cannot restart a finished release.
        File.Delete(PendingFile);
        try { Storage.RemoveFolder(PendingDirectory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Diagnostics.Warn(ex.Message); }
        return published;
    }

    private static IOException StalePublication() =>
        new("Канал сборок уже изменился. Сбросьте сохранённую публикацию и сравните профиль заново.");

    private static async Task<(string Sha, PackChannel? Channel)> ReadHeadAsync(CancellationToken cancel)
    {
        var head = await GhAsync(cancel, "api", $"repos/{Repo}/branches/{PackChannel.Branch}");
        using var document = JsonDocument.Parse(head.Output);
        var branch = document.RootElement;
        if (branch.GetProperty("protected").GetBoolean())
            throw new IOException($"GitHub защищает ветку {PackChannel.Branch}. Прямая публикация остановлена.");
        var sha = branch.GetProperty("commit").GetProperty("sha").GetString()!;
        if (sha.Length != 40 || !sha.All(Uri.IsHexDigit)) throw new IOException("GitHub вернул неверную ветку сборок.");
        var file = await RunAsync(cancel, "api", $"repos/{Repo}/contents/{PackChannel.FileName}?ref={sha}",
            "-H", "Accept: application/vnd.github.raw+json");
        if (file.ExitCode != 0 && file.Error.Contains("(HTTP 404)", StringComparison.Ordinal)) return (sha, null);
        EnsureSuccess(file);
        var channel = JsonSerializer.Deserialize<PackChannel>(file.Output, Storage.Json) ??
            throw new InvalidDataException("Пустой указатель канала сборок.");
        channel.Validate();
        return (sha, channel);
    }

    private async Task EnsureDraftAsync(PackPublication pending, string head, CancellationToken cancel)
    {
        var release = await GetReleaseAsync(pending.Tag, cancel);
        if (release is null)
        {
            var notesFile = Path.Combine(PendingDirectory, "notes.md");
            await File.WriteAllTextAsync(notesFile, pending.Notes, cancel);
            await GhAsync(cancel, "release", "create", pending.Tag, "--draft", "--latest=false",
                "--repo", Repo, "--title", $"VM-RU Duo · сборка {PackChannel.VersionOf(pending.Tag)}",
                "--notes-file", notesFile, "--target", head);
            release = await GetReleaseAsync(pending.Tag, cancel) ??
                throw new IOException("GitHub ещё не вернул созданный черновик. Повторите публикацию.");
        }

        if (release.Draft)
        {
            VerifyNotes(release.Notes, pending);
            foreach (var name in Assets)
            {
                var path = Path.Combine(PendingDirectory, name);
                if (release.Assets.TryGetValue(name, out var item))
                {
                    if (item.GetProperty("state").GetString() == "uploaded")
                    {
                        VerifyAsset(name, item, pending);
                        continue;
                    }
                    // GitHub can leave an incomplete asset after an interrupted upload.
                    await GhAsync(cancel, "release", "upload", pending.Tag, path, "--clobber", "--repo", Repo);
                }
                else await GhAsync(cancel, "release", "upload", pending.Tag, path, "--repo", Repo);
            }
            release = await GetReleaseAsync(pending.Tag, cancel) ??
                throw new IOException("Не удалось повторно прочитать черновик GitHub.");
        }
        VerifyRelease(release, pending);
    }

    private async Task WaitForChecksAsync(PackPublication pending, CancellationToken cancel)
    {
        var title = $"Validate pack {pending.Tag} {pending.ManifestSha256}";
        var run = pending.CheckRun;
        if (run is null)
        {
            var dispatch = Path.Combine(PendingDirectory, "check-request.json");
            Storage.Write(dispatch, new
            {
                @ref = "main",
                inputs = new { tag = pending.Tag, manifest_sha = pending.ManifestSha256, payload_sha = pending.PayloadSha256 }
            });
            var result = await GhAsync(cancel, "api", "--method", "POST",
                $"repos/{Repo}/actions/workflows/{Workflow}/dispatches",
                "-H", "X-GitHub-Api-Version: 2026-03-10", "--input", dispatch);
            using var document = JsonDocument.Parse(result.Output);
            run = document.RootElement.GetProperty("workflow_run_id").GetInt64();
            Storage.Write(PendingFile, pending with { CheckRun = run });
        }

        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromMinutes(12))
        {
            var result = await RunAsync(cancel, "api", $"repos/{Repo}/actions/runs/{run}");
            if (result.ExitCode == 0)
            {
                using var document = JsonDocument.Parse(result.Output);
                var check = document.RootElement;
                if (check.GetProperty("display_title").GetString() != title ||
                    check.GetProperty("path").GetString()?.Split('@')[0] != $".github/workflows/{Workflow}" ||
                    check.GetProperty("event").GetString() != "workflow_dispatch" ||
                    check.GetProperty("head_branch").GetString() != "main")
                    throw new IOException("GitHub вернул проверку другого снимка сборки.");
                if (check.GetProperty("status").GetString() == "completed")
                {
                    var conclusion = check.GetProperty("conclusion").GetString();
                    if (conclusion == "success") return;
                    Storage.Write(PendingFile, pending with { CheckRun = null });
                    throw new IOException($"Проверка GitHub завершилась с результатом «{conclusion}». " +
                        $"Повторите публикацию для нового запуска проверки: https://github.com/{Repo}/actions/runs/{run}");
                }
            }
            else if (!result.Error.Contains("(HTTP 404)", StringComparison.Ordinal)) EnsureSuccess(result);
            await Task.Delay(TimeSpan.FromSeconds(5), cancel);
        }
        throw new IOException("GitHub Actions ещё выполняет проверку. Повторите публикацию, чтобы продолжить ожидание.");
    }

    private async Task UpdateChannelAsync(PackPublication pending, string sha, string current, PackChannel? channel,
        CancellationToken cancel)
    {
        var next = new PackChannel(pending.Tag, [current, .. (channel?.History ?? [])]);
        var update = new
        {
            query = """
                mutation($input: CreateCommitOnBranchInput!) {
                  createCommitOnBranch(input: $input) { commit { oid } }
                }
                """,
            variables = new
            {
                input = new
                {
                    branch = new { repositoryNameWithOwner = Repo, branchName = PackChannel.Branch },
                    expectedHeadOid = sha,
                    message = new { headline = $"Publish VM-RU Duo pack {PackChannel.VersionOf(pending.Tag)}" },
                    fileChanges = new
                    {
                        additions = new[]
                        {
                            new { path = PackChannel.FileName, contents = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(next, Storage.Json)) }
                        }
                    }
                }
            }
        };
        var requestFile = Path.Combine(PendingDirectory, "channel-request.json");
        Storage.Write(requestFile, update);
        try { await GhAsync(cancel, "api", "graphql", "--input", requestFile); }
        catch (IOException ex)
        {
            var (_, actual) = await ReadHeadAsync(cancel);
            if (actual?.Current != pending.Tag)
                throw new IOException($"GitHub не переключил канал сборок. {ex.Message}", ex);
        }
    }

    private static async Task<PublishedPack> WaitForPublicAsync(Func<CancellationToken, Task<PublishedPack>> attempt, string error,
        CancellationToken cancel)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            for (var index = 1; ; index++)
            {
                try { return await attempt(deadline.Token); }
                catch (Exception ex) when (!deadline.IsCancellationRequested &&
                    ex is IOException or InvalidDataException or HttpRequestException or OperationCanceledException)
                {
                    Diagnostics.Warn($"Публичная проверка · попытка {index} · {ex.Message}");
                    await Task.Delay(TimeSpan.FromSeconds(3), deadline.Token);
                }
            }
        }
        catch (Exception ex) when (!cancel.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new IOException(error, ex);
        }
    }

    private static async Task<RemoteRelease?> GetReleaseAsync(string tag, CancellationToken cancel)
    {
        var result = await RunAsync(cancel, "release", "view", tag, "--repo", Repo, "--json", "assets,isDraft,body");
        if (result.ExitCode != 0 && result.Error.Trim() == "release not found") return null;
        EnsureSuccess(result);
        using var document = JsonDocument.Parse(result.Output);
        var release = document.RootElement;
        return new(release.GetProperty("isDraft").GetBoolean(), release.GetProperty("body").GetString() ?? "",
            release.GetProperty("assets").EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!,
                item => item.Clone(), StringComparer.Ordinal));
    }

    private static void VerifyRelease(RemoteRelease release, PackPublication pending)
    {
        VerifyNotes(release.Notes, pending);
        if (release.Assets.Count != Assets.Length)
            throw new IOException("GitHub вернул неожиданный состав релиза сборки.");
        foreach (var name in Assets)
        {
            if (!release.Assets.TryGetValue(name, out var asset))
                throw new IOException($"В релизе отсутствует файл {name}.");
            VerifyAsset(name, asset, pending);
        }
    }

    private static void VerifyAsset(string name, JsonElement asset, PackPublication pending)
    {
        var expected = name == "manifest.json" ? pending.ManifestSha256 : pending.PayloadSha256;
        if (asset.GetProperty("state").GetString() != "uploaded" ||
            asset.GetProperty("digest").GetString() != "sha256:" + expected)
            throw new IOException($"GitHub не подтвердил файл {name}.");
    }

    private static void VerifyPublic(PublishedPack release, PackPublication pending)
    {
        if (release.Tag != pending.Tag || release.ManifestSha256 != pending.ManifestSha256 ||
            release.Release.Payload?.Sha256 != pending.PayloadSha256)
            throw new IOException("Публичный канал GitHub ещё не отдаёт ожидаемую сборку.");
        VerifyNotes(release.Notes, pending);
    }

    private static void VerifyNotes(string notes, PackPublication pending)
    {
        if (NormalizeNotes(notes) != pending.Notes)
            throw new IOException("Описание релиза GitHub не совпадает с сохранённым.");
    }

    private static string NormalizeNotes(string notes) => notes.ReplaceLineEndings("\n").Trim();

    private sealed record RemoteRelease(bool Draft, string Notes, Dictionary<string, JsonElement> Assets);

    internal Task<PublishedPack> PreviousAsync(string tag, CancellationToken cancel) =>
        feed.PublishedAsync(tag, cancel);

    internal async Task<PackDraft> BuildRollbackAsync(PublishedPack baseline, PublishedPack target,
        string directory, CancellationToken cancel)
    {
        var archive = await feed.PayloadAsync(target.Release, cancel);
        var restored = target.Release.Manifest with
        {
            Version = PackSnapshot.NextVersion(baseline.Release.Manifest.Version),
            PayloadSizeBytes = new FileInfo(archive).Length
        };
        Storage.Validate(restored);
        Directory.CreateDirectory(directory);
        File.Copy(archive, Path.Combine(directory, "pack.zip"));
        Storage.Write(Path.Combine(directory, "manifest.json"), restored);
        return new(directory, restored);
    }

    internal static void VerifyDraft(string directory, string tag, string manifestSha256, string payloadSha256,
        CancellationToken cancel)
    {
        var manifestPath = Path.Combine(directory, "manifest.json");
        var archive = Path.Combine(directory, "pack.zip");
        if (!PackChannel.IsPackTag(tag) || Storage.Hash(manifestPath, cancel) != manifestSha256 ||
            Storage.Hash(archive, cancel) != payloadSha256)
            throw new InvalidDataException("Файлы подготовленной сборки изменились.");
        using var input = File.OpenRead(manifestPath);
        var manifest = Storage.Read<Manifest>(input);
        Storage.Validate(manifest);
        if (manifest.Version != PackChannel.VersionOf(tag) || manifest.PayloadSha256 != payloadSha256 ||
            manifest.PayloadSizeBytes is long bytes && bytes != new FileInfo(archive).Length)
            throw new InvalidDataException("Манифест не соответствует версии или архиву сборки.");
        using var zip = ZipFile.OpenRead(archive);
        foreach (var file in manifest.Files.Where(file => file.Package == "payload"))
        {
            cancel.ThrowIfCancellationRequested();
            using var stream = (zip.GetEntry(file.Entry) ?? throw new InvalidDataException($"В архиве отсутствует {file.Path}.")).Open();
            if (Storage.Hash(stream) != file.Sha256)
                throw new InvalidDataException($"В архиве неверная контрольная сумма {file.Path}.");
        }
    }

    private static string? GhPath()
    {
        var locations = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) };
        return locations.Where(path => path.Length > 0).Select(path => Path.Combine(path, "GitHub CLI", "gh.exe"))
            .FirstOrDefault(File.Exists);
    }

    private static ProcessStartInfo StartInfo(string executable, string[] arguments, bool interactive = false)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardOutput = !interactive, RedirectStandardError = !interactive,
            CreateNoWindow = !interactive, WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (var key in Credentials) start.Environment.Remove(key);
        foreach (var arg in arguments) start.ArgumentList.Add(arg);
        if (interactive) start.Environment.Remove("GH_PROMPT_DISABLED");
        else
        {
            start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;
            start.Environment["GH_PROMPT_DISABLED"] = "1";
        }
        return start;
    }

    private static async Task<CommandResult> GhAsync(CancellationToken cancel, params string[] arguments)
    {
        var result = await RunAsync(cancel, arguments);
        EnsureSuccess(result);
        return result;
    }

    private static void EnsureSuccess(CommandResult result)
    {
        if (result.ExitCode != 0)
            throw new IOException(result.Error.Trim() is { Length: > 0 } message ? message :
                "GitHub CLI не смог завершить операцию.");
    }

    private static async Task<CommandResult> RunAsync(CancellationToken cancel, params string[] arguments)
    {
        var executable = GhPath() ?? throw new IOException("Установите GitHub CLI для Windows.");
        var start = StartInfo(executable, arguments);
        using var process = Process.Start(start) ?? throw new IOException("Не удалось запустить GitHub CLI.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(8));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
            throw;
        }
        return new(process.ExitCode, await output, await error);
    }

    private sealed record CommandResult(int ExitCode, string Output, string Error);
}
