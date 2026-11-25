using MediatR;
using Modules.Records.Application.Common;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.CreateIncident;

[RequiresPermission(Permissions.IncidentWrite)]
public sealed record CreateIncidentCommand(IncidentDetails Details) : IRequest<long>, IRateLimitedCommand;
