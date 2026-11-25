using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;

[RequiresPermission(Permissions.ArrestWrite)]
public sealed record LinkArrestToIncidentCommand(
    Guid ArrestId,
    Guid IncidentId) : IRequest;
