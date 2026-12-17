using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;

/// <summary>
/// The files on a record, in sequence order (roadmap 1.8, "Reads"): the owner check first, so a record the user may not see is
/// "not found" (D10); the agency's own files only (D11). Removed ones too when <paramref name="IncludeRemoved"/> is asked by a
/// holder of <c>records.delete</c>, as a deleted narrative is shown; for anyone else it is ignored. Says too whether a file the
/// caller adds there now would be withheld from them (<see cref="AttachmentListDto.NewFilesWithheld"/>, A1).
/// </summary>
/// <remarks>Its row names the record and every file it listed (D21).</remarks>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.List)]
public sealed record GetAttachmentsByOwnerQuery([property: AuditKeep] string OwnerType, Guid OwnerId, bool IncludeRemoved = false)
    : IRequest<AttachmentListDto>, IAuditSubjectSource
{
    /// <summary>The record whose files are listed; its type is in the request (a property item's as one).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];
}
