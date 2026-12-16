using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Attachments.Commands.RemoveAttachment;

/// <summary>
/// Takes a file added in error off its record (roadmap 1.8, D8): <c>records.delete</c> and the owner type's write permission,
/// under the owner's rules as for an upload (<see cref="AttachmentOwnerRules"/>), so nothing is removed from a finished report.
/// A soft delete with a reason of 5 to 500 characters: the row and the file stay, seen by a holder of <c>records.delete</c> who
/// may read the record, until restored.
/// </summary>
[RequiresPermission(Permissions.RecordsDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Attachment, SubjectKey = nameof(AttachmentId))]
public sealed record RemoveAttachmentCommand(Guid AttachmentId, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The record the file is on, whose scope the permission must cover (D33).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Attachment(AttachmentId)];
}
