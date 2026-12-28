using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Queries.GetMyRecentWork;

/// <summary>
/// The signed-in user's own work (<see cref="GetMyRecentWorkQuery"/>). A record is in one section at most: a draft the
/// user started, or a report returned to them, is in <see cref="Drafts"/> only.
/// </summary>
/// <param name="Drafts">
/// Reports returned to the user, newest return first, then the incidents, arrests and citations they started that are
/// still drafts (an unissued citation is one), the last they worked on first. At most
/// <see cref="GetMyRecentWorkQuery.RowsPerSection"/>.
/// </param>
/// <param name="DraftCount">How many records <see cref="Drafts"/> would hold without its limit.</param>
/// <param name="ToFinishCount">
/// How many of those the user still has to finish: a report returned to them is not counted (the returned queues count it),
/// nor one a reviewer has.
/// </param>
/// <param name="Recent">
/// The other records the user created or changed (incidents, arrests, citations and names), one a colleague changed after
/// them included, the last they worked on first. At most <see cref="GetMyRecentWorkQuery.RowsPerSection"/>.
/// </param>
public sealed record MyRecentWorkDto(
    IReadOnlyList<MyWorkItemDto> Drafts,
    int DraftCount,
    int ToFinishCount,
    IReadOnlyList<MyWorkItemDto> Recent) : IAuditSubjects
{
    /// <summary>Every record the answer shows, for its audit row (roadmap 1.4): no more, no fewer.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Drafts.Concat(Recent).Select(i => i.GetAuditSubject());
}

/// <summary>One record of the user's own work.</summary>
/// <param name="RecordType">"Incident", "Arrest", "Citation" or "Name".</param>
/// <param name="Identifier">The record's number as the agency writes it (incident, arrest or citation number), else "#" and its record number; a name's "Last, First".</param>
/// <param name="Description">An incident's or citation's description; null for other types.</param>
/// <param name="Status">The record's status: Draft, Open, Closed, Archived or Voided; a citation's Pending (not yet issued, as the citation screens say) or Issued; null for a name.</param>
/// <param name="Review">An incident report's review, or a draft arrest report's, where it waits on someone: "Pending" (submitted, waiting for a reviewer) or "Returned" (sent back to its authors); null otherwise.</param>
/// <param name="Activity">What the user last did to it: "Created" or "Changed", or "FromCall" for a draft started for them from a dispatch call that they have not changed yet; for a report returned to them, "Submitted" when the returned submission was theirs and is later than their create or change (always, for a report they only submitted).</param>
/// <param name="ActivityAtUtc">When the user did it: never a colleague's later change.</param>
public sealed record MyWorkItemDto(
    string RecordType,
    Guid RecordId,
    long RecordNumber,
    string Identifier,
    string? Description,
    string? Status,
    string? Review,
    string Activity,
    DateTime ActivityAtUtc) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => new(AuditSubjects.FromOwnerType(RecordType), RecordId, RecordNumber);
}
