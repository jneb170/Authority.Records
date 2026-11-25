using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;

[RequiresPermission(Permissions.IncidentDelete)]
public sealed record SoftDeleteIncidentCommand(Guid IncidentId) : IRequest;
