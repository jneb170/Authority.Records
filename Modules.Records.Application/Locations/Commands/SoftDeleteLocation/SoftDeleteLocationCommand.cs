using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Commands.SoftDeleteLocation;

[RequiresPermission(Permissions.LocationDelete)]
public sealed record SoftDeleteLocationCommand(Guid LocationId) : IRequest;
