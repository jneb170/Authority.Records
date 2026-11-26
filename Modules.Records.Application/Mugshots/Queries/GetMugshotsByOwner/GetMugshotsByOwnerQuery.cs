using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Mugshots.Queries.GetMugshotsByOwner;

[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View)]
public sealed record GetMugshotsByOwnerQuery(
    string OwnerType,
    Guid OwnerId) : IRequest<IReadOnlyList<MugshotDto>>, IAuditSubjectSource
{
    /// <summary>The record whose mugshots are shown (roadmap 1.4); its type is in the request.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];
}
