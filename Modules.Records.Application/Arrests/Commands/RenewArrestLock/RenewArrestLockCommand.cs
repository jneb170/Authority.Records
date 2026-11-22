using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.RenewArrestLock
{
    [RequiresRole(RoleGroups.RecordWriters)]
    public sealed record RenewArrestLockCommand(Guid ArrestId) : IRequest;
}
