using System.Globalization;
using System.Text;

namespace HealthTrack.Services;

/// <summary>
/// Writes report exports as CSV bytes: UTF-8 with a BOM (so Excel reads non-ASCII names), CRLF line endings and a header row.
/// Text cells are quoted when needed and neutralised against spreadsheet formulas; numbers are written as plain invariant numbers.
/// </summary>
public static class CsvWriter
{
    /// <summary>Header row first, then one line per row. Cells may be string, int, decimal, DateOnly, their nullable forms, or null.</summary>
    public static byte[] Write(IReadOnlyList<string> header, IEnumerable<object?[]> rows)
    {
        var sb = new StringBuilder();
        AppendLine(sb, header.Select(h => (object?)h));
        foreach (var row in rows)
        {
            AppendLine(sb, row);
        }

        var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        return [.. encoding.GetPreamble(), .. encoding.GetBytes(sb.ToString())];
    }

    private static void AppendLine(StringBuilder sb, IEnumerable<object?> cells)
    {
        sb.AppendJoin(',', cells.Select(Cell));
        sb.Append("\r\n");
    }

    private static string Cell(object? value) => value switch
    {
        null => string.Empty,
        string text => Text(text),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => Text(value.ToString() ?? string.Empty)
    };

    // The formula guard applies to text only, so a number such as -1.0 is never prefixed.
    private static string Text(string text)
    {
        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            text = "'" + text;
        }

        var needsQuotes = text.IndexOfAny([',', '"', '\r', '\n']) >= 0 || text.StartsWith(' ') || text.EndsWith(' ');
        return needsQuotes ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
    }
}
