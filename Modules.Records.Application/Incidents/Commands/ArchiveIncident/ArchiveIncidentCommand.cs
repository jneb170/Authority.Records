using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ArchiveIncident;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record ArchiveIncidentCommand(Guid IncidentId) : IRequest;
