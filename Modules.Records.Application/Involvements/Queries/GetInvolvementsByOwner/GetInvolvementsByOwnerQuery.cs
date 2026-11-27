using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Involvements.Queries.GetInvolvementsByOwner;

/// <summary>
/// Every index entry involved in a report, grouped by index, role and sequence number.
/// <paramref name="IndexType"/> limits the list to one index (names only, locations only).
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View)]
public sealed record GetInvolvementsByOwnerQuery(string OwnerType, Guid OwnerId, string? IndexType = null)
    : IRequest<IReadOnlyList<InvolvementDto>>, IAuditSubjectSource
{
    /// <summary>The record whose involvements are shown (roadmap 1.4); its type is in the request.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];
}
