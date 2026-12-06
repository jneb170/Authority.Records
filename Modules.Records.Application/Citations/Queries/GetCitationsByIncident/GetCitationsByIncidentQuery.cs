using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationsByIncident;

[RequiresPermission(Permissions.CitationRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetCitationsByIncidentQuery(Guid IncidentId) : IRequest<IReadOnlyList<CitationDto>>
{
    /// <summary>
    /// The people as recorded, with no victim pseudonym honoured (roadmap 1.27): for the incident print and release copies,
    /// which substitute pseudonyms themselves. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}
