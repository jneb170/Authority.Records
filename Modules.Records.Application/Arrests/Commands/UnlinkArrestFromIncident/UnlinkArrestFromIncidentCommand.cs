using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.UnlinkArrestFromIncident;

[RequiresRole(RoleGroups.AgencyStaff)]
public sealed record UnlinkArrestFromIncidentCommand(
    Guid ArrestId,
    Guid IncidentId) : IRequest;
