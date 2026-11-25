using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.RestoreLocation;

[RequiresPermission(Permissions.LocationDelete)]
public sealed record RestoreLocationCommand(Guid LocationId) : IRequest;
