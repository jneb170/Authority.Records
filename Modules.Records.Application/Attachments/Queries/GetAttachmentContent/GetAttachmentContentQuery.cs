using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Attachments.Queries.GetAttachmentContent;

/// <summary>
/// A file's content for the screen to show inline (roadmap 1.8, "Reads", D17): JPEG, PNG, WebP and GIF only; every other kind
/// is downloaded (<c>DownloadAttachmentCommand</c>). The attachment through the owner check (D10), not removed unless the user
/// may see removed ones (D8), its scan not pending (D18), and its stored file hashed whole against its recorded SHA-256 before
/// the first byte (A7). Anything else is "not found", as an id that does not exist; a file withheld as one that may name a
/// protected victim is refused (D12: <see cref="AttachmentWithheldException"/>, a <c>Denied</c> row, 404 over HTTP); a file
/// that fails its check is refused with the alarm raised (D16). Not an output: an inline view is not a copy that left (D23).
/// </summary>
/// <remarks>
/// It opens its record (D24): a view of a restricted record's file writes <c>RestrictedRecordOpened</c> naming the record, and
/// a refusal of one the user does not qualify for writes <c>RestrictedRecordRefused</c>. The caller disposes the answer.
/// </remarks>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Attachment, SubjectKey = nameof(AttachmentId), OpensRecord = true)]
public sealed record GetAttachmentContentQuery(Guid AttachmentId) : IRequest<AttachmentContent>, ITargetsRecords
{
    /// <summary>
    /// The record the file is on (D33). <c>records.read</c> is held agency-wide only, so this asks no scope of it; the record's
    /// own read scope is the owner check's, in the handler.
    /// </summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Attachment(AttachmentId)];
}
