using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;

[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change)]
public sealed record UnlinkMugshotFromOwnerCommand(
    Guid MugshotId,
    string OwnerType,
    Guid OwnerId) : IRequest, IAuditSubjectSource, ITargetsRecords
{
    /// <summary>The records it acts on, whose scope its permission must cover (roadmap 1.3, PR 5).</summary>
    public IEnumerable<RecordTarget> Targets => [RecordTarget.Owner(OwnerType, OwnerId)];

    /// <summary>The photo and the record it is on, so a row says which record's photo changed, refused or not (1.25 PR 12b
    /// review): a removed photo's link is deleted, and the photo alone no longer says whose it was.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        [AuditSubject.ById(AuditSubjects.Mugshot, MugshotId), AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];
}
