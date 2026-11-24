using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Common.Primitives;

public abstract class LockableAggregateRoot<TAggregate>
    : StatefulAggregateRoot<TAggregate>
    where TAggregate : LockableAggregateRoot<TAggregate>
{
    protected abstract IAuthorizationPolicy<TAggregate> AuthorizationPolicy { get; }
    protected abstract ILockExpirationStrategy<TAggregate> LockExpirationStrategy { get; }
    protected abstract IClock Clock { get; }

    public Guid? LockedByUserId { get; protected set; }
    public DateTime? LockedAtUtc { get; protected set; }
    /// <summary>
    /// True while lock columns are set. This is the stored state only: a lock past its timeout
    /// stays set until its owner releases it, someone acquires over it, or the cleanup sweep
    /// clears it. Use <see cref="IsLockActive"/> to ask whether the lock is still held (#127).
    /// </summary>
    public bool IsLocked =>
        LockedByUserId.HasValue &&
        LockedAtUtc.HasValue;

    /// <summary>
    /// True while a lock is held and has not yet passed <paramref name="lockTimeout"/>. An expired
    /// lock counts as free whether or not the cleanup sweep has cleared it yet (#127).
    /// </summary>
    public bool IsLockActive(TimeSpan lockTimeout) =>
        LockExpirationStrategy.IsLockActive((TAggregate)this, lockTimeout, Clock);

    /// <summary>
    /// The user holding a lock that has not timed out, or null when the record is unlocked or the
    /// lock has expired.
    /// </summary>
    public Guid? GetActiveLockHolder(TimeSpan lockTimeout) =>
        IsLockActive(lockTimeout) ? LockedByUserId : null;

    // ----------------------------------------------------
    // Public Lock API
    // ----------------------------------------------------

    public virtual void AcquireLock(IModificationContext context, TimeSpan lockTimeout)
    {
        EnsureNotArchived();

        AuthorizationPolicy.EnsureCanAcquireLock(
            (TAggregate)this,
            context);

        if (IsLocked)
        {
            var lockActive = LockExpirationStrategy.IsLockActive(
                (TAggregate)this,
                lockTimeout,
                Clock);

            if (lockActive &&
                LockedByUserId != context.UserId &&
                !context.CanOverrideLocks)
            {
                throw new DomainException(
                    "record.locked",
                    "Record is currently locked by another user.");
            }
        }

        LockedByUserId = context.UserId;
        LockedAtUtc = Clock.UtcNow;

        AddDomainEvent(new LockAcquiredDomainEvent<TAggregate>(Id, context.UserId));
    }

    public virtual void RenewLock(IModificationContext context)
    {
        // Renewal only refreshes the expiry window for the current owner. It deliberately
        // raises NO domain event: it is called frequently while a user edits, and an event
        // would spam the audit log (LockAcquired) and re-project the read model on every call.
        // The cleanup sweep reads LockedAtUtc straight off the entity, so it sees the bump.
        if (!IsLocked || LockedByUserId != context.UserId)
        {
            throw new DomainException(
                "record.lock.required",
                "User must own the lock to renew it.");
        }

        LockedAtUtc = Clock.UtcNow;
    }

    public virtual void ReleaseLock(IModificationContext context)
    {
        AuthorizationPolicy.EnsureCanReleaseLock(
            (TAggregate)this,
            context);

        if (!IsLocked)
            return;

        LockedByUserId = null;
        LockedAtUtc = null;

        AddDomainEvent(new LockReleasedDomainEvent<TAggregate>(Id, context.UserId));
    }

    protected virtual void EnsureCanModify(IModificationContext context)
    {
        AuthorizationPolicy.EnsureCanModify(
            (TAggregate)this,
            context);
    }

    protected virtual void EnsureUserOwnsLock(Guid userId)
    {
        if (!IsLocked || LockedByUserId != userId)
        {
            throw new DomainException(
                "record.lock.required",
                "User must own the lock to modify this record.");
        }
    }

    /// <summary>
    /// Index upkeep that moves a link without changing what the record says (a name merge or
    /// relink) does not need the record's lock, but it must not change a record someone else has
    /// open for editing: their save would put the old link back. A lock past its timeout is
    /// treated as free, as <see cref="AcquireLock"/> treats it.
    /// </summary>
    protected void EnsureNotLockedByAnother(Guid userId, TimeSpan lockTimeout, string description)
    {
        if (IsLockedByAnother(userId, lockTimeout))
            throw new DomainException(
                "record.locked",
                $"{description} is being edited by another user. Try again when it is released.");
    }

    /// <summary>True while another user holds a lock that has not yet timed out.</summary>
    public bool IsLockedByAnother(Guid userId, TimeSpan lockTimeout) =>
        IsLocked && LockedByUserId != userId && IsLockActive(lockTimeout);

    protected virtual void EnsureCanLock(IModificationContext context)
    {
        EnsureNotArchived();

        if (IsDeleted)
        {
            throw new DomainException(
                "record.deleted",
                "Deleted records cannot be locked.");
        }

        if (Status == RecordStatus.Closed
            && !context.CanOverrideLocks)
        {
            throw new DomainException(
                "record.closed.lock",
                "Closed records cannot be locked.");
        }
    }


}

