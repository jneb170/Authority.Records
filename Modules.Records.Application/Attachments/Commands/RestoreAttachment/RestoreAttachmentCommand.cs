using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Attachments.Commands.RestoreAttachment;

/// <summary>
/// Puts a removed file back on its record (roadmap 1.8, D8): <c>records.delete</c> and the owner type's write permission,
/// under the owner's rules as for an upload (<see cref="AttachmentOwnerRules"/>).
/// </summary>
[RequiresPermission(Permissions.RecordsDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Attachment, SubjectKey = nameof(AttachmentId))]
public sealed record RestoreAttachmentCommand(Guid AttachmentId) : IRequest, ITargetsRecords
{
    /// <summary>The record the file is on, whose scope the permission must cover (D33).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Attachment(AttachmentId)];
}
