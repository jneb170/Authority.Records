using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.SoftDeleteLocation;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record SoftDeleteLocationCommand(Guid LocationId) : IRequest;
