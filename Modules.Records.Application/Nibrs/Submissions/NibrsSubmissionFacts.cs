using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Nibrs.Submissions;

/// <summary>What the agency's NIBRS submissions (roadmap 1.15) mean for other rules.</summary>
public static class NibrsSubmissionFacts
{
    /// <summary>
    /// Whether the agency ever sent a submission whose Administrative Segment carried DE 2A (0088, D8): once it has, every
    /// later one must (errors 178, 284 and 584), so <c>NibrsReportsCargoTheft</c> can no longer be set to No. A withdrawn
    /// submission counts: the state may have received it after all.
    /// </summary>
    public static Task<bool> SentWithCargoTheftAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        db.NibrsSubmissions.AsNoTracking()
            .AnyAsync(s => s.AgencyId == agencyId && s.SentAtUtc != null && s.ReportsCargoTheft, cancellationToken);
}
