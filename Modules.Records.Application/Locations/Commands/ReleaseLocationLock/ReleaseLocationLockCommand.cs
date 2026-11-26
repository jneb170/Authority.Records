using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.ReleaseLocationLock;

[RequiresPermission(Permissions.LocationWrite)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record ReleaseLocationLockCommand(Guid LocationId) : IRequest;
