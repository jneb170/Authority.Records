using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.AcquireNameLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record AcquireNameLockCommand(Guid NameId) : IRequest;
