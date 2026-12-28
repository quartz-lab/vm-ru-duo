using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Duo;

internal sealed record Manifest(int Schema, string Version, string GameVersion, string SteamBuild,
    string PayloadSha256, List<Package> Packages, List<ManagedFile> Files, long? PayloadSizeBytes = null);
internal sealed record Package(string Id, string? Url, string? Sha256, JsonElement Gale, long? SizeBytes = null);
internal sealed record ManagedFile(string Path, string Package, string Entry, string Sha256, string? Policy,
    Dictionary<string, string>? Settings);
internal sealed record ProfileState(string Profile, Manifest Manifest);

internal static partial class Storage
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    internal static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    internal static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Hash(stream);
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
                package.Url is not null && (!PackageUrl().IsMatch(package.Url) ||
                    !Digest().IsMatch(package.Sha256 ?? "")))
                throw new InvalidDataException("Недопустимый пакет в манифесте.");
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

    private static bool AllowedTarget(string path) =>
        path.StartsWith("BepInEx/plugins/", StringComparison.Ordinal) ||
        path.StartsWith("BepInEx/patchers/", StringComparison.Ordinal) ||
        path.StartsWith("BepInEx/core/", StringComparison.Ordinal) ||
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

    internal static void CopyFolder(string from, string to)
    {
        CheckLink(from);
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
        {
            CheckLink(file);
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }
        foreach (var subfolder in Directory.EnumerateDirectories(from))
            CopyFolder(subfolder, Path.Combine(to, Path.GetFileName(subfolder)));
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
