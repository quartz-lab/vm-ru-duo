using System.Text.RegularExpressions;

namespace Duo;

internal sealed record PackChannel(string Current, string[] History)
{
    internal const string Branch = "pack-channel";
    internal const string FileName = "current.json";

    internal void Validate()
    {
        if (!IsPackTag(Current) || History is null || History.Contains(Current) ||
            History.Distinct().Count() != History.Length || History.Any(tag => !IsReleaseTag(tag)))
            throw new InvalidDataException("Указатель канала сборок повреждён.");
    }

    internal static bool IsPackTag(string? tag) => tag is not null &&
        Regex.IsMatch(tag, @"\Apack-\d+\.\d+\.\d+-[a-f0-9]{12}\z", RegexOptions.CultureInvariant);

    internal static bool IsReleaseTag(string? tag) => IsPackTag(tag) || tag is not null &&
        Regex.IsMatch(tag, @"\Av\d+\.\d+\.\d+\z", RegexOptions.CultureInvariant);

    internal static string VersionOf(string tag) => IsPackTag(tag) ? tag.Split('-')[1] : tag[1..];
}

internal sealed record PublishedPack(string Tag, string Notes, ReleaseInfo Release, string ManifestSha256);
