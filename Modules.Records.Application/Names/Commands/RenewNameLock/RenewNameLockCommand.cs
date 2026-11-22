using MediatR;
using System;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.RenewNameLock
{
    [RequiresRole(RoleGroups.AgencyStaff)]
    public sealed record RenewNameLockCommand(Guid NameId) : IRequest;
}
