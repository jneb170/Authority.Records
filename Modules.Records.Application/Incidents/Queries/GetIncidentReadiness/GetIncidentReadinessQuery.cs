using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentReadiness;

/// <summary>
/// What the incident still needs before it can be opened or closed, under the agency's
/// <c>IncidentRequiredFields</c> setting (issue #123). The page uses it to explain a disabled Open or
/// Close button; the commands apply the same check.
/// </summary>
[RequiresPermission(Permissions.IncidentRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.Incident, SubjectKey = nameof(IncidentId))]
public sealed record GetIncidentReadinessQuery(Guid IncidentId) : IRequest<IncidentReadinessDto>;

/// <param name="Missing">Requirement codes not yet met, in display order.</param>
/// <param name="MissingText">The same as a phrase, e.g. "a location and a narrative"; empty when nothing is missing.</param>
public sealed record IncidentReadinessDto(IReadOnlyList<string> Missing, string MissingText)
{
    public bool IsComplete => Missing.Count == 0;
}
