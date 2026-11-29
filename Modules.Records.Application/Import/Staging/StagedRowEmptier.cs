using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Import;

namespace Modules.Records.Application.Import.Staging;

/// <summary>
/// Empties staged rows after staging (roadmap 3.2, decision D6): rows an exclusion rule added later matches, and the
/// profile that described them. Emptying is for good: the content and its hash are overwritten with nothing, and the
/// file's column profile is computed again from what remains, so no listed value outlives its row.
/// </summary>
internal sealed class StagedRowEmptier(IApplicationDbContext db, ImportOptions options, ITenantProvider tenant)
{
    /// <summary>Empties every row of <paramref name="file"/> that one of <paramref name="rules"/> matches; returns how many.</summary>
    public async Task<long> ApplyRulesAsync(ImportSourceFile file, IReadOnlyList<ImportExclusionRule> rules, CancellationToken cancellationToken)
    {
        if (rules.Count == 0 || file.Status is not (ImportFileStatuses.Staged or ImportFileStatuses.Superseded))
            return 0;

        var resolved = ImportFileStager.ResolveRules(rules, file.Headers);
        var now = DateTime.UtcNow;
        var emptiedByReason = new Dictionary<string, long>(StringComparer.Ordinal);
        long after = 0;

        while (true)
        {
            // Rows with content only, in file order, a page at a time; an emptied row drops out of the filter, so
            // paging is by row number, not by offset.
            var page = await db.ImportStagedRows
                .Where(r => r.FileId == file.Id && r.AgencyId == file.AgencyId && r.ValuesJson != null && r.RowNumber > after)
                .OrderBy(r => r.RowNumber)
                .Take(options.StagingBatchSize)
                .ToListAsync(cancellationToken);
            if (page.Count == 0)
                break;
            after = page[^1].RowNumber;

            foreach (var row in page)
            {
                var values = row.Values;
                var match = resolved.FirstOrDefault(r => r.Rule.Excludes(r.Ordinal < values.Count ? values[r.Ordinal] : null));
                if (match.Rule is not null && row.Empty(match.Rule.Id, match.Rule.Reason, now))
                    emptiedByReason[match.Rule.Reason] = emptiedByReason.GetValueOrDefault(match.Rule.Reason) + 1;
            }

            await db.SaveChangesAsync(cancellationToken);
            foreach (var row in page)
                db.Detach(row);
        }

        var total = emptiedByReason.Values.Sum();
        if (total == 0)
            return 0;

        foreach (var (reason, count) in emptiedByReason)
            file.RecordEmptiedRows(count, reason);
        await db.SaveChangesAsync(cancellationToken);
        await RebuildProfileAsync(file, cancellationToken);
        return total;
    }

    /// <summary>Computes the file's column profile again from the rows that still have content.</summary>
    public async Task RebuildProfileAsync(ImportSourceFile file, CancellationToken cancellationToken)
    {
        _ = tenant; // the context's own filters scope these statements to the caller's jurisdiction and agency
        var headers = file.Headers;
        var profiler = new ColumnProfiler(headers);
        long after = 0;

        while (true)
        {
            var page = await db.ImportStagedRows.AsNoTracking()
                .Where(r => r.FileId == file.Id && r.AgencyId == file.AgencyId && r.ValuesJson != null && r.RowNumber > after)
                .OrderBy(r => r.RowNumber)
                .Take(options.StagingBatchSize)
                .ToListAsync(cancellationToken);
            if (page.Count == 0)
                break;
            after = page[^1].RowNumber;

            foreach (var row in page.Where(r => !r.Flags.HasFlag(ImportRowFlags.Malformed)))
                profiler.Add(row.Values);
        }

        await db.ImportColumnProfiles.Where(p => p.FileId == file.Id).ExecuteDeleteAsync(cancellationToken);
        db.ImportColumnProfiles.AddRange(profiler.Build(file));
        await db.SaveChangesAsync(cancellationToken);
    }
}
