using System.Globalization;

namespace Duo;

internal sealed record LauncherStatus(string Message, DownloadStatus? Download = null, bool IsError = false)
{
    public override string ToString() => Download is null ? Message : $"{Message} · {Download.Details}";
}

internal sealed record DownloadStatus(int Completed, int Count, long Received, long? Total, double BytesPerSecond)
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");

    internal double? Fraction => Total > 0 ? Math.Clamp((double)Received / Total.Value, 0, 1) : null;

    internal string CompactDetails
    {
        get
        {
            var percent = Fraction is double fraction ? $"{(int)(fraction * 100)}% · " : "";
            return $"{Completed}/{Count} · {percent}{Mb(BytesPerSecond)} МБ/с";
        }
    }

    internal string Details
    {
        get
        {
            var volume = Mb(Received);
            if (Total is long total) volume += " / " + Mb(total);
            var percent = Fraction is double fraction ? $"   ·   {(int)(fraction * 100)}%" : "";
            return $"{Completed}/{Count} пак.   ·   {volume} МБ{percent}   ·   {Mb(BytesPerSecond)} МБ/с";
        }
    }

    private static string Mb(double bytes) => (bytes / 1_000_000).ToString("0.0", Russian);
}
