using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.RestoreLocation;

[RequiresRole(RoleGroups.AdminOrSupervisor)]
public sealed record RestoreLocationCommand(Guid LocationId) : IRequest;
