using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common.Violations;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.SaveCitationPage;

[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Citation, SubjectKey = nameof(CitationId))]
public sealed record SaveCitationPageCommand(
    Guid CitationId,
    Guid? DefendantNameId,
    string Description,
    DateTime IssueDate,
    Guid? CourtId,
    string CitationNum,
    Guid? LocationId = null,
    NameSnapshotInput? AtTimeOfName = null,
    CitationOfficerProfileInput? OfficerProfile = null,
    CitationTexasDetailsInput? TexasDetails = null,
    CitationVehicleInput? Vehicle = null,
    CitationOffenseDetailsInput? OffenseDetails = null,
    // The full set of manually-selected violation flags. Null leaves existing flags untouched;
    // non-null replaces the Manual flags with exactly this set (charge-derived flags are preserved).
    IReadOnlyCollection<ViolationFlagKey>? ViolationFlags = null,
    IReadOnlyCollection<Guid>? IncidentIdsToAdd = null,
    IReadOnlyCollection<Guid>? IncidentIdsToRemove = null,
    IReadOnlyCollection<Guid>? ChargeIdsToAdd = null,
    IReadOnlyCollection<Guid>? ChargeIdsToRemove = null,
    // #134: the zone the screen showed the issue and court appearance times in (an IANA id). A time entered in
    // this save is read in it and the citation is tagged with it, even if the agency's setting changed while the
    // page was open. Null: the agency's current zone.
    string? EntryTimeZoneId = null,
    // #134 step 4: the user's answer when the entered issue time happened twice as the clocks went back.
    AmbiguousTimeChoice? IssueDateChoice = null,
    // 1.25 slice C: the version of the citation the screen read; a save over a newer one is refused. Required by the validator
    // (RecordVersionRules, 1.25 cleanup B).
    Guid? ExpectedVersion = null,
    // Only the date of the offense is known, as on create: true keeps a date-only citation date-only (its time is
    // midnight in the zone), false records the time as known. Null: as before the field existed.
    bool? IssueTimeUnknown = null,
    // "Copy current Name": the defendant as they were, copied afresh from the linked name (needs name.read).
    bool RefreshAtTimeOfName = false,
    // Why an issued citation is being changed, kept in its history (CitationCorrection) and on the change's audit row.
    // Required by the validator while the agency's CitationCorrectionReason setting says so; for a citation not yet issued,
    // which is edited, not corrected, it is not required and not kept (only its length is checked). Typed by the user: a
    // refused request's audit entry keeps it with SSN- and phone-shaped runs tokenized, as an amendment's reason.
    [property: AuditRedact(AuditMask.FreeText)] string? CorrectionReason = null,
    // Whether the record came from a motor vehicle stop (roadmap 1.17, A4), where the agency's state asks. Null leaves the answer as
    // it is, so a client that does not ask it never takes one away.
    bool? FromMotorVehicleStop = null) : IRequest, ITargetsRecords
{
    /// <summary>The citation, which its permission's scope must cover, and the incidents, which the user must be able to read (roadmap 1.3).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Citation(CitationId), .. RecordTarget.LinkedIncidents(IncidentIdsToAdd), .. RecordTarget.LinkedIncidents(IncidentIdsToRemove)];
}
