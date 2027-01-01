using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Vehicles;

/// <summary>
/// Status entries learned from a sealed report (roadmap 1.20; 3.3 D25): the entry keeps the report it came from, and what it says of the
/// vehicle came from there alone. To a caller whom the seal closes the report to there is no such entry. An order that removes the report takes the seal
/// with it, and must not bring back what it kept from them: the removal marks the entry (<see cref="VehicleStatusEntry.IsFromSealedReport"/>), which then is the
/// custodian's alone, as a hazard note is (<see cref="Locations.PremiseNotes.PremiseNoteSeals"/>). One from a report nobody had sealed stays for everybody:
/// a car recovered on it must not read as stolen again (PR 10d).
/// </summary>
internal static class VehicleStatusSeals
{
    /// <summary>Leaves out the entries whose report's seal is closed to the caller; a custodian of records has their agency's.</summary>
    public static IQueryable<VehicleStatusEntry> WhereSourceNotSealedTo(this IQueryable<VehicleStatusEntry> entries, IApplicationDbContext db)
    {
        var closed = db.RestrictedRecords.SealsClosedTo(db.Access);
        var custodian = !db.Access.SealedRecordsHidden;
        return entries.Where(e => (!e.IsFromSealedReport || custodian) && (e.SourceOwnerId == null || !closed.Contains(e.SourceOwnerId.Value)));
    }
}
