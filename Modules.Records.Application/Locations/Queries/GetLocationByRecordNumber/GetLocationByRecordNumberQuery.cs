using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationByRecordNumber;

[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Location, SubjectKey = nameof(RecordNumber))]
public sealed record GetLocationByRecordNumberQuery(long RecordNumber) : IRequest<LocationDto?>;
