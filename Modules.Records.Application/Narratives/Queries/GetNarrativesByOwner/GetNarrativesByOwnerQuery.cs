using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;

/// <summary>Lists the narratives linked to a given owner (e.g. an Incident), ordered for display.</summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View)]
public sealed record GetNarrativesByOwnerQuery(string OwnerType, Guid OwnerId)
    : IRequest<IReadOnlyList<NarrativeDto>>, IAuditSubjectSource
{
    /// <summary>The record whose narratives are shown (roadmap 1.4); its type is in the request.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];

    /// <summary>
    /// As recorded, with no victim pseudonym honoured (roadmap 1.27): for the prints, exports and release copies, which
    /// substitute pseudonyms themselves and must read the same whoever runs them. Set only from this assembly.
    /// </summary>
    internal bool AsRecorded { get; init; }
}
