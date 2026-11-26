using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.RestoreLocation;

[RequiresPermission(Permissions.LocationDelete)]
[Audited(AuditKind.Change, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record RestoreLocationCommand(Guid LocationId) : IRequest;
