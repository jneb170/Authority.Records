using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Incidents.Queries.GetDeletedIncidents;

/// <summary>
/// The agency's soft-deleted incidents, so a supervisor can find one to restore (issue #122).
/// Limited to the roles that can restore.
/// </summary>
[ScopeCheckedInHandler("Lists only the deleted incidents the user's incident.delete scope covers.")]
[RequiresPermission(Permissions.IncidentDelete)]
[Audited(AuditKind.List)]
public sealed record GetDeletedIncidentsQuery(Guid JurisdictionId) : IRequest<IReadOnlyList<IncidentDto>>;
