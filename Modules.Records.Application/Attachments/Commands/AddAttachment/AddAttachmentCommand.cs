using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Attachments.Commands.AddAttachment;

/// <summary>
/// Attaches a file to an incident, arrest, citation or case (roadmap 1.8, D6, A1): <c>records.write</c> and the owner type's
/// write permission (<see cref="AttachmentOwnerRules"/>). The file arrives already buffered (<see cref="AttachmentUpload"/>,
/// D20); the validator checks the label, the size and what the bytes are, the handler the record, its rules and its count,
/// stores the file and saves the row, deleting the file when the save fails (D15). Answers the attachment's details.
/// </summary>
/// <remarks>
/// Counts against the demo's creation quota; exempt from the demo's per-save size cap, which is calibrated for text: the
/// file's own limits are the validator's (A4, A6). The upload is never written to the audit trail (D20, D22).
/// </remarks>
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
public sealed record AddAttachmentCommand(
    string OwnerType,
    Guid OwnerId,
    [property: AuditRedact(AuditMask.Omit)] AttachmentUpload Upload,
    string? TypeCode,
    string Title,
    string? Description = null,
    DateTime? TakenAtUtc = null)
    : IRequest<AttachmentDto>, IRateLimitedCommand, IExemptFromDemoWriteSizeLimit, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The record it acts on, whose scope its permission must cover (roadmap 1.3, PR 5; a case is resolved as one).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(OwnerType, OwnerId)];

    /// <summary>The record the file is for, so a refused upload names it (D21), a property item's as one.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];
}
