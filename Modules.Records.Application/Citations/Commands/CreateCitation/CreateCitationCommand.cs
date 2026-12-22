using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.CreateCitation;

[CreatesRecord]
[RequiresPermission(Permissions.CitationWrite)]
[Audited(AuditKind.Change)]
public sealed record CreateCitationCommand(
    string Description,
    DateTime IssueDate,
    IReadOnlyList<long> IncidentRecordNumbers,
    string CitationNum = "",
    // #134 step 4: the zone the screen showed the time in (an IANA id; null: the agency's), the user's answer when the
    // time happened twice as the clocks went back, and whether the officer entered a date with no time of day.
    string? EntryTimeZoneId = null,
    AmbiguousTimeChoice? IssueDateChoice = null,
    bool IssueTimeUnknown = false,
    // 1.25, citations to page parity: the defendant, the place, the court and the charges, so a create is one call and
    // cannot half-succeed (as the arrest's, 1.25 PR 8). The same checks as the save, made before a number is taken.
    Guid? DefendantNameId = null,
    Guid? LocationId = null,
    Guid? CourtId = null,
    IReadOnlyList<Guid>? ChargeIds = null,
    // Whether the record came from a motor vehicle stop (roadmap 1.17, A4), where the agency's state asks.
    bool? FromMotorVehicleStop = null) : IRequest<long>, IRateLimitedCommand, ITargetsRecords, IAuditSubjectSource
{
    /// <summary>
    /// The incidents it is linked to, each of which the user must be able to read; citation.write's scope need not reach them
    /// (roadmap 1.3; the owner's decision of 8 December 2026).
    /// </summary>
    public IEnumerable<RecordTarget> Targets => [.. RecordTarget.LinkedIncidentNumbers(IncidentRecordNumbers)];

    /// <summary>The citation is new, so a refused one names the incidents it was to be linked to, as sent (roadmap 1.4, #500).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => AuditSubjects.ByNumbers(AuditSubjects.Incident, IncidentRecordNumbers);
}
