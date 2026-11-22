using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.OpenIncident;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record OpenIncidentCommand(Guid IncidentId) : IRequest;
