using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Cases.DomainEventHandlers;

/// <summary>
/// Writes a case's <see cref="CaseReadModel"/> row from the case, its incident, its activity log, its tasks, its
/// filings, the arrests linked to its incident and the supplements on it, as they all stand now. Every projection
/// calls this with the case's id and nothing else from the event, so an event the outbox delivers late, twice or out
/// of order converges on the current state. The row is a copy made by <see cref="CaseReadModel.From"/>, the mapping
/// the read-model rebuild uses too.
/// <para>
/// It runs in the loop the record rows use (<see cref="RecordReadModelSync.RunAsync"/>). A case's row is made from
/// more than the case, and most of what moves it (an arrest linked to the incident, a supplement, the incident's
/// number) does not move the case's own event counter. So what is compared after the save is everything the row was
/// made from, read again (<see cref="CaseRowRevision"/>): if any of it moved while this sync wrote, the sync runs
/// again, and the slower of two syncs cannot leave the older state in the row.
/// </para>
/// <para>
/// Every agency's case is read. An event is dispatched in the scope of whoever saved, and an arrest of one agency
/// can be linked to another's incident: the case's row must follow all the same, not wait for a delivery that has
/// no user.
/// </para>
/// </summary>
internal static class CaseReadModelSync
{
    public static Task SyncAsync(IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken) =>
        RecordReadModelSync.RunAsync<CaseRowRevision>(db, async ct =>
        {
            var sources = await ReadAsync(db, caseId, ct);
            // A case this context cannot see (another jurisdiction's, or deleted) is no evidence of anything: its
            // row, if any, is left as it is.
            if (sources is not { } read)
                return (null, null);

            var readModel = await db.CaseReadModels.FirstOrDefaultAsync(c => c.Id == caseId, ct);
            if (readModel is null)
            {
                readModel = CaseReadModel.From(read.Case, read.Incident, read.Progress);
                db.CaseReadModels.Add(readModel);
            }
            else
            {
                readModel.Apply(read.Case, read.Incident, read.Progress);
            }
            return (read.Revision, readModel);
        },
        async ct => (await ReadAsync(db, caseId, ct))?.Revision,
        cancellationToken);

    private static async Task<(Case Case, CaseIncident? Incident, CaseProgress Progress, CaseRowRevision Revision)?> ReadAsync(
        IApplicationDbContext db, Guid caseId, CancellationToken cancellationToken)
    {
        var source = await db.Cases
            .IgnoreQueryFilters([QueryFilterNames.Agency])
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken);
        if (source is null)
            return null;

        var incident = await CaseIncident.ReadAsync(db, source.IncidentId, cancellationToken);
        var progress = await CaseActivityClock.ReadAsync(db, source, cancellationToken);
        progress = progress with { Filing = await CaseFilingClock.ReadAsync(db, source, cancellationToken) };
        return (source, incident, progress, new CaseRowRevision(source.Version, incident, progress));
    }
}

/// <summary>
/// Everything a case's row is made from: the case (its event counter), and what was read of its incident and of its
/// activity, tasks, supplements and filings. The last two are records, compared by value.
/// </summary>
internal readonly record struct CaseRowRevision(long CaseVersion, CaseIncident? Incident, CaseProgress Progress);
