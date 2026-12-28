using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Application.DTOs;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.SaveArrestPage;

[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record SaveArrestPageCommand(
    Guid ArrestId,
    Guid NameId,
    DateTime ArrestedAt,
    Guid? ArrestTypeId,
    string ArrestNum,
    Guid? LocationId = null,
    Guid? PrimaryIncidentId = null,
    IReadOnlyCollection<Guid>? IncidentIdsToAdd = null,
    IReadOnlyCollection<Guid>? IncidentIdsToRemove = null,
    IReadOnlyCollection<Guid>? ChargeIdsToAdd = null,
    IReadOnlyCollection<Guid>? ChargeIdsToRemove = null,
    NameSnapshotInput? AtTimeOfName = null,
    // #134: the zone the screen showed the arrest time in (an IANA id). A time entered in this save is read in it
    // and the arrest is tagged with it, even if the agency's setting changed while the page was open. Null: the
    // agency's current zone.
    string? EntryTimeZoneId = null,
    // #134 step 4: the user's answer when the entered arrest time happened twice as the clocks went back.
    AmbiguousTimeChoice? ArrestedAtChoice = null,
    // 1.25 PR 5: the version of the arrest the screen read; a save over a newer one is refused. Required by the validator
    // (RecordVersionRules, 1.25 cleanup B).
    Guid? ExpectedVersion = null,
    // 1.25 PR 8: whether only the date of the arrest is known, as on create (true keeps a date-only arrest date-only
    // when its date is corrected; false records the time as known). Null, as before the field existed: a time changed
    // in this save (or sent with an ambiguous-time choice) is known, and an unchanged one keeps the arrest's flag.
    bool? ArrestedAtTimeUnknown = null,
    // 1.25 PR 8: copy the arrestee snapshot afresh from the linked name ("Copy current Name"), as a change of name
    // does. Not with AtTimeOfName, which sends the snapshot itself.
    bool RefreshAtTimeOfName = false,
    // Post-MVP item 1, PR 2: the arrest's officers of record, the arresting officer, the transporting officer and the
    // assisting officers in order; null leaves them as they are.
    IReadOnlyList<Modules.Records.Domain.Entities.OfficerChoice>? Officers = null,
    // Whether the record came from a motor vehicle stop (roadmap 1.17, A4), where the agency's state asks. Null leaves the answer as
    // it is, so a client that does not ask it never takes one away.
    bool? FromMotorVehicleStop = null,
    // Post-MVP item 5: the arrest's charges, all of them, in order, each with its counts, offense date and family violence
    // answer; a line left out is taken off. Null leaves them as they are. Not with ChargeIdsToAdd or ChargeIdsToRemove, which
    // link and unlink whole catalog charges.
    IReadOnlyList<ArrestChargeInput>? Charges = null) : IRequest, ITargetsRecords
{
    /// <summary>
    /// The arrest, which its permission's scope must cover, and the incidents the save adds or removes, which the user must be
    /// able to read (roadmap 1.3). Not the primary incident: the page sends it on every save, and an unchanged one (which may
    /// be deleted or hidden) is kept as it is; the handler checks that one chosen in this save is readable.
    /// </summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Arrest(ArrestId), .. RecordTarget.LinkedIncidents(IncidentIdsToAdd), .. RecordTarget.LinkedIncidents(IncidentIdsToRemove)];
}
