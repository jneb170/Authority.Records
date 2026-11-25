using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.UnlinkCitationFromIncident;

[RequiresPermission(Permissions.CitationWrite)]
public sealed record UnlinkCitationFromIncidentCommand(
    Guid CitationId,
    Guid IncidentId) : IRequest;
