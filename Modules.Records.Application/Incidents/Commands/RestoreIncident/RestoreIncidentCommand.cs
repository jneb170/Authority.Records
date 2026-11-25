using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.RestoreIncident;

[RequiresPermission(Permissions.IncidentDelete)]
public sealed record RestoreIncidentCommand(Guid IncidentId) : IRequest;
