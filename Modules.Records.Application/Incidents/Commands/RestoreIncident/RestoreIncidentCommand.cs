using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.RestoreIncident;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record RestoreIncidentCommand(Guid IncidentId) : IRequest;
