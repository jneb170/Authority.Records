using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Attachments.Commands.DownloadAttachment;

/// <summary>
/// A file downloaded as it was stored (roadmap 1.8, D23): a numbered output on the output log, an export of the record the
/// file is on, with no permission beyond reading the record. As the content view in every other way (owner check, removed,
/// withheld, scan, the hash checked whole before the first byte), for any kind. The file is handed over only with its audit
/// row: its output stays <c>Prepared</c>, never <c>Completed</c>, if that row cannot be written, and a file that fails its
/// check is refused before any output is logged.
/// </summary>
/// <remarks>
/// An export opens its record (D24): a download of a restricted record's file writes <c>RestrictedRecordOpened</c> naming the
/// record, and a refusal of one the user does not qualify for writes <c>RestrictedRecordRefused</c>. The caller disposes the
/// answer.
/// </remarks>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Export, Subject = AuditSubjects.Attachment, SubjectKey = nameof(AttachmentId))]
public sealed record DownloadAttachmentCommand(Guid AttachmentId) : IRequest<AttachmentContent>, ITargetsRecords
{
    /// <summary>
    /// The record the file is on (D33). <c>records.read</c> is held agency-wide only, so this asks no scope of it; the record's
    /// own read scope is the owner check's, in the handler.
    /// </summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Attachment(AttachmentId)];
}
