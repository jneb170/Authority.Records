using Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;

namespace Shared.Infrastructure.Charges;

/// <summary>
/// Reads the DPS Texas UCR Offense Code Table (<c>txucroffensecodetable.xlsx</c>). The workbook has an
/// Information sheet (the legend), a NIBRS Offense Codes sheet, an Updates sheet and the mapping itself on
/// "TX Code Table MM.YYYY": Offense Code, Literal, Citation, Statute, L/D, NIBRS Offense Code. Offense codes
/// are stored as numbers there, so leading zeros are restored.
/// </summary>
internal sealed class DpsNibrsMappingWorkbookReader : IDpsNibrsMappingFileReader
{
    private const string CodeHeader = "Offense Code";
    private const string LiteralHeader = "Literal";
    private const string NibrsHeader = "NIBRS Offense Code";
    private static readonly string[] RequiredHeaders = [CodeHeader, LiteralHeader, "Citation", "Statute", "L/D", NibrsHeader];

    public DpsNibrsMappingFile Read(Stream content)
    {
        List<DpsWorkbook.Sheet> sheets;
        try
        {
            sheets = DpsWorkbook.ReadSheets(content);
        }
        catch (Exception ex)
        {
            throw new DpsOffenseCodeFileException(
                $"The file could not be read as an Excel workbook ({ex.Message}). Upload the .xlsx file from the DPS NIBRS Technical Documentation page.");
        }

        // The Updates sheet has similar headers ("NIBRS Codes", "NIBRS Offense Codes") but lists only changes.
        var candidates = sheets
            .OrderByDescending(s => s.Name.StartsWith("TX Code Table", StringComparison.OrdinalIgnoreCase))
            .Select(s => (Sheet: s, Header: DpsWorkbook.FindHeader(s, RequiredHeaders)))
            .Where(s => s.Header is not null);
        var (sheet, header) = candidates.FirstOrDefault();
        if (sheet is null || header is null)
            throw new DpsOffenseCodeFileException(
                $"No sheet has the columns {string.Join(", ", RequiredHeaders)}. This does not look like the Texas UCR Offense Code Table " +
                "(the offense code list itself is imported with \"Import DPS list\").");

        var columns = header.Value.Columns;
        var rows = new List<DpsNibrsMappingRow>();
        for (var r = header.Value.Row + 1; r < sheet.Rows.Count; r++)
        {
            var cells = sheet.Rows[r];
            var code = DpsWorkbook.OffenseCode(cells, columns[CodeHeader]);
            var literal = DpsWorkbook.Text(cells, columns[LiteralHeader]);
            var nibrs = DpsWorkbook.Text(cells, columns[NibrsHeader]);
            if (code.Length == 0 && literal.Length == 0 && nibrs.Length == 0)
                continue;

            rows.Add(new DpsNibrsMappingRow(
                r + 1, code, literal,
                DpsWorkbook.Text(cells, columns["Citation"]),
                DpsWorkbook.Text(cells, columns["Statute"]),
                DpsWorkbook.Text(cells, columns["L/D"]),
                nibrs));
        }

        return new DpsNibrsMappingFile(sheet.Name, rows);
    }
}
