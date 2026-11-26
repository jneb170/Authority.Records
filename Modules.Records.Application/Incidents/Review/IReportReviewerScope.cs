using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Review;

/// <summary>
/// Which reports a reviewer may decide, beyond holding <c>incident.approve</c> and not being an author (roadmap
/// 1.1). The roadmap's default is "a supervisor of the author's unit"; units and dated assignments are roadmap
/// 1.3's, so until they exist <see cref="AgencyWideReportReviewerScope"/> lets any holder of the permission in
/// the report's agency decide it, the small-agency collapse of the agency-structure skill. 1.3 replaces the
/// registration in <c>AddApplication()</c>; nothing else changes.
/// </summary>
public interface IReportReviewerScope
{
    /// <summary>May <paramref name="reviewerUserId"/> decide a review of a report with these authors, created on <paramref name="reportDateUtc"/>?</summary>
    Task<bool> MayReviewAsync(
        Guid reviewerUserId,
        Guid agencyId,
        IReadOnlyCollection<Guid> authorUserIds,
        DateTime reportDateUtc,
        CancellationToken cancellationToken);

    /// <summary>Narrows the awaiting-review queue to the reports this reviewer may decide.</summary>
    IQueryable<Incident> FilterReviewable(IQueryable<Incident> pending, Guid reviewerUserId, Guid agencyId);
}

/// <summary>Agency-wide review: any holder of the approve permission in the report's agency. The default until 1.3.</summary>
public sealed class AgencyWideReportReviewerScope : IReportReviewerScope
{
    public Task<bool> MayReviewAsync(
        Guid reviewerUserId,
        Guid agencyId,
        IReadOnlyCollection<Guid> authorUserIds,
        DateTime reportDateUtc,
        CancellationToken cancellationToken)
        => Task.FromResult(true);

    public IQueryable<Incident> FilterReviewable(IQueryable<Incident> pending, Guid reviewerUserId, Guid agencyId)
        => pending;
}
