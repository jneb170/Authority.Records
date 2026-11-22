using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record LinkArrestToIncidentCommand(
    Guid ArrestId,
    Guid IncidentId) : IRequest;
