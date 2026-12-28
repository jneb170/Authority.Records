using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.CreateArrest;

[CreatesRecord]
[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateArrestCommand(
    Guid NameId,
    DateTime ArrestedAt,
    IReadOnlyList<long> IncidentRecordNumbers,
    string ArrestNum = "",
    Guid? PrimaryIncidentId = null,
    Guid? LocationId = null,
    // #134 step 4: the zone the screen showed the time in (an IANA id; null: the agency's), the user's answer when the
    // time happened twice as the clocks went back, and whether the officer entered a date with no time of day.
    string? EntryTimeZoneId = null,
    AmbiguousTimeChoice? ArrestedAtChoice = null,
    bool ArrestedAtTimeUnknown = false,
    // 1.25 PR 8: the arrest type and the charges, so a create is one call and cannot half-succeed. The same checks as
    // the save: one of the agency's active arrest types; active charges offered to the agency.
    Guid? ArrestTypeId = null,
    IReadOnlyList<Guid>? ChargeIds = null,
    // Whether the record came from a motor vehicle stop (roadmap 1.17, A4), where the agency's state asks.
    bool? FromMotorVehicleStop = null,
    // Post-MVP item 5: the charges as lines, in order, with counts, offense date and family violence. Not with ChargeIds.
    IReadOnlyList<ArrestChargeInput>? Charges = null) : IRequest<long>, IRateLimitedCommand, ITargetsRecords, IAuditSubjectSource
{
    /// <summary>
    /// The incidents it is linked to, each of which the user must be able to read; arrest.write's scope need not reach them
    /// (roadmap 1.3; the owner's decision of 8 December 2026).
    /// </summary>
    public IEnumerable<RecordTarget> Targets
        => [.. RecordTarget.LinkedIncidentNumbers(IncidentRecordNumbers), RecordTarget.LinkedIncident(PrimaryIncidentId ?? Guid.Empty)];

    /// <summary>
    /// The arrest is new, so a refused one names the incidents it was to be linked to, as sent (roadmap 1.4, #500): the numbers
    /// first, so the row shows one, then the primary by id. The primary is checked apart from the numbers, so it is named even
    /// when it is one of them (the usual create sends both); a subject is never looked up to tell.
    /// </summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [.. AuditSubjects.ByNumbers(AuditSubjects.Incident, IncidentRecordNumbers), .. AuditSubjects.ByIds((AuditSubjects.Incident, PrimaryIncidentId))];
}
