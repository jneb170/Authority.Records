using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations.PremiseNotes;

/// <summary>
/// An agency's hazard notes learned from a sealed report (roadmap 1.20; 3.3 D25), as <see cref="Vehicles.VehicleStatusSeals"/> has a vehicle's status:
/// what the note says came from the report, so to a caller whom the seal closes the report to there is no such note. What other agencies are told
/// leaves it out for everybody (<see cref="SharedPremiseNotes"/>).
/// </summary>
internal static class PremiseNoteSeals
{
    /// <summary>Leaves out the notes whose report's seal is closed to the caller; a custodian of records has their agency's.</summary>
    public static IQueryable<PremiseNote> WhereSourceNotSealedTo(this IQueryable<PremiseNote> notes, IApplicationDbContext db)
    {
        var closed = db.RestrictedRecords.SealsClosedTo(db.Access);
        return notes.Where(n => n.SourceOwnerId == null || !closed.Contains(n.SourceOwnerId.Value));
    }
}
