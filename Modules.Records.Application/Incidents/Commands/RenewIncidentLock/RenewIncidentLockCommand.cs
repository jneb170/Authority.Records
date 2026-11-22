using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.RenewIncidentLock
{
    [RequiresRole(RoleGroups.AgencyStaff)]
    public sealed record RenewIncidentLockCommand(Guid IncidentId) : IRequest;
}
