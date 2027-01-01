using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Duo;

internal sealed class PackPublisher
{
    private const string Repo = ReleaseFeed.Repository;
    private static readonly string[] Credentials =
        ["GH_TOKEN", "GITHUB_TOKEN", "GH_ENTERPRISE_TOKEN", "GITHUB_ENTERPRISE_TOKEN", "GH_HOST", "GH_DEBUG", "DEBUG"];
    private readonly ReleaseFeed feed = new(Path.Combine(Diagnostics.Root, "publish-cache"));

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
        status("Проверяем права GitHub и актуальную версию…");
        await CheckAccessAsync(cancel);
        var head = await GhAsync(cancel, "api", $"repos/{Repo}/git/ref/heads/{PackChannel.Branch}", "--jq", ".object.sha");
        var sha = head.Output.Trim();
        if (sha.Length != 40 || !sha.All(Uri.IsHexDigit)) throw new IOException("GitHub вернул неверную ветку сборок.");
        var channelFile = await RunAsync(cancel, "api", $"repos/{Repo}/contents/{PackChannel.FileName}?ref={sha}",
            "-H", "Accept: application/vnd.github.raw+json");
        if (channelFile.ExitCode != 0 && !channelFile.Error.Contains("(HTTP 404)", StringComparison.Ordinal))
            EnsureSuccess(channelFile);

        var channel = channelFile.ExitCode == 0 ?
            JsonSerializer.Deserialize<PackChannel>(channelFile.Output, Storage.Json) ??
                throw new InvalidDataException("Пустой указатель канала сборок.") : null;
        channel?.Validate();
        var current = channel?.Current ?? (await feed.PublishedAsync(null, cancel)).Tag;
        if (current != baseline.Tag || draft.Manifest.Version != PackSnapshot.NextVersion(baseline.Release.Manifest.Version))
            throw new IOException("Опубликованная сборка изменилась. Сравните профиль заново.");

        var manifest = Path.Combine(draft.Directory, "manifest.json");
        var pack = Path.Combine(draft.Directory, "pack.zip");
        var notesFile = Path.Combine(draft.Directory, "notes.md");
        using (var stream = File.OpenRead(manifest))
            if (Storage.Read<Manifest>(stream).Version != draft.Manifest.Version ||
                Storage.Hash(pack, cancel) != draft.Manifest.PayloadSha256)
                throw new InvalidDataException("Файлы подготовленной сборки изменились.");
        await File.WriteAllTextAsync(notesFile, notes, cancel);
        var version = draft.Manifest.Version;
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var tag = $"pack-{version}-{suffix}";

        status($"Загружаем сборку {version} в черновик GitHub…");
        await GhAsync(cancel, "release", "create", tag, manifest, pack, "--draft", "--latest=false",
            "--repo", Repo, "--title", $"VM-RU Duo · сборка {version}", "--notes-file", notesFile, "--target", sha);
        var check = await GhAsync(cancel, "release", "view", tag, "--repo", Repo, "--json", "assets,isDraft");
        using (var document = JsonDocument.Parse(check.Output))
        {
            var root = document.RootElement;
            var assets = root.GetProperty("assets").EnumerateArray()
                .ToDictionary(item => item.GetProperty("name").GetString()!);
            if (!root.GetProperty("isDraft").GetBoolean() || assets.Count != 2)
                throw new IOException("GitHub вернул неожиданный состав черновика.");
            VerifyAsset(manifest, assets, cancel);
            VerifyAsset(pack, assets, cancel);
        }
        await GhAsync(cancel, "release", "edit", tag, "--draft=false", "--latest=false", "--repo", Repo);

        // Only a successful channel commit makes the checked public release active.
        status("Проверяем публичные файлы и переключаем канал сборок…");
        var published = await feed.PublishedAsync(tag, cancel);
        var next = new PackChannel(tag, [current, .. (channel?.History ?? [])]);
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
                    message = new { headline = $"Publish VM-RU Duo pack {version}" },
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
        var requestFile = Path.Combine(draft.Directory, "channel-request.json");
        Storage.Write(requestFile, update);
        try { await GhAsync(cancel, "api", "graphql", "--input", requestFile); }
        catch (IOException ex)
        {
            var pointer = await ReleaseFeed.ReadChannelAsync(cancel);
            if (pointer?.Current != tag)
                throw new IOException($"Релиз {tag} загружен, но канал не переключён. Обновите сравнение. {ex.Message}", ex);
        }
        return published;
    }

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

    internal static void VerifyDraft(PackDraft draft, CancellationToken cancel)
    {
        Storage.Validate(draft.Manifest);
        using var zip = ZipFile.OpenRead(Path.Combine(draft.Directory, "pack.zip"));
        foreach (var file in draft.Manifest.Files.Where(file => file.Package == "payload"))
        {
            cancel.ThrowIfCancellationRequested();
            using var stream = (zip.GetEntry(file.Entry) ?? throw new InvalidDataException($"В архиве отсутствует {file.Path}.")).Open();
            if (Storage.Hash(stream) != file.Sha256)
                throw new InvalidDataException($"В архиве неверная контрольная сумма {file.Path}.");
        }
    }

    private static void VerifyAsset(string path, Dictionary<string, JsonElement> assets, CancellationToken cancel)
    {
        if (!assets.TryGetValue(Path.GetFileName(path), out var asset) ||
            asset.GetProperty("digest").GetString() != "sha256:" + Storage.Hash(path, cancel) ||
            asset.GetProperty("size").GetInt64() != new FileInfo(path).Length)
            throw new IOException($"GitHub не подтвердил файл {Path.GetFileName(path)}.");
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
