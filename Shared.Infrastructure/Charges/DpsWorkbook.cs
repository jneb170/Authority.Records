using System.Globalization;
using System.IO.Compression;
using System.Text;
using ExcelDataReader;

namespace Shared.Infrastructure.Charges;

/// <summary>Spreadsheet helpers shared by the DPS workbook readers (.xls and .xlsx).</summary>
internal static class DpsWorkbook
{
    public sealed record Sheet(string Name, List<object?[]> Rows);

    static DpsWorkbook()
    {
        // BIFF workbooks store text in Windows code pages (1252 for the DPS files).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>The most columns a sheet may declare: the DPS files use about 20.</summary>
    public const int MaxColumns = 100;

    /// <summary>The most rows read across the workbook's sheets: the DPS files hold a few thousand.</summary>
    public const int MaxRows = 50_000;

    /// <summary>
    /// The most an .xlsx may hold once unpacked: the UCR Offense Code Table unpacks to about 1.4 MB. The spreadsheet
    /// library reads a part such as the shared strings whole before the first row, and a part compresses without limit,
    /// so a small upload could otherwise ask for gigabytes before <see cref="MaxRows"/> is reached.
    /// </summary>
    public const long MaxUnpackedBytes = 16L * 1024 * 1024;

    /// <summary>
    /// Refuses an .xlsx (a zip) that unpacks to more than <see cref="MaxUnpackedBytes"/>, counting the bytes as they are
    /// unpacked, since the sizes the zip declares can lie. An .xls is not compressed, so the upload's own limit bounds it.
    /// The stream is left where it was.
    /// </summary>
    private static void EnsureUnpackedSizeFits(Stream content)
    {
        if (!content.CanSeek)
            return;
        var start = content.Position;
        Span<byte> signature = stackalloc byte[4];
        var isZip = content.ReadAtLeast(signature, 4, throwOnEndOfStream: false) == 4
            && signature[0] == (byte)'P' && signature[1] == (byte)'K' && signature[2] == 3 && signature[3] == 4;
        content.Position = start;
        if (!isZip)
            return;

        using (var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true))
        {
            var buffer = new byte[81920];
            long unpacked = 0;
            foreach (var entry in zip.Entries)
            {
                using var part = entry.Open();
                int read;
                while ((read = part.Read(buffer, 0, buffer.Length)) > 0)
                    if ((unpacked += read) > MaxUnpackedBytes)
                        throw new InvalidDataException(
                            $"the workbook unpacks to more than the {MaxUnpackedBytes / (1024 * 1024)} MB a DPS file can hold");
            }
        }
        content.Position = start;
    }

    /// <summary>
    /// Reads every sheet. Throws whatever the spreadsheet library throws for a file it cannot read. A workbook wider or
    /// longer than any DPS file is refused while it is read: a sheet can declare a million empty rows in a few bytes, and
    /// the library would hand each one over, and an .xlsx is refused first if it unpacks to more than any DPS file
    /// (<see cref="MaxUnpackedBytes"/>) (roadmap 1.25 PR 14, which put the imports on the HTTP API).
    /// </summary>
    public static List<Sheet> ReadSheets(Stream content)
    {
        EnsureUnpackedSizeFits(content);
        using var reader = ExcelReaderFactory.CreateReader(content);
        var sheets = new List<Sheet>();
        var rowsRead = 0;
        do
        {
            if (reader.FieldCount > MaxColumns)
                throw new InvalidDataException($"a sheet has {reader.FieldCount} columns, more than the {MaxColumns} a DPS file can have");
            var rows = new List<object?[]>();
            while (reader.Read())
            {
                if (++rowsRead > MaxRows)
                    throw new InvalidDataException($"the workbook has more than the {MaxRows} rows a DPS file can have");
                var cells = new object?[reader.FieldCount];
                for (var c = 0; c < reader.FieldCount; c++)
                    cells[c] = reader.GetValue(c);
                rows.Add(cells);
            }

            sheets.Add(new Sheet(reader.Name ?? string.Empty, rows));
        }
        while (reader.NextResult());

        return sheets;
    }

    /// <summary>
    /// Finds the first row, among the first <paramref name="searchRows"/>, holding every header in
    /// <paramref name="headers"/> (case-insensitive, exact text), and returns its index and column positions.
    /// </summary>
    public static (int Row, Dictionary<string, int> Columns)? FindHeader(Sheet sheet, IReadOnlyList<string> headers, int searchRows = 10)
    {
        for (var r = 0; r < Math.Min(searchRows, sheet.Rows.Count); r++)
        {
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var cells = sheet.Rows[r];
            for (var c = 0; c < cells.Length; c++)
            {
                var text = Text(cells, c);
                var match = headers.FirstOrDefault(h => string.Equals(h, text, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                    columns.TryAdd(match, c);
            }

            if (headers.All(columns.ContainsKey))
                return (r, columns);
        }

        return null;
    }

    public static string Text(object?[] cells, int column) =>
        column < cells.Length
            ? cells[column] switch
            {
                null => string.Empty,
                double d => d.ToString(CultureInfo.InvariantCulture),
                var v => Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty,
            }
            : string.Empty;

    /// <summary>
    /// An eight-digit DPS offense code. Codes are text in the offense code list but numbers in the UCR table
    /// (and in any re-saved copy), which drops the leading zeros.
    /// </summary>
    public static string OffenseCode(object?[] cells, int column) =>
        column < cells.Length && cells[column] is double d && d >= 0 && d == Math.Floor(d) && d < 100_000_000
            ? ((long)d).ToString("D8", CultureInfo.InvariantCulture)
            : Text(cells, column);
}
