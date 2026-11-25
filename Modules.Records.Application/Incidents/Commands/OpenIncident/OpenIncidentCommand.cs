using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.OpenIncident;

[RequiresPermission(Permissions.IncidentWrite)]
public sealed record OpenIncidentCommand(Guid IncidentId) : IRequest;
