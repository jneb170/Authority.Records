using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Attachments.Commands.UpdateAttachmentDetails;

/// <summary>
/// Changes the label of a file on a record (roadmap 1.8, D7): its type, title, description and taken-at, never the file. The
/// same permissions and rules as adding one (<see cref="AttachmentOwnerRules"/>). <paramref name="ExpectedVersion"/> is the
/// <see cref="AttachmentDto.Version"/> the editor read; a change over a newer one is refused (409). Answers the attachment's
/// details.
/// </summary>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Attachment, SubjectKey = nameof(AttachmentId))]
public sealed record UpdateAttachmentDetailsCommand(
    Guid AttachmentId,
    string? TypeCode,
    string Title,
    string? Description,
    DateTime? TakenAtUtc,
    long ExpectedVersion) : IRequest<AttachmentDto>, ITargetsRecords
{
    /// <summary>The record the file is on, whose scope the permission must cover (D33).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Attachment(AttachmentId)];
}
