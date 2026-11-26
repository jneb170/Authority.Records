using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;

[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Mugshot, SubjectKey = nameof(MugshotId))]
public sealed record UnlinkMugshotFromOwnerCommand(
    Guid MugshotId,
    string OwnerType,
    Guid OwnerId) : IRequest;
