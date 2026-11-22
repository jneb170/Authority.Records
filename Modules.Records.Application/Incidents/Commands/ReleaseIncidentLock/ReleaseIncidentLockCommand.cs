using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record ReleaseIncidentLockCommand(Guid IncidentId) : IRequest;
