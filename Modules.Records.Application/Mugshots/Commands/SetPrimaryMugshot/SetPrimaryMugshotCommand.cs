using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Commands.SetPrimaryMugshot;

[RequiresPermission(Permissions.RecordsWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Mugshot, SubjectKey = nameof(MugshotId))]
public sealed record SetPrimaryMugshotCommand(
    Guid MugshotId,
    string OwnerType,
    Guid OwnerId) : IRequest;
