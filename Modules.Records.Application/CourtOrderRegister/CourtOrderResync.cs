using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.DomainEventHandlers;
using Modules.Records.Application.Cases.DomainEventHandlers;
using Modules.Records.Application.Citations.DomainEventHandlers;
using Modules.Records.Application.FieldContacts.DomainEventHandlers;
using Modules.Records.Application.Incidents.DomainEventHandlers;
using Modules.Records.Application.Involvements.DomainEventHandlers;
using Modules.Records.Application.Names.DomainEventHandlers;
using Modules.Records.Application.Names.Duplicates;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Narratives.DomainEventHandlers;
using Modules.Records.Application.Vehicles.DomainEventHandlers;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// Writes again the copies of the records that stay, once what pointed at a removed one is gone (roadmap 1.20, D31): an
/// incident's count of arrests, a name's photograph, the report facts. The executor raises no event of a record it touches, so
/// no projection does this by itself. It runs in the executor's transaction and in system mode: with the records, or not at all.
/// </summary>
internal static class CourtOrderResync
{
    public static async Task RunAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, CourtOrderSurvivors survivors, CancellationToken cancellationToken)
    {
        foreach (var id in survivors.Names)
        {
            await NameReadModelSync.SyncAsync(db, id, cancellationToken);
            await NameMatchKeyReadModelSync.SyncAsync(db, id, cancellationToken);
        }
        await MatchesOfRemovedDetails.ForgetAsync(db, jurisdictionId, survivors.NamesThatLostADetail, cancellationToken);
        foreach (var id in survivors.Incidents)
        {
            await IncidentReadModelSync.SyncAsync(db, id, cancellationToken);
            await ReportFactBuilder.BuildIncidentAsync(db, id, cancellationToken);
        }
        foreach (var id in survivors.Arrests)
        {
            await ArrestReadModelSync.SyncAsync(db, id, cancellationToken);
            await ReportFactBuilder.BuildArrestAsync(db, id, cancellationToken);
        }
        foreach (var id in survivors.Citations)
        {
            await CitationReadModelSync.SyncAsync(db, id, cancellationToken);
            await ReportFactBuilder.BuildCitationAsync(db, id, cancellationToken);
        }
        foreach (var id in survivors.Cases)
        {
            await CaseReadModelSync.SyncAsync(db, id, cancellationToken);
            await ReportFactBuilder.BuildCaseAsync(db, id, cancellationToken);
        }
        foreach (var id in survivors.Vehicles)
            await VehicleReadModelSync.SyncAsync(db, id, cancellationToken);
        foreach (var id in survivors.FieldContacts)
            await FieldContactReadModelSync.SyncAsync(db, id, cancellationToken);
        foreach (var id in survivors.Narratives)
            await NarrativeReadModelSync.SyncAsync(db, id, cancellationToken);
        foreach (var id in survivors.NameInvolvements)
            await InvolvementReadModelSync.SyncAsync(db, MasterIndexTypes.Name, id, cancellationToken);

        // The incident's report to the state is no longer what the state accepted: the check that would have noticed the arrest
        // being taken off runs on an event, so it is asked for here (D24).
        if (survivors.Incidents.Count > 0 || survivors.HasAnotherArrestee)
            db.NibrsRecheckQueue.Add(new NibrsRecheckQueueEntry(jurisdictionId, agencyId, DateTime.UtcNow));
    }
}
