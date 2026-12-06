using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;

/// <summary>
/// Links a Master Name Index entry to a report in a role (Victim, Suspect, Witness, ...).
/// Returns the involvement id; linking the same name in the same role again returns the
/// existing one. Like the other report links, it does not require the report's lock. The
/// report keeps a copy of the person as the name record describes them when linked (no SSN or
/// other identifiers). Leave <paramref name="InvolvedOn"/> empty to go by the report's own date,
/// which keeps the age at the time right when that date is corrected.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
public sealed record LinkNameInvolvementCommand(
    string OwnerType,
    Guid OwnerId,
    Guid NameId,
    Guid RoleId,
    DateTime? InvolvedOn = null) : IRequest<Guid>, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(OwnerType, OwnerId)];

    /// <summary>The record and the name being linked, so a refused link names both (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId), AuditSubject.ById(AuditSubjects.Name, NameId)];
}
