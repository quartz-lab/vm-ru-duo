using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Duo;

internal sealed record Manifest(int Schema, string Version, string GameVersion, string SteamBuild,
    string PayloadSha256, List<Package> Packages, List<ManagedFile> Files, long? PayloadSizeBytes = null);
internal sealed record Package(string Id, string? Url, string? Sha256, JsonElement Gale, long? SizeBytes = null,
    string[]? Dependencies = null)
{
    internal string Label => Gale.TryGetProperty("fullName", out var remote) ? remote.GetString()! :
        $"{Gale.GetProperty("name").GetString()} {Gale.GetProperty("version").GetString()}";
}
internal sealed record ManagedFile(string Path, string Package, string Entry, string Sha256, string? Policy,
    Dictionary<string, string>? Settings);
internal sealed record ProfileState(string Profile, Manifest Manifest);

internal static partial class Storage
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    internal static string Hash(string path, CancellationToken cancel = default)
    {
        using var stream = File.OpenRead(path);
        if (!cancel.CanBeCanceled) return Hash(stream);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int count;
            while ((count = stream.Read(buffer)) != 0)
            {
                cancel.ThrowIfCancellationRequested();
                sha.AppendData(buffer.AsSpan(0, count));
            }
            return Convert.ToHexStringLower(sha.GetHashAndReset());
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    internal static T Read<T>(Stream stream) => JsonSerializer.Deserialize<T>(stream, Json)
        ?? throw new InvalidDataException("Пустой манифест.");

    internal static T? ReadIfPresent<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        return Read<T>(stream);
    }

    internal static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, value, Json);
            stream.Flush(flushToDisk: true);
        }
        File.Move(path + ".tmp", path, overwrite: true);
    }

    internal static void Validate(Manifest manifest)
    {
        if (manifest.Schema != 1 || !Version.TryParse(manifest.Version, out _) ||
            !Version.TryParse(manifest.GameVersion, out _) || !Digits().IsMatch(manifest.SteamBuild) ||
            !Digest().IsMatch(manifest.PayloadSha256) || manifest.PayloadSizeBytes is <= 0 ||
            manifest.Packages.Count == 0 || manifest.Files.Count == 0)
            throw new InvalidDataException("Формат сборки не поддерживается.");
        var packages = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in manifest.Packages)
        {
            if (!packages.Add(package.Id) || package.Gale.ValueKind != JsonValueKind.Object ||
                !package.Gale.GetProperty("enabled").GetBoolean() || package.SizeBytes is <= 0 ||
                package.Url is not null && (!IsPackageUrl(package.Url) ||
                    !Digest().IsMatch(package.Sha256 ?? "")))
                throw new InvalidDataException("Недопустимый пакет в манифесте.");
        }
        var remote = new Dictionary<string, Version>(Paths);
        foreach (var package in manifest.Packages.Where(package => package.Url is not null))
        {
            var split = package.Id.LastIndexOf('-');
            if (split < 1 || !Version.TryParse(package.Id[(split + 1)..], out var version) ||
                !remote.TryAdd(package.Id[..split], version))
                throw new InvalidDataException($"Неоднозначная закреплённая версия: {package.Id}.");
        }
        foreach (var package in manifest.Packages)
        {
            var dependencies = package.Dependencies ??
                (package.Gale.TryGetProperty("dependencies", out var local) ?
                    local.Deserialize<string[]>(Json) : null) ?? [];
            foreach (var dependency in dependencies)
            {
                var split = dependency.LastIndexOf('-');
                if (split < 1 || !Version.TryParse(dependency[(split + 1)..], out var required) ||
                    !remote.TryGetValue(dependency[..split], out var selected) || selected < required)
                    throw new InvalidDataException($"{package.Id}: отсутствует зависимость {dependency}.");
            }
        }
        var targets = new HashSet<string>(Paths);
        foreach (var item in manifest.Files)
        {
            Relative(item.Entry);
            Relative(item.Path);
            if (!targets.Add(item.Path) || !Digest().IsMatch(item.Sha256) ||
                item.Policy is not (null or "settings" or "once") ||
                (item.Policy == "settings") != (item.Settings is not null) ||
                item.Policy is not null && !item.Path.StartsWith("BepInEx/config/", StringComparison.Ordinal) ||
                !(item.Package == "payload" || packages.Contains(item.Package)) ||
                !AllowedTarget(item.Path))
                throw new InvalidDataException($"Недопустимый файл в манифесте. {item.Path}");
        }
        if (!targets.Contains("BepInEx/core/BepInEx.dll") || !targets.Contains("winhttp.dll"))
            throw new InvalidDataException("Состав сборки не включает BepInEx.");
    }

    internal static bool IsPackageUrl(string url) => PackageUrl().IsMatch(url);

    internal static bool AllowedTarget(string path) =>
        path.StartsWith("BepInEx/plugins/", StringComparison.Ordinal) ||
        path.StartsWith("BepInEx/patchers/", StringComparison.Ordinal) ||
        path.StartsWith("BepInEx/core/", StringComparison.Ordinal) ||
        path.StartsWith("BepInEx/monomod/", StringComparison.Ordinal) ||
        path.StartsWith("BepInEx/config/", StringComparison.Ordinal) ||
        path.StartsWith("doorstop_libs/", StringComparison.Ordinal) ||
        path is ".doorstop_version" or "winhttp.dll" or "doorstop_config.ini" or
            "start_game_bepinex.sh" or "start_server_bepinex.sh" or "changelog.txt";

    internal static void Relative(string path)
    {
        foreach (var part in path.Split('/'))
            if (part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Device().IsMatch(part.Split('.')[0]))
                throw new InvalidDataException($"Недопустимый путь. {path}");
    }

    internal static string Under(string root, string relative)
    {
        Relative(relative);
        var current = root;
        CheckLink(current);
        foreach (var part in relative.Split('/'))
        {
            current = Path.Combine(current, part);
            CheckLink(current);
        }
        return current;
    }

    internal static void CheckLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException($"Профиль содержит ссылку. {path}");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    internal static async Task CopyFolderAsync(string from, string to, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        CheckLink(from);
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            cancel.ThrowIfCancellationRequested();
            CheckLink(file);
            var destination = Path.Combine(to, Path.GetFileName(file));
            using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true))
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                await input.CopyToAsync(output, cancel);
            File.SetLastWriteTimeUtc(destination, File.GetLastWriteTimeUtc(file));
        }
        foreach (var subfolder in Directory.EnumerateDirectories(from))
            await CopyFolderAsync(subfolder, Path.Combine(to, Path.GetFileName(subfolder)), cancel);
    }

    internal static void RemoveFolder(string path)
    {
        CheckLink(path);
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
    }

    [GeneratedRegex(@"\A[a-f0-9]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Digest();
    [GeneratedRegex(@"\A\d+\z")]
    private static partial Regex Digits();
    [GeneratedRegex(@"\A(?:https://thunderstore\.io/package/download/[\w.-]+/[\w.-]+/[\d.]+/?|https://cdn\.hexium\.gg/uploads/[\w.-]+/[\w.-]+/[\d.]+\.zip)\z", RegexOptions.CultureInvariant)]
    private static partial Regex PackageUrl();
    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\z", RegexOptions.IgnoreCase)]
    private static partial Regex Device();
}
