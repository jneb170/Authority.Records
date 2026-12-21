using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Attachments.Commands.UnclearAttachmentOfProtectedNames;

/// <summary>
/// Takes back a clearance (roadmap 1.8, D13), with a reason of 5 to 500 characters: the file is withheld again from users
/// without <c>records.pseudonym</c> wherever a pseudonym is in force on its report. By a holder whose grant covers the file's
/// incident, as a clearance is. Exempt from 1.1's review freeze, as clearing is.
/// </summary>
[RequiresPermission(Permissions.RecordsPseudonym)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Attachment, SubjectKey = nameof(AttachmentId))]
public sealed record UnclearAttachmentOfProtectedNamesCommand(Guid AttachmentId, string Reason) : IRequest, ITargetsRecords
{
    /// <summary>The record the file is on, whose scope the permission must cover (D33).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Attachment(AttachmentId)];
}
