using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Policies;

public sealed class IncidentAuthorizationPolicy
    : DefaultAuthorizationPolicy<Incident>
{
    /// <summary>
    /// A report waiting for review is frozen (roadmap 1.1): nobody locks it, not even with the lock override,
    /// until it is approved, returned or withdrawn. <c>AcquireLock</c> and <c>TakeOverLock</c> both come here.
    /// </summary>
    public override void EnsureCanAcquireLock(
        Incident aggregate,
        IModificationContext context)
    {
        EnsureNotAwaitingReview(aggregate);
        base.EnsureCanAcquireLock(aggregate, context);
    }

    /// <summary>Every change made through the aggregate (details, location, NIBRS segments) is refused while the report waits for review.</summary>
    public override void EnsureCanModify(
        Incident aggregate,
        IModificationContext context)
    {
        EnsureNotAwaitingReview(aggregate);
        base.EnsureCanModify(aggregate, context);
    }

    private static void EnsureNotAwaitingReview(Incident aggregate)
    {
        if (aggregate.IsAwaitingReview)
        {
            throw new DomainException(
                "incident.review.pending",
                "This report is waiting for review, so it can't be changed. Its author can withdraw the submission.");
        }
    }
}
