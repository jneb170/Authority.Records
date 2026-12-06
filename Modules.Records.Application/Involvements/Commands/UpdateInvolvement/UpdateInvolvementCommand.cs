using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Involvements.Commands.UpdateInvolvement;

/// <summary>
/// Changes an involvement's role or date, for any index. A role change unlinks the involvement
/// and links the entry again in the new role, with the next sequence number for that role, so
/// the old number is never reused. Returns the id of the involvement that now holds the entry:
/// the same id when only the date changed, a new one when the role changed.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Involvement, SubjectKey = nameof(InvolvementId))]
public sealed record UpdateInvolvementCommand(
    string IndexType,
    Guid InvolvementId,
    Guid RoleId,
    DateTime? InvolvedOn) : IRequest<Guid>, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Involvement(InvolvementId)];
}
