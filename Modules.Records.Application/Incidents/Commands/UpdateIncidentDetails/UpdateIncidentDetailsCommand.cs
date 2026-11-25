using MediatR;
using Modules.Records.Domain.ValueObjects;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Commands.UpdateIncidentDetails;

[RequiresPermission(Permissions.IncidentWrite)]
public sealed record UpdateIncidentDetailsCommand(
    Guid            IncidentId,
    IncidentDetails Details,
    Guid?           LocationId  = null,
    DateTime?       OccurredOn  = null,
    // #134: the zone the screen converted OccurredOn with; see SaveIncidentPageCommand.OccurredOnTimeZoneId.
    string?         OccurredOnTimeZoneId = null) : IRequest;
