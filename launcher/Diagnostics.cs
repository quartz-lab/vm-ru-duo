using System.Text.RegularExpressions;

namespace Duo;

internal enum LogLevel { Info, Success, Warning, Error }

internal sealed record LogLine(DateTimeOffset Time, LogLevel Level, string Text)
{
    internal string Format() => $"{Time:HH:mm:ss} [{Level switch
    {
        LogLevel.Warning => "ПРЕДУПР",
        LogLevel.Error => "ОШИБКА",
        LogLevel.Success => "OK",
        _ => "ИНФО"
    }}] {Text}";
}

internal static partial class Diagnostics
{
    private static readonly object LogLock = new();
    private static readonly object PendingLock = new();
    private static readonly string Session = $"launcher-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log";
    private static readonly Queue<LogLine> Pending = new();
    internal static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VM-RU Duo");
    internal static string LogDirectory => Path.Combine(Root, "logs");
    internal static string SessionPath => Path.Combine(LogDirectory, Session);

    internal static void Write(string message) => Record(LogLevel.Info, message);
    internal static void Success(string message) => Record(LogLevel.Success, message);
    internal static void Warn(string message) => Record(LogLevel.Warning, message);
    internal static void Error(string message) => Record(LogLevel.Error, message);

    internal static LogLine[] Drain()
    {
        lock (PendingLock)
        {
            var lines = Pending.ToArray();
            Pending.Clear();
            return lines;
        }
    }

    private static void Record(LogLevel level, string message)
    {
        var time = DateTimeOffset.Now;
        lock (LogLock)
        {
            foreach (var raw in message.Replace("\r\n", "\n").Split('\n'))
            {
                var safe = Url().Replace(raw, match =>
                    Uri.TryCreate(match.Value.TrimEnd('.', ',', ')'), UriKind.Absolute, out var address)
                        ? $"{address.Scheme}://{address.IdnHost}"
                        : "[URL]");
                safe = Credential().IsMatch(safe) ? "[строка содержит защищённые данные]" : safe;
                var line = new LogLine(time, level, safe);
                lock (PendingLock)
                {
                    if (Pending.Count == 2000) Pending.Dequeue();
                    Pending.Enqueue(line);
                }
                try
                {
                    Directory.CreateDirectory(LogDirectory);
                    var entry = $"{time:O} {line.Format()}{Environment.NewLine}";
                    File.AppendAllText(SessionPath, entry);
                    var path = Path.Combine(Root, "launcher.log");
                    if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                        File.Move(path, path + ".old", overwrite: true);
                    File.AppendAllText(path, entry);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    [GeneratedRegex(@"https?://[^\s""<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"\b(?:gh[pousr]_[a-z\d]+|github_pat_[a-z\d_]+|bearer\s+\S+)\b|\b(?:token|secret|password|passwd|authorization|cookie|api[-_ ]?key|join[-_ ]?code)\b[\s""']*[:=]|(?:--?)(?:password|token|key|secret|joincode)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex Credential();
}
