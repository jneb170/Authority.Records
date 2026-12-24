using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Geofile;

namespace Modules.Records.Application.Locations.Queries.GetLocationAreas;

/// <summary>
/// Which beat, district and other area of the reader's agency a location is in today (roadmap 1.12, D18), a row for each of its layers that
/// has a version in force. Another agency's layers are never among them. Null when the location is not there for the reader.
/// </summary>
[RequiresPermission(Permissions.LocationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Location, SubjectKey = nameof(LocationId))]
public sealed record GetLocationAreasQuery(Guid LocationId) : IRequest<IReadOnlyList<LocationAreaDto>?>;
