using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ExcelDataReader;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;

namespace Shared.Infrastructure.Charges;

/// <summary>
/// Reads the DPS offense code workbook (Appendix K, <c>vNNoffensecodes.xls</c>, Excel 97-2003 format).
/// The Version 20 file has three sheets holding the same rows in code, alphabetical and statute order,
/// each with a title row ("Version 20 Code Order") and a header row
/// (Code, Literal, Citation, Statute, L/D). The version number is taken from the sheet title.
/// </summary>
internal sealed partial class DpsOffenseCodeWorkbookReader : IDpsOffenseCodeFileReader
{
    private static readonly string[] RequiredHeaders = ["Code", "Literal", "Citation", "Statute", "L/D"];
    private const int HeaderSearchRows = 10;

    static DpsOffenseCodeWorkbookReader()
    {
        // BIFF workbooks store text in Windows code pages (1252 for the DPS file).
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public DpsOffenseCodeFile Read(Stream content)
    {
        List<Sheet> sheets;
        try
        {
            using var reader = ExcelReaderFactory.CreateReader(content);
            sheets = ReadSheets(reader);
        }
        catch (Exception ex) when (ex is not DpsOffenseCodeFileException)
        {
            throw new DpsOffenseCodeFileException(
                $"The file could not be read as an Excel workbook ({ex.Message}). Upload the .xls file from the DPS Appendix K page.");
        }

        var sheet = sheets.FirstOrDefault(s => s.Version is not null && s.Name.Contains("Code Order", StringComparison.OrdinalIgnoreCase))
                    ?? sheets.FirstOrDefault(s => s.Version is not null)
                    ?? throw new DpsOffenseCodeFileException(
                        "No sheet titled \"Version NN ...\" was found. This does not look like the DPS offense code workbook " +
                        "(the changes workbook and the Class C list are separate files).");

        var header = FindHeader(sheet)
            ?? throw new DpsOffenseCodeFileException(
                $"Sheet \"{sheet.Name}\" has no header row with the columns {string.Join(", ", RequiredHeaders)}.");

        var rows = new List<DpsOffenseCodeRow>();
        for (var r = header.Row + 1; r < sheet.Rows.Count; r++)
        {
            var cells = sheet.Rows[r];
            string Cell(string name) => Text(cells, header.Columns[name]);

            var values = RequiredHeaders.Select(Cell).ToArray();
            if (values.All(string.IsNullOrWhiteSpace))
                continue;

            rows.Add(new DpsOffenseCodeRow(
                RowNumber: r + 1,
                Code: Code(cells, header.Columns["Code"]),
                Literal: Cell("Literal"),
                Citation: Cell("Citation"),
                Statute: Cell("Statute"),
                LevelDegree: Cell("L/D")));
        }

        return new DpsOffenseCodeFile(sheet.Version!.Value, rows);
    }

    private sealed record Sheet(string Name, int? Version, List<object?[]> Rows);

    private sealed record Header(int Row, Dictionary<string, int> Columns);

    private static List<Sheet> ReadSheets(IExcelDataReader reader)
    {
        var sheets = new List<Sheet>();
        do
        {
            var rows = new List<object?[]>();
            while (reader.Read())
            {
                var cells = new object?[reader.FieldCount];
                for (var c = 0; c < reader.FieldCount; c++)
                    cells[c] = reader.GetValue(c);
                rows.Add(cells);
            }

            var name = reader.Name ?? string.Empty;
            var title = rows.Count > 0 ? Text(rows[0], 0) : string.Empty;
            var version = VersionOf(name) ?? VersionOf(title);
            sheets.Add(new Sheet(name, version, rows));
        }
        while (reader.NextResult());

        return sheets;
    }

    private static int? VersionOf(string text)
    {
        var match = VersionPattern().Match(text);
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    private static Header? FindHeader(Sheet sheet)
    {
        for (var r = 0; r < Math.Min(HeaderSearchRows, sheet.Rows.Count); r++)
        {
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var cells = sheet.Rows[r];
            for (var c = 0; c < cells.Length; c++)
            {
                var text = Text(cells, c);
                var match = RequiredHeaders.FirstOrDefault(h => string.Equals(h, text, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                    columns.TryAdd(match, c);
            }

            if (RequiredHeaders.All(columns.ContainsKey))
                return new Header(r, columns);
        }

        return null;
    }

    private static string Text(object?[] cells, int column) =>
        column < cells.Length
            ? cells[column] switch
            {
                null => string.Empty,
                double d => d.ToString(CultureInfo.InvariantCulture),
                var v => Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty,
            }
            : string.Empty;

    /// <summary>Codes are text in the DPS file, but a re-saved copy may hold them as numbers and drop leading zeros.</summary>
    private static string Code(object?[] cells, int column) =>
        column < cells.Length && cells[column] is double d && d >= 0 && d == Math.Floor(d) && d < 100_000_000
            ? ((long)d).ToString("D8", CultureInfo.InvariantCulture)
            : Text(cells, column);

    [GeneratedRegex(@"\bVersion\s+(\d{1,3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex VersionPattern();
}
