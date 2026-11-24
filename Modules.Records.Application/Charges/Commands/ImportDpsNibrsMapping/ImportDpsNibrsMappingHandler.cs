using System.Text.RegularExpressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Charges.Commands.ImportDpsNibrsMapping;

/// <summary>
/// Applies the Texas UCR Offense Code Table to the current DPS rows (see the texas-arrest-to-court skill):
/// <list type="bullet">
/// <item>Rows are matched on the DPS offense code. Only current rows (no end date) are mapped; the table is
/// published for the current offense code list.</item>
/// <item>A row whose statute or level differs from the catalog row, or whose literal and citation both differ,
/// describes a different offense (the table and the catalog are from different list versions) and is not applied.
/// The two DPS files are maintained separately and disagree in places (a typo fixed in one, a subsection letter in
/// the other), so a row where only the literal or only the citation differs is applied and reported as a note.</item>
/// <item>The whole file is rejected if any NIBRS cell cannot be read. Re-importing the same table changes nothing.</item>
/// </list>
/// </summary>
public sealed partial class ImportDpsNibrsMappingHandler
    : IRequestHandler<ImportDpsNibrsMappingCommand, DpsNibrsMappingImportResult>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IDpsNibrsMappingFileReader _reader;

    public ImportDpsNibrsMappingHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IDpsNibrsMappingFileReader reader)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _reader = reader;
    }

    public async Task<DpsNibrsMappingImportResult> Handle(ImportDpsNibrsMappingCommand request, CancellationToken cancellationToken)
    {
        await DpsListAvailability.EnsureAsync(_dbContext, _tenantProvider.GetAgencyId(), cancellationToken);

        DpsNibrsMappingFile file;
        using (var stream = new MemoryStream(request.Content, writable: false))
            file = _reader.Read(stream);

        var rows = Normalize(file.Rows);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        var current = (await _dbContext.Charges
                .Where(c => c.JurisdictionId == jurisdictionId &&
                            c.AgencyId == agencyId &&
                            c.DpsListVersion != null &&
                            c.EffectiveTo == null)
                .ToListAsync(cancellationToken))
            .GroupBy(c => c.DpsOffenseCode!)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.EffectiveFrom).First(), StringComparer.Ordinal);

        int mapped = 0, unchanged = 0, notInCatalog = 0;
        var conflicts = new List<string>();
        var notes = new List<string>();

        foreach (var row in rows)
        {
            if (!current.TryGetValue(row.Code, out var charge))
            {
                notInCatalog++;
                continue;
            }

            var literalDiffers = !string.Equals(CollapseSpaces(charge.OffenseName), row.Literal, StringComparison.OrdinalIgnoreCase);
            var citationDiffers = !SameCitation(charge.StatuteCitation ?? string.Empty, row.Citation);
            if (!string.Equals(charge.StatuteCode, row.Statute, StringComparison.OrdinalIgnoreCase) ||
                charge.OffenseLevel != row.Level ||
                (literalDiffers && citationDiffers))
            {
                conflicts.Add(
                    $"{row.Code}: the table has \"{row.Literal}\" {row.Statute} {row.Citation} {row.Level?.ToDpsCode() ?? "?"} but the catalog row " +
                    $"(list version {charge.DpsListVersion}) has \"{charge.OffenseName}\" {charge.StatuteCode} {charge.StatuteCitation} {charge.OffenseLevel?.ToDpsCode()}. " +
                    "Import the offense code list the table was published for.");
                continue;
            }

            if (literalDiffers)
                notes.Add($"{row.Code}: the table spells the literal \"{row.Literal}\"; the catalog keeps the offense code list's \"{charge.OffenseName}\".");
            if (citationDiffers)
                notes.Add($"{row.Code}: the table cites {row.Statute} {row.Citation}; the catalog keeps the offense code list's {charge.StatuteCode} {charge.StatuteCitation}.");

            if (charge.ApplyNibrsMapping(row.Mapping.Kind, row.Mapping.Codes, row.Mapping.Text))
                mapped++;
            else
                unchanged++;
        }

        var inFile = rows.Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        var withoutMapping = current.Keys.Count(code => !inFile.Contains(code));

        if (mapped > 0)
            await _dbContext.SaveChangesAsync(cancellationToken);

        return new DpsNibrsMappingImportResult(
            file.SheetName, rows.Count, mapped, unchanged, notInCatalog, withoutMapping, conflicts, notes);
    }

    private sealed record ValidRow(string Code, string Literal, string Citation, string Statute, OffenseLevel? Level, DpsNibrsMapping Mapping);

    private static List<ValidRow> Normalize(IReadOnlyList<DpsNibrsMappingRow> rows)
    {
        var problems = new List<string>();
        var valid = new List<ValidRow>(rows.Count);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var code = row.Code.Trim();
            if (!EightDigits().IsMatch(code))
                problems.Add($"Row {row.RowNumber}: offense code '{code}' is not eight digits.");
            else if (!seen.TryAdd(code, row.RowNumber))
                problems.Add($"Row {row.RowNumber}: offense code {code} repeats row {seen[code]}.");

            // An unreadable L/D is not this importer's business; such a row simply cannot match a catalog row.
            OffenseLevel? level = OffenseLevels.TryFromDpsCode(row.LevelDegree, out var parsed) ? parsed : null;

            if (!DpsNibrsMappingText.TryParse(row.NibrsText, out var mapping, out var problem))
                problems.Add($"Row {row.RowNumber}: {code}: {problem}.");
            else
                valid.Add(new ValidRow(
                    code, CollapseSpaces(row.Literal), row.Citation.Trim(), row.Statute.Trim().ToUpperInvariant(), level, mapping));
        }

        if (rows.Count == 0)
            problems.Add("The file has no offense code rows.");

        if (problems.Count > 0)
            throw new DpsOffenseCodeFileException("The Texas UCR Offense Code Table was not imported.", problems);

        return valid;
    }

    /// <summary>
    /// The table stores some citations as numbers, so Excel drops trailing zeros (TC 154.520 reads 154.52), and
    /// spacing varies (<c>32.60 (c)(2)</c>). Neither is a different citation.
    /// </summary>
    private static bool SameCitation(string catalog, string table)
    {
        var a = Whitespace().Replace(catalog, string.Empty);
        var b = Whitespace().Replace(table, string.Empty);
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase))
            return true;

        return decimal.TryParse(a, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var x) &&
               decimal.TryParse(b, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var y) &&
               x == y;
    }

    private static string CollapseSpaces(string value) => MultipleSpaces().Replace(value.Trim(), " ");

    [GeneratedRegex(@"^\d{8}$")]
    private static partial Regex EightDigits();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultipleSpaces();
}
