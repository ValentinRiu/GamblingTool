using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GamblingTool.Core.Logging;

public enum LogLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>Where the application writes what it does, for diagnosis.</summary>
public interface IAppLog
{
    void Write(LogLevel level, string message);
}

public static class AppLogExtensions
{
    public static void Info(this IAppLog log, string message) => log.Write(LogLevel.Info, message);

    public static void Warning(this IAppLog log, string message) => log.Write(LogLevel.Warning, message);

    public static void Error(this IAppLog log, string message) => log.Write(LogLevel.Error, message);

    public static void Error(this IAppLog log, string message, Exception exception) =>
        log.Write(LogLevel.Error, $"{message}{Environment.NewLine}{exception}");
}

/// <summary>A log that drops everything.</summary>
public sealed class NullLog : IAppLog
{
    public static readonly NullLog Instance = new();

    public void Write(LogLevel level, string message)
    {
    }
}

/// <summary>Masks secrets: the given values wherever they appear, and any "apiKey=…" query parameter.</summary>
public static partial class LogRedaction
{
    public const string Mask = "***";

    [GeneratedRegex(@"(apiKey=)[^&\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex ApiKeyParameter();

    public static string Redact(string message, IEnumerable<string?> secrets)
    {
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrWhiteSpace(secret))
            {
                message = message.Replace(secret, Mask, StringComparison.Ordinal);
            }
        }
        return ApiKeyParameter().Replace(message, "$1" + Mask);
    }
}

/// <summary>Passes messages on to another log with the secrets masked.</summary>
public sealed class RedactingLog(IAppLog inner, Func<IEnumerable<string?>> secrets) : IAppLog
{
    public void Write(LogLevel level, string message) =>
        inner.Write(level, LogRedaction.Redact(message, secrets()));
}

/// <summary>
/// Writes one file per Paris day, "{prefix}-2026-12-04.log", in a directory. A day's file that reaches
/// <see cref="MaxFileBytes"/> continues in "{prefix}-2026-12-04.1.log", ".2.log"… Files of days older than
/// <see cref="RetainedDays"/> are deleted. Several processes may write to the same directory: each write opens the
/// file in append mode and shares it.
/// </summary>
public sealed class FileLog : IAppLog
{
    public const int DefaultRetainedDays = 30;
    public const long DefaultMaxFileBytes = 5 * 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly string _directory;
    private readonly string _prefix;
    private readonly TimeProvider _time;
    private DateOnly? _cleanedFor;

    public FileLog(string directory, string prefix, TimeProvider? time = null,
        int retainedDays = DefaultRetainedDays, long maxFileBytes = DefaultMaxFileBytes)
    {
        _directory = directory;
        _prefix = prefix;
        _time = time ?? TimeProvider.System;
        RetainedDays = retainedDays;
        MaxFileBytes = maxFileBytes;
    }

    public int RetainedDays { get; }

    public long MaxFileBytes { get; }

    public void Write(LogLevel level, string message)
    {
        var now = ParisTime.ToParis(_time.GetUtcNow());
        var day = DateOnly.FromDateTime(now.DateTime);
        var label = level switch
        {
            LogLevel.Warning => "WARN ",
            LogLevel.Error => "ERROR",
            _ => "INFO ",
        };
        var lines = message.ReplaceLineEndings("\n").Split('\n');
        var text = new StringBuilder()
            .Append(now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
            .Append(' ').Append(label).Append(' ').Append(lines[0]).Append(Environment.NewLine);
        foreach (var line in lines.Skip(1))
        {
            text.Append("    ").Append(line).Append(Environment.NewLine);
        }

        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                if (_cleanedFor != day)
                {
                    DeleteOldFiles(day);
                    _cleanedFor = day;
                }
                using var stream = new FileStream(CurrentFile(day), FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete);
                var bytes = Encoding.UTF8.GetBytes(text.ToString());
                stream.Write(bytes);
            }
            catch (IOException)
            {
                // Logging must never break the collector.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>The day's file that still has room.</summary>
    private string CurrentFile(DateOnly day)
    {
        var stem = $"{_prefix}-{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
        for (var index = 0; ; index++)
        {
            var path = Path.Combine(_directory, index == 0 ? $"{stem}.log" : $"{stem}.{index}.log");
            var file = new FileInfo(path);
            if (!file.Exists || file.Length < MaxFileBytes)
            {
                return path;
            }
        }
    }

    private void DeleteOldFiles(DateOnly today)
    {
        var oldest = today.AddDays(-(RetainedDays - 1));
        foreach (var path in Directory.EnumerateFiles(_directory, $"{_prefix}-*.log"))
        {
            var name = Path.GetFileName(path);
            if (name.Length >= _prefix.Length + 11 &&
                DateOnly.TryParseExact(name.AsSpan(_prefix.Length + 1, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var day) &&
                day < oldest)
            {
                File.Delete(path);
            }
        }
    }
}
