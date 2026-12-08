using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Nibrs;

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
}
