using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Commands.LinkCitationToIncident;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record LinkCitationToIncidentCommand(
    Guid CitationId,
    Guid IncidentId) : IRequest;
