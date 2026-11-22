using System.Globalization;
using System.Text.RegularExpressions;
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

    public DpsOffenseCodeFile Read(Stream content)
    {
        List<(DpsWorkbook.Sheet Sheet, int? Version)> sheets;
        try
        {
            sheets = DpsWorkbook.ReadSheets(content)
                .Select(s => (s, VersionOf(s.Name) ?? VersionOf(s.Rows.Count > 0 ? DpsWorkbook.Text(s.Rows[0], 0) : string.Empty)))
                .ToList();
        }
        catch (Exception ex)
        {
            throw new DpsOffenseCodeFileException(
                $"The file could not be read as an Excel workbook ({ex.Message}). Upload the .xls file from the DPS Appendix K page.");
        }

        var (sheet, version) = sheets.FirstOrDefault(s => s.Version is not null && s.Sheet.Name.Contains("Code Order", StringComparison.OrdinalIgnoreCase));
        if (sheet is null)
            (sheet, version) = sheets.FirstOrDefault(s => s.Version is not null);
        if (sheet is null)
            throw new DpsOffenseCodeFileException(
                "No sheet titled \"Version NN ...\" was found. This does not look like the DPS offense code workbook " +
                "(the changes workbook, the Class C list and the UCR offense code table are separate files).");

        var header = DpsWorkbook.FindHeader(sheet, RequiredHeaders)
            ?? throw new DpsOffenseCodeFileException(
                $"Sheet \"{sheet.Name}\" has no header row with the columns {string.Join(", ", RequiredHeaders)}.");

        var rows = new List<DpsOffenseCodeRow>();
        for (var r = header.Row + 1; r < sheet.Rows.Count; r++)
        {
            var cells = sheet.Rows[r];
            string Cell(string name) => DpsWorkbook.Text(cells, header.Columns[name]);

            if (RequiredHeaders.Select(Cell).All(string.IsNullOrWhiteSpace))
                continue;

            rows.Add(new DpsOffenseCodeRow(
                RowNumber: r + 1,
                Code: DpsWorkbook.OffenseCode(cells, header.Columns["Code"]),
                Literal: Cell("Literal"),
                Citation: Cell("Citation"),
                Statute: Cell("Statute"),
                LevelDegree: Cell("L/D")));
        }

        return new DpsOffenseCodeFile(version!.Value, rows);
    }

    private static int? VersionOf(string text)
    {
        var match = VersionPattern().Match(text);
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : null;
    }

    [GeneratedRegex(@"\bVersion\s+(\d{1,3})\b", RegexOptions.IgnoreCase)]
    private static partial Regex VersionPattern();
}
