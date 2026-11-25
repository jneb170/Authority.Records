using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.CloseIncident;

[RequiresPermission(Permissions.IncidentWrite)]
public sealed record CloseIncidentCommand(Guid IncidentId, bool Force = false) : IRequest;
