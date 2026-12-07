using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;

[RequiresPermission(Permissions.ArrestRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetArrestsByIncidentQuery(Guid IncidentId) : IRequest<IReadOnlyList<ArrestDto>>
{
    /// <summary>
    /// The people as recorded, with no victim pseudonym honoured (roadmap 1.27): for the incident print and release copies,
    /// which substitute pseudonyms themselves. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}
