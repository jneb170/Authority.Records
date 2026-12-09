using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>What the agency's NIBRS submissions (roadmap 1.15) mean for other rules.</summary>
public static class NibrsSubmissionFacts
{
    /// <summary>
    /// Whether <c>NibrsReportsCargoTheft</c> can no longer be set to No (D8): the agency sent a submission whose
    /// Administrative Segment carried DE 2A (0088), after which every later one must (errors 178, 284 and 584), or it has
    /// one preparing or prepared to send, which would bind it once recorded as sent. A withdrawn submission counts: the state
    /// may have received it after all. A prepared one discarded no longer does.
    /// </summary>
    public static Task<bool> CargoTheftLockedAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        db.NibrsSubmissions.AsNoTracking()
            .AnyAsync(s => s.AgencyId == agencyId && s.ReportsCargoTheft
                           && (s.SentAtUtc != null || s.Status == NibrsSubmissionStatus.Preparing || s.Status == NibrsSubmissionStatus.Prepared),
                cancellationToken);

    /// <summary>
    /// The agency's reports at the state awaiting their outcome (D16): the written items of a prepared or sent submission
    /// with no outcome yet. Such a report is left out of later preparations, and 1.2's manual acceptance and deletion refuse
    /// it (PR 5), until the response or the clerk's outcome on the item decides. A held item was never sent, and a withdrawn
    /// submission's items are due again. Read with no tracking (an item is an owned row).
    /// </summary>
    public static IQueryable<NibrsSubmissionItem> AwaitingOutcome(IApplicationDbContext db, Guid agencyId) =>
        db.NibrsSubmissions.AsNoTracking()
            .Where(s => s.AgencyId == agencyId && (s.Status == NibrsSubmissionStatus.Prepared || s.Status == NibrsSubmissionStatus.Sent))
            .SelectMany(s => s.Items)
            .Where(i => !i.Held && i.SourceId != null
                        && (i.Outcome == NibrsSubmissionOutcome.None || i.Outcome == NibrsSubmissionOutcome.Pending));

    /// <summary>Whether the report kept under <paramref name="kind"/> and <paramref name="sourceId"/> awaits its outcome at the state (D16).</summary>
    public static Task<bool> AwaitsOutcomeAsync(
        IApplicationDbContext db, Guid agencyId, NibrsReportSourceKind kind, Guid sourceId, CancellationToken cancellationToken) =>
        AwaitingOutcome(db, agencyId).AnyAsync(i => i.SourceKind == kind && i.SourceId == sourceId, cancellationToken);
}
