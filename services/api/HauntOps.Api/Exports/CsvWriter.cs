using System.Globalization;

namespace HauntOps.Api.Exports;

/// <summary>
/// RFC 4180 CSV for spreadsheets: UTF-8 with a byte order mark, CRLF line ends, fields quoted when needed, and cells that
/// a spreadsheet would run as a formula (starting with =, +, -, @, tab or carriage return) prefixed with an apostrophe.
/// </summary>
public static class CsvWriter
{
    private static readonly char[] NeedsQuotes = [',', '"', '\n', '\r'];
    private static readonly char[] FormulaStarts = ['=', '+', '-', '@', '\t', '\r'];

    /// <summary>One CSV line, with its CRLF.</summary>
    public static string Line(IEnumerable<object?> cells) => string.Join(',', cells.Select(c => Cell(Text(c)))) + "\r\n";

    public static string Cell(string value)
    {
        var safe = value.Length > 0 && FormulaStarts.Contains(value[0]) ? "'" + value : value;
        return safe.IndexOfAny(NeedsQuotes) >= 0 ? "\"" + safe.Replace("\"", "\"\"") + "\"" : safe;
    }

    private static string Text(object? value) => value switch
    {
        null => "",
        DateTimeOffset d => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };
}
