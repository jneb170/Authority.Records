using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Attachments.Commands.ClearAttachmentOfProtectedNames;

/// <summary>
/// A holder of <c>records.pseudonym</c> confirms that a file withheld for a protected victim neither names nor shows one
/// (roadmap 1.8, D13), so users without the permission see it again, until a pseudonym is recorded on its report after the
/// clearance. Only an incident's or a case's file (<c>AttachmentOwnerTypes.Clearable</c>), only while a pseudonym is in force on
/// its incident, and only by a holder whose grant covers that incident. Exempt from 1.1's review freeze: what the report holds is
/// unchanged, only who may see the file.
/// </summary>
/// <param name="PseudonymsRecordedUpToUtc">
/// The file's <c>pseudonymsRecordedUpToUtc</c> as the holder saw it: the latest pseudonym they weighed. Refused when one was
/// recorded since, so a clearance never covers a victim the holder did not know of.
/// </param>
/// <param name="ExpectedVersion">
/// The <see cref="AttachmentDto.Version"/> the holder read: a file changed since (a new title, say) is not the one they confirm,
/// so the clearing is refused (409).
/// </param>
[RequiresPermission(Permissions.RecordsPseudonym)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Attachment, SubjectKey = nameof(AttachmentId))]
public sealed record ClearAttachmentOfProtectedNamesCommand(
    Guid AttachmentId, DateTime PseudonymsRecordedUpToUtc, long ExpectedVersion) : IRequest, ITargetsRecords
{
    /// <summary>The record the file is on, whose scope the permission must cover (D33).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Attachment(AttachmentId)];
}
