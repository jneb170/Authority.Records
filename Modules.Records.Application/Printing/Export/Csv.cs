using System.Globalization;
using System.Text;

namespace Modules.Records.Application.Printing.Export;

/// <summary>
/// Writes an RFC 4180 CSV file (1.7): UTF-8 with a byte-order mark so spreadsheet programs read accented names,
/// CRLF line ends, every field quoted when it holds a comma, quote or line break. A text field that a spreadsheet
/// would read as a formula (starting with <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, a tab or a carriage return) is
/// prefixed with an apostrophe, following the OWASP guidance on CSV injection: record numbers, names and addresses
/// are typed in by users. A column the caller names as numeric (a report's figures, never typed text) keeps a plain
/// number such as <c>-20.0</c> as it is, so a negative figure stays a number in the spreadsheet.
/// </summary>
public static class Csv
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    /// <param name="numericColumns">Columns whose values are figures the server computed: a plain number there is written as is.</param>
    public static byte[] Write(
        IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows, IEnumerable<string>? notes = null,
        IReadOnlySet<int>? numericColumns = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);

        var text = new StringBuilder();
        AppendRow(text, headers);
        foreach (var row in rows)
        {
            if (row.Count != headers.Count)
                throw new ArgumentException("Every row has one value per column.", nameof(rows));
            AppendRow(text, row, numericColumns);
        }

        // Notes (rows withheld, a capped list) go last, in the first column, so the data rows above stay a table.
        foreach (var note in notes ?? [])
            AppendRow(text, [note]);

        var preamble = Utf8WithBom.GetPreamble();
        var body = Utf8WithBom.GetBytes(text.ToString());
        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        return bytes;
    }

    private static void AppendRow(StringBuilder text, IReadOnlyList<string?> values, IReadOnlySet<int>? numericColumns = null)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0) text.Append(',');
            var value = values[i];
            text.Append(numericColumns is not null && numericColumns.Contains(i) && IsPlainNumber(value) ? value : Field(value));
        }
        text.Append("\r\n");
    }

    /// <summary>A number with at most a leading minus sign and a decimal point: never read as a formula.</summary>
    private static bool IsPlainNumber(string? value) =>
        !string.IsNullOrEmpty(value)
        && decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _)
        && value[0] is '-' or (>= '0' and <= '9');

    /// <summary>One field, neutralised and quoted as needed.</summary>
    public static string Field(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;

        var needsQuotes = value.AsSpan().IndexOfAny(",\"\r\n") >= 0;
        return needsQuotes ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }
}
