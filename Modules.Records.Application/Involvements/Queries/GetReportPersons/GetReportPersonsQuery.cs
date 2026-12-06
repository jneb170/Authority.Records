using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Involvements.Queries.GetReportPersons;

/// <summary>
/// The persons section of a report: everyone linked to it in a role, ordered by role and
/// number, with the report's copy of each; and, for an incident, the arrestees and cited people
/// of its linked arrests and citations. Another agency's report returns nothing (issue #118).
/// </summary>
[RequiresPermission(Permissions.RecordsRead)]
[Audited(AuditKind.View)]
public sealed record GetReportPersonsQuery(string OwnerType, Guid OwnerId) : IRequest<ReportPersonsDto>, IAuditSubjectSource
{
    /// <summary>The record whose people are shown (roadmap 1.4); its type is in the request.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.FromOwnerType(OwnerType), OwnerId)];

    /// <summary>
    /// The people as recorded, with no victim pseudonym put in place of a name (roadmap 1.27): for the prints and release
    /// copies, which find and substitute pseudonyms themselves, read to decide. Set only from this assembly; a screen and
    /// the HTTP API never set it.
    /// </summary>
    internal bool AsRecorded { get; init; }
}
