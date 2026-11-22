using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.AcquireArrestLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record AcquireArrestLockCommand(Guid ArrestId) : IRequest;
