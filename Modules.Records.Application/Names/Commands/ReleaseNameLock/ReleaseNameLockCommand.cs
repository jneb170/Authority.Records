using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.ReleaseNameLock;

[RequiresPermission(Permissions.NameWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Name, SubjectKey = nameof(NameId))]
public sealed record ReleaseNameLockCommand(Guid NameId) : IRequest;
