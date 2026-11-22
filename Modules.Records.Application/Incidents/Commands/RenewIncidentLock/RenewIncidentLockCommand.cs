using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.RenewIncidentLock
{
    [RequiresRole(RoleGroups.RecordWriters)]
    public sealed record RenewIncidentLockCommand(Guid IncidentId) : IRequest;
}
