using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record UnlinkArrestFromIncidentCommand(
    Guid ArrestId,
    Guid IncidentId) : IRequest;
