using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Common.Queries.GetMapMarkers;

/// <summary>
/// Returns map markers for Incidents, Arrests, and Citations within the given jurisdiction
/// whose reference date is on or after <paramref name="Since"/> and that have a parseable location coordinate.
/// Pass <c>null</c> for <paramref name="Since"/> to return all records regardless of date.
/// </summary>
/// <para>
/// <paramref name="Since"/> is a UTC instant. Every record's time is compared with it as an instant: incident
/// <c>OccurredOn</c> (or <c>CreatedAtUtc</c>), arrest <c>ArrestedAtUtc</c> and citation <c>IssuedAtUtc</c> (#134).
/// </para>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.List)]
public sealed record GetMapMarkersQuery(
    Guid      JurisdictionId,
    DateTime? Since) : IRequest<IReadOnlyList<MapMarkerDto>>;
