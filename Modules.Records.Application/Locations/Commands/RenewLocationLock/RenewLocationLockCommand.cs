using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.RenewLocationLock
{
    [RequiresRole(RoleGroups.RecordWriters)]
    public sealed record RenewLocationLockCommand(Guid LocationId) : IRequest;
}
