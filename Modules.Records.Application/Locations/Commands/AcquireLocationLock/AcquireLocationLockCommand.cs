using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.AcquireLocationLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record AcquireLocationLockCommand(Guid LocationId) : IRequest;
