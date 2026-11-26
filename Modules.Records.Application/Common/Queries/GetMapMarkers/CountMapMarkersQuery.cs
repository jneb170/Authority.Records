using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Common.Queries.GetMapMarkers;

/// <summary>
/// Returns the number of map markers (Incidents, Arrests, and Citations with parseable coordinates)
/// for the given jurisdiction whose reference date is on or after <paramref name="Since"/>.
/// Pass <c>null</c> for <paramref name="Since"/> to count all records regardless of date.
/// </summary>
/// <para>
/// <paramref name="Since"/> is a UTC instant. Every record's time is compared with it as an instant: incident
/// <c>OccurredOn</c> (or <c>CreatedAtUtc</c>), arrest <c>ArrestedAtUtc</c> and citation <c>IssuedAtUtc</c> (#134).
/// </para>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.Reference)]
public sealed record CountMapMarkersQuery(
    Guid      JurisdictionId,
    DateTime? Since) : IRequest<int>;
