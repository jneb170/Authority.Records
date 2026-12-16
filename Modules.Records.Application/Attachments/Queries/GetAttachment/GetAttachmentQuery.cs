using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Attachments.Queries.GetAttachment;

/// <summary>
/// One file's details (roadmap 1.8, "Reads"), for its details view and an editor's version: the owner check first (D10), a
/// removed one only for a holder of <c>records.delete</c> (D8). Anything else is "not found", as an id that does not exist.
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Attachment, SubjectKey = nameof(AttachmentId))]
public sealed record GetAttachmentQuery(Guid AttachmentId) : IRequest<AttachmentDto>, ITargetsRecords
{
    /// <summary>
    /// The record the file is on (D33). <c>records.read</c> is held agency-wide only, so this asks no scope of it; the record's
    /// own read scope is the owner check's, in the handler.
    /// </summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Attachment(AttachmentId)];
}
