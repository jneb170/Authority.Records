using Modules.Records.Application.DTOs;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Commands.UpdateArrestDetails;

[RequiresRole(RoleGroups.RecordWriters)]
public sealed record UpdateArrestDetailsCommand(
    Guid     ArrestId,
    Guid     NameId,
    DateTime ArrestedAt,
    Guid?    ArrestTypeId,
    string   ArrestNum   = "",
    Guid?    LocationId  = null,
    Guid?    PrimaryIncidentId = null,
    NameSnapshotInput? AtTimeOfName = null) : IRequest;
