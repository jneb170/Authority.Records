using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;

[RequiresPermission(Permissions.ArrestWrite)]
public sealed record UnlinkArrestFromIncidentCommand(
    Guid ArrestId,
    Guid IncidentId) : IRequest;
