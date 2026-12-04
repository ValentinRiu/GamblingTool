using System.Globalization;
using System.Text;

namespace GamblingTool.Core.Export;

public enum ExportKind
{
    Bets,
    Odds,
}

public enum CsvFormat
{
    /// <summary>Comma separator, decimal point, UTC ISO 8601 times: for Python, R, DB tools.</summary>
    Standard,

    /// <summary>
    /// Semicolon separator, decimal comma, Paris local times ("2026-12-02 08:00:00"): what Excel in French opens
    /// directly. Files are written in UTF-8 with a byte order mark so that Excel reads accents right.
    /// </summary>
    Excel,
}

/// <summary>
/// A period to export, by bet placement time (bets) or capture time (odds): from <see cref="From"/> included to
/// <see cref="To"/> excluded. Null bounds are open.
/// </summary>
public sealed record ExportPeriod(DateTimeOffset? From = null, DateTimeOffset? To = null)
{
    public static readonly ExportPeriod All = new();

    /// <summary>Whole Paris calendar days, both included: from the first day's midnight to the day after the last.</summary>
    public static ExportPeriod ParisDays(DateOnly? first, DateOnly? last) => new(
        first is { } f ? ParisTime.At(f, TimeOnly.MinValue) : null,
        last is { } l ? ParisTime.At(l.AddDays(1), TimeOnly.MinValue) : null);
}

/// <summary>Writes rows as CSV in one of the <see cref="CsvFormat"/>s.</summary>
internal sealed class CsvWriter(TextWriter writer, CsvFormat format)
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    private char Separator => format == CsvFormat.Excel ? ';' : ',';

    /// <summary>The encoding files of this format are written in.</summary>
    public static Encoding EncodingFor(CsvFormat format) => new UTF8Encoding(format == CsvFormat.Excel);

    public void Row(IEnumerable<object?> values)
    {
        writer.Write(string.Join(Separator, values.Select(Field)));
        writer.Write("\r\n");
    }

    private string Field(object? value)
    {
        var text = value switch
        {
            null => "",
            decimal d => d.ToString(format == CsvFormat.Excel ? French : CultureInfo.InvariantCulture),
            DateTimeOffset t => format == CsvFormat.Excel
                ? ParisTime.ToParis(t).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : t.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "",
        };
        return text.IndexOfAny([Separator, '"', '\r', '\n']) >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }
}
