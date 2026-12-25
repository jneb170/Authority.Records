using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.PremiseNotes;

/// <summary>
/// An agency's hazard notes learned from a report that a court closed (roadmap 1.20; 3.3 D25): what the note says came from the report, so to a caller
/// whom the seal closes the report to there is no such note, as <see cref="Vehicles.VehicleStatusSeals"/> has a vehicle's status. An order that removes
/// the report empties the note's source, and must not bring back what a seal kept from them: a note from a report that names none is the custodian's
/// too. What other agencies are told leaves both out for everybody (<see cref="SharedPremiseNotes"/>).
/// </summary>
internal static class PremiseNoteSeals
{
    /// <summary>Leaves out the notes whose report a court closed to the caller; a custodian of records has their agency's.</summary>
    public static IQueryable<PremiseNote> WhereReportNotClosedTo(this IQueryable<PremiseNote> notes, IApplicationDbContext db)
    {
        var closed = db.RestrictedRecords.SealsClosedTo(db.Access);
        var custodian = !db.Access.SealedRecordsHidden;
        return notes.Where(n => n.SourceType != PremiseNoteSources.Report
            || (n.SourceOwnerId == null && custodian)
            || (n.SourceOwnerId != null && !closed.Contains(n.SourceOwnerId.Value)));
    }
}
