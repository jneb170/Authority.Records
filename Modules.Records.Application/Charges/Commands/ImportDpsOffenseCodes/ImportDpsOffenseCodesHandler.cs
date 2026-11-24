using System.Text.RegularExpressions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.Commands.ImportDpsOffenseCodes;

/// <summary>
/// Applies a DPS offense code list to the agency's catalog. Rules (see the texas-arrest-to-court skill):
/// <list type="bullet">
/// <item>Rows are keyed on DPS code plus effective date. A DPS row is never edited.</item>
/// <item>A code whose literal, statute or level changed: the current row is closed the day before the
/// list's effective date and a new row is added.</item>
/// <item>A current code missing from the file is closed the same way.</item>
/// <item>Re-importing the same file with the same date changes nothing.</item>
/// <item>The whole file is rejected if any row cannot be read; nothing is half-imported.</item>
/// </list>
/// </summary>
public sealed partial class ImportDpsOffenseCodesHandler
    : IRequestHandler<ImportDpsOffenseCodesCommand, DpsOffenseCodeImportResult>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IDpsOffenseCodeFileReader _reader;

    public ImportDpsOffenseCodesHandler(
        IApplicationDbContext dbContext,
        ITenantProvider tenantProvider,
        IDpsOffenseCodeFileReader reader)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _reader = reader;
    }

    public async Task<DpsOffenseCodeImportResult> Handle(ImportDpsOffenseCodesCommand request, CancellationToken cancellationToken)
    {
        await DpsListAvailability.EnsureAsync(_dbContext, _tenantProvider.GetAgencyId(), cancellationToken);

        DpsOffenseCodeFile file;
        using (var stream = new MemoryStream(request.Content, writable: false))
            file = _reader.Read(stream);

        var effectiveFrom = request.EffectiveFrom
            ?? DpsOffenseCodeListVersions.KnownEffectiveDate(file.Version)
            ?? throw new DpsOffenseCodeFileException(
                $"The effective date of DPS offense code list version {file.Version} is not known to this release. Enter the date from the DPS Appendix K page.");

        var rows = Normalize(file.Rows);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        var dpsRows = await _dbContext.Charges
            .Where(c => c.JurisdictionId == jurisdictionId &&
                        c.AgencyId == agencyId &&
                        c.DpsListVersion != null)
            .ToListAsync(cancellationToken);

        var later = dpsRows.Where(c => c.EffectiveFrom > effectiveFrom).OrderByDescending(c => c.EffectiveFrom).FirstOrDefault();
        if (later is not null)
            throw new DpsOffenseCodeFileException(
                $"The catalog already holds DPS list version {later.DpsListVersion} effective {later.EffectiveFrom:yyyy-MM-dd}, " +
                $"which is later than {effectiveFrom:yyyy-MM-dd}. Lists must be imported in date order.");

        var current = dpsRows
            .Where(c => c.EffectiveTo is null)
            .GroupBy(c => c.DpsOffenseCode!)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.EffectiveFrom).First());

        int added = 0, unchanged = 0, superseded = 0, retired = 0;
        var conflicts = new List<string>();

        foreach (var row in rows)
        {
            if (current.TryGetValue(row.Code, out var existing))
            {
                if (existing.HasSameDpsContent(row.Literal, row.Statute, row.Citation, row.Level))
                {
                    unchanged++;
                    continue;
                }

                if (existing.EffectiveFrom >= effectiveFrom)
                {
                    conflicts.Add(
                        $"{row.Code} changed ({existing.OffenseName} / {existing.StatuteCode} {existing.StatuteCitation} / {existing.OffenseLevel?.ToDpsCode()} " +
                        $"to {row.Literal} / {row.Statute} {row.Citation} / {row.Level.ToDpsCode()}) but the row already in the catalog has the same effective date. " +
                        "Import the revised file with its revision date.");
                    continue;
                }

                existing.EndEffectivePeriod(effectiveFrom);
                superseded++;
            }
            else
            {
                added++;
            }

            _dbContext.Charges.Add(Charge.FromDpsList(
                jurisdictionId, agencyId, row.Code, row.Literal, row.Statute, row.Citation, row.Level, file.Version, effectiveFrom));
        }

        var inFile = rows.Select(r => r.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var (code, existing) in current.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (inFile.Contains(code))
                continue;

            if (existing.EffectiveFrom >= effectiveFrom)
            {
                conflicts.Add($"{code} ({existing.OffenseName}) is not in this file but was loaded with the same effective date. Import the revised file with its revision date.");
                continue;
            }

            existing.EndEffectivePeriod(effectiveFrom);
            retired++;
        }

        if (added + superseded + retired > 0)
            await _dbContext.SaveChangesAsync(cancellationToken);

        return new DpsOffenseCodeImportResult(
            file.Version, effectiveFrom, rows.Count, added, unchanged, superseded, retired, conflicts);
    }

    private sealed record ValidRow(string Code, string Literal, string Citation, string Statute, OffenseLevel Level);

    private static List<ValidRow> Normalize(IReadOnlyList<DpsOffenseCodeRow> rows)
    {
        var problems = new List<string>();
        var valid = new List<ValidRow>(rows.Count);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var code = row.Code.Trim();
            var literal = CollapseSpaces(row.Literal);
            var citation = row.Citation.Trim();
            var statute = row.Statute.Trim().ToUpperInvariant();

            if (!EightDigits().IsMatch(code))
                problems.Add($"Row {row.RowNumber}: offense code '{code}' is not eight digits.");
            else if (!seen.TryAdd(code, row.RowNumber))
                problems.Add($"Row {row.RowNumber}: offense code {code} repeats row {seen[code]}.");

            if (literal.Length == 0)
                problems.Add($"Row {row.RowNumber}: offense code {code} has no literal.");
            if (literal.Length > 200)
                problems.Add($"Row {row.RowNumber}: the literal of {code} is longer than 200 characters.");
            if (statute.Length is 0 or > 10)
                problems.Add($"Row {row.RowNumber}: statute '{statute}' of {code} is not a DPS statute abbreviation.");
            if (citation.Length > 50)
                problems.Add($"Row {row.RowNumber}: citation of {code} is longer than 50 characters.");
            if (!OffenseLevels.TryFromDpsCode(row.LevelDegree, out var level))
                problems.Add($"Row {row.RowNumber}: level/degree '{row.LevelDegree}' of {code} is not a DPS L/D code.");

            valid.Add(new ValidRow(code, literal, citation, statute, level));
        }

        if (valid.Count == 0)
            problems.Add("The file has no offense code rows.");

        if (problems.Count > 0)
            throw new DpsOffenseCodeFileException("The DPS offense code file was not imported.", problems);

        return valid;
    }

    private static string CollapseSpaces(string value) => MultipleSpaces().Replace(value.Trim(), " ");

    [GeneratedRegex(@"^\d{8}$")]
    private static partial Regex EightDigits();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultipleSpaces();
}
