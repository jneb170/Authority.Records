using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Names.Commands.ReleaseNameLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record ReleaseNameLockCommand(Guid NameId) : IRequest;
