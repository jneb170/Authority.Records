using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Names.DomainEventHandlers;
using Modules.Records.Application.Names.Duplicates;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Matching;

/// <summary>
/// Rewrites the match keys of the organizations already in the index (roadmap 1.13, D10, A6): their names in the
/// organization form beside the one they had, and their identifier and premises rows, which no key held before. One batch at
/// a time, each name through <see cref="NameMatchKeyReadModelSync"/>, the projection's own sync, so a name a user saves
/// meanwhile ends with the keys of its newest save, a name whose keys already match is not written, and a second run writes
/// nothing. Keys are a read model: no domain event and no audit row is written. When a jurisdiction is done and any name's
/// keys were written, the next duplicate scan is asked to look at every name, so two existing records of one store reach the
/// duplicates queue (A6); the scan otherwise reads only the names changed since its last run.
/// <para>
/// Run in system mode under the jurisdiction's tenant by the host's background step
/// (<c>Shared.Infrastructure.Persistence.OrganizationMatchKeyBackfillRunner</c>), which gives each batch its own context.
/// </para>
/// </summary>
public static class OrganizationMatchKeyBackfill
{
    /// <summary>The names one batch syncs.</summary>
    public const int DefaultBatchSize = 200;

    /// <summary>
    /// Syncs the keys of up to <paramref name="batchSize"/> organizations of the jurisdiction, in record-number order after
    /// <paramref name="afterRecordNumber"/>. A name whose sync fails is counted and left for its next save.
    /// </summary>
    public static async Task<OrganizationMatchKeyBatch> RunBatchAsync(
        IApplicationDbContext db, Guid jurisdictionId, long afterRecordNumber, int batchSize, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(batchSize, 1);

        var names = await db.Names
            .AsNoTracking()
            .Where(n => n.JurisdictionId == jurisdictionId && n.NameType == NameTypes.Business
                        && n.MergedIntoNameId == null && n.RecordNumber > afterRecordNumber)
            .OrderBy(n => n.RecordNumber)
            .Take(batchSize)
            .Select(n => new { n.Id, n.RecordNumber })
            .ToListAsync(cancellationToken);
        if (names.Count == 0)
            return new OrganizationMatchKeyBatch(afterRecordNumber, 0, 0, Finished: true);

        var types = await NameMatchKeyLoader.TypesAsync(db, jurisdictionId, cancellationToken);
        int written = 0, failed = 0;
        foreach (var name in names)
        {
            try
            {
                if (await NameMatchKeyReadModelSync.SyncAsync(db, name.Id, cancellationToken, types))
                    written++;
            }
            catch (Exception ex) when (ex is DbUpdateException or NameMatchKeysUnsettledException)
            {
                // Another save of the name kept moving its keys; that save's own sync writes them.
                failed++;
            }
        }

        return new OrganizationMatchKeyBatch(names[^1].RecordNumber, written, failed, Finished: names.Count < batchSize);
    }

    /// <summary>Asks the jurisdiction's next duplicate scan to look at every name, at once (A6).</summary>
    public static Task RequestFullScanAsync(IApplicationDbContext db, Guid jurisdictionId, CancellationToken cancellationToken) =>
        NameDuplicateScanRequests.RequestFullScanNowAsync(db, jurisdictionId, cancellationToken);
}

/// <summary>One batch of <see cref="OrganizationMatchKeyBackfill"/>: where it stopped and what it did.</summary>
/// <param name="LastRecordNumber">The record number of the last organization it read; the next batch starts after it.</param>
/// <param name="Written">Organizations whose keys it rewrote.</param>
/// <param name="Failed">Organizations whose keys it could not settle.</param>
/// <param name="Finished">No organization of the jurisdiction is left after this batch.</param>
public sealed record OrganizationMatchKeyBatch(long LastRecordNumber, int Written, int Failed, bool Finished);
