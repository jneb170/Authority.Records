using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationById;

[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Location, SubjectKey = nameof(Id))]
public sealed record GetLocationByIdQuery(Guid Id) : IRequest<LocationDto?>;
