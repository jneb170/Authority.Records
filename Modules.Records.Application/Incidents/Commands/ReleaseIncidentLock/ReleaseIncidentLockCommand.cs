using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;

[RequiresPermission(Permissions.IncidentWrite)]
public sealed record ReleaseIncidentLockCommand(Guid IncidentId) : IRequest;
