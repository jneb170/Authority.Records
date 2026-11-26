using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;

[RequiresPermission(Permissions.ArrestWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Arrest, SubjectKey = nameof(ArrestId))]
public sealed record ReleaseArrestLockCommand(Guid ArrestId) : IRequest;
