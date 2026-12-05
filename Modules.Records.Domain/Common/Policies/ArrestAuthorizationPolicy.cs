using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Policies;

public sealed class ArrestAuthorizationPolicy
    : DefaultAuthorizationPolicy<Arrest>
{
    /// <summary>
    /// An arrest report waiting for review is frozen (roadmap 1.1 PR 7): nobody locks it, not even with the lock
    /// override, until it is approved, returned or withdrawn. <c>AcquireLock</c> and <c>TakeOverLock</c> both come here.
    /// </summary>
    public override void EnsureCanAcquireLock(
        Arrest aggregate,
        IModificationContext context)
    {
        EnsureNotAwaitingReview(aggregate);
        base.EnsureCanAcquireLock(aggregate, context);
    }

    /// <summary>Every change made through the aggregate (details, NIBRS arrestee, photos) is refused while it waits for review.</summary>
    public override void EnsureCanModify(
        Arrest aggregate,
        IModificationContext context)
    {
        EnsureNotAwaitingReview(aggregate);
        base.EnsureCanModify(aggregate, context);
    }

    private static void EnsureNotAwaitingReview(Arrest aggregate)
    {
        if (aggregate.IsAwaitingReview)
        {
            throw new DomainException(
                "arrest.review.pending",
                "This arrest report is waiting for review, so it can't be changed. Its author can withdraw the submission.");
        }
    }
}
