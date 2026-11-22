using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record ReleaseArrestLockCommand(Guid ArrestId) : IRequest;
