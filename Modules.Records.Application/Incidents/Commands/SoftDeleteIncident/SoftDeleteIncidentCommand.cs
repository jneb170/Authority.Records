using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record SoftDeleteIncidentCommand(Guid IncidentId) : IRequest;
