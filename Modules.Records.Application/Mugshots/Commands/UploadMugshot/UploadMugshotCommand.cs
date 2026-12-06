using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Commands.UploadMugshot;

// Counts against the demo creation-rate cap, but exempt from the demo per-write
// size cap: it carries image bytes (its validator enforces a 5 MB / image-type
// limit), which the text-calibrated 64 KB cap would otherwise reject.
[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
public sealed record UploadMugshotCommand(
    string OwnerType,
    Guid OwnerId,
    string FileName,
    string ContentType,
    byte[] Content,
    bool MakePrimary = false,
    DateTime? CapturedAtUtc = null) : IRequest<Guid>, IRateLimitedCommand, IExemptFromDemoWriteSizeLimit, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(OwnerType, OwnerId)];

    /// <summary>The record the photo is for, so a refused upload names it (roadmap 1.4).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];
}
