using System.Globalization;

namespace GamblingTool.Core.Storage;

/// <summary>Timestamps are stored as sortable UTC ISO 8601 text, readable in any SQLite tool.</summary>
internal static class Iso
{
    public static string Format(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static DateTimeOffset Parse(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}
