using System.Text;

namespace Modules.Records.Application.Printing.Export;

/// <summary>
/// Writes an RFC 4180 CSV file (1.7): UTF-8 with a byte-order mark so spreadsheet programs read accented names,
/// CRLF line ends, every field quoted when it holds a comma, quote or line break. A text field that a spreadsheet
/// would read as a formula (starting with <c>=</c>, <c>+</c>, <c>-</c>, <c>@</c>, a tab or a carriage return) is
/// prefixed with an apostrophe, following the OWASP guidance on CSV injection: record numbers, names and addresses
/// are typed in by users.
/// </summary>
public static class Csv
{
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public static byte[] Write(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows, IEnumerable<string>? notes = null)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(rows);

        var text = new StringBuilder();
        AppendRow(text, headers);
        foreach (var row in rows)
        {
            if (row.Count != headers.Count)
                throw new ArgumentException("Every row has one value per column.", nameof(rows));
            AppendRow(text, row);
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

    private static void AppendRow(StringBuilder text, IReadOnlyList<string?> values)
    {
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0) text.Append(',');
            text.Append(Field(values[i]));
        }
        text.Append("\r\n");
    }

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
