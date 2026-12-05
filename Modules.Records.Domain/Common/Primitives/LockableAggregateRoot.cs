using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Common.Primitives;

/// <summary>Limits on <see cref="LockableAggregateRoot{TAggregate}.TakeOverLock"/> shared by every lockable record type.</summary>
public static class LockTakeoverRules
{
    /// <summary>Longest reason accepted for a lock takeover; it is quoted in the audit message.</summary>
    public const int ReasonMaxLength = 250;
}

/// <summary>A record with a content version (1.25 PR 5), as the persistence layer sees it.</summary>
public interface IContentVersioned
{
    Guid ContentVersion { get; }

    void MarkContentChanged();

    /// <summary>
    /// True for a column of the record's own row that its own commands save apart from the record's save (an
    /// incident's NIBRS administrative segment): changing it does not move the record's version, so a screen that
    /// saves it in the middle of editing the record does not collide with its own next save.
    /// </summary>
    bool IsSavedSeparately(string column);
}

public abstract class LockableAggregateRoot<TAggregate>
    : StatefulAggregateRoot<TAggregate>, IContentVersioned
    where TAggregate : LockableAggregateRoot<TAggregate>
{
    protected abstract IAuthorizationPolicy<TAggregate> AuthorizationPolicy { get; }
    protected abstract ILockExpirationStrategy<TAggregate> LockExpirationStrategy { get; }
    protected abstract IClock Clock { get; }

    public Guid? LockedByUserId { get; protected set; }
    public DateTime? LockedAtUtc { get; protected set; }

    /// <summary>
    /// The version of the record's content (1.25 PR 5, optimistic concurrency): a new value whenever a change to the
    /// record itself is saved, never for its lock (acquire, renew, release, takeover) and never for a read-model
    /// rebuild or replay, which touch only the read models. A client sends back the version it read with its save;
    /// a save over a newer one is refused (<see cref="RecordVersionConflictException"/>). Set by the persistence
    /// layer when one of the record's own columns changes, and by <see cref="MarkContentChanged"/> where a save
    /// changes what belongs to the record in other tables (an incident's charges, an arrest's links and snapshot).
    /// Records saved before versions existed hold <see cref="Guid.Empty"/> until their next change.
    /// </summary>
    public Guid ContentVersion { get; private set; }

    /// <summary>Gives the record a new <see cref="ContentVersion"/>.</summary>
    public void MarkContentChanged() => ContentVersion = Guid.NewGuid();

    /// <inheritdoc />
    public virtual bool IsSavedSeparately(string column) => false;

    /// <summary>
    /// Refuses a save that was made against an older version of the record: <paramref name="expected"/> is the
    /// version the client read; null (a caller that sends none) is not checked.
    /// </summary>
    /// <param name="what">The record, as the message names it ("incident").</param>
    public void EnsureVersion(Guid? expected, string what)
    {
        if (expected is { } version && version != ContentVersion)
            throw new RecordVersionConflictException(what);
    }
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

    /// <summary>
    /// Every rule of the record's own that <see cref="TakeOverLock"/> checks before it moves the lock: not archived,
    /// a context that may override locks, a live lock held by someone else, and a record the new holder could lock at
    /// all. The HTTP API's lock refusal runs it to say whether the caller may take the lock over, so the advice and the
    /// takeover never disagree (<c>CanTakeOverRecordLockQuery</c>).
    /// </summary>
    public virtual void EnsureCanTakeOverLock(IModificationContext context, TimeSpan lockTimeout)
    {
        EnsureNotArchived();

        if (!context.CanOverrideLocks)
        {
            throw new DomainException(
                "record.lock.takeover.denied",
                "You are not permitted to take over another user's lock.");
        }

        if (!IsLockActive(lockTimeout))
        {
            throw new DomainException(
                "record.lock.takeover.free",
                "This record is no longer locked. Press Modify to edit it.");
        }

        if (LockedByUserId == context.UserId)
        {
            throw new DomainException(
                "record.lock.takeover.own",
                "You already hold the lock on this record.");
        }

        AuthorizationPolicy.EnsureCanAcquireLock((TAggregate)this, context);

        // The override permission moves a lock; it does not let the new holder lock a record
        // that nobody could lock (EnsureCanAcquireLock lets an overrider through on Closed).
        if (Status == RecordStatus.Closed)
        {
            throw new DomainException(
                "record.closed.lock",
                "Closed records cannot be locked.");
        }
    }

    /// <summary>
    /// Moves a live lock held by another user to the acting user (issue #127), for example when an
    /// officer has gone off shift with the record still in modify mode. Needs
    /// <see cref="IModificationContext.CanOverrideLocks"/> and a reason, and raises
    /// <see cref="LockOverriddenDomainEvent{TAggregate}"/> naming the previous holder, so the audit
    /// trail shows who took the record from whom and why. The previous holder's next save, renew
    /// or release is refused by the ordinary lock-ownership checks.
    /// </summary>
    /// <remarks>
    /// Only a lock that is still live can be taken over. An unlocked record, or one whose lock has
    /// passed <paramref name="lockTimeout"/>, is free: <see cref="AcquireLock"/> takes it with no
    /// reason. The rules for locking a record at all (not deleted, voided, archived or closed) apply
    /// to the new holder as they would to a plain acquire.
    /// </remarks>
    public virtual void TakeOverLock(IModificationContext context, string reason, TimeSpan lockTimeout)
    {
        EnsureCanTakeOverLock(context, lockTimeout);

        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new DomainException(
                "record.lock.takeover.reason",
                "Give a reason for taking over the lock.");
        }

        if (trimmed.Length > LockTakeoverRules.ReasonMaxLength)
        {
            throw new DomainException(
                "record.lock.takeover.reason",
                $"The reason can be at most {LockTakeoverRules.ReasonMaxLength} characters.");
        }

        var previousHolder = LockedByUserId!.Value;
        var previousLockedAt = LockedAtUtc;
        var now = Clock.UtcNow;

        LockedByUserId = context.UserId;
        LockedAtUtc = now;

        AddDomainEvent(new LockOverriddenDomainEvent<TAggregate>(
            Id, context.UserId, previousHolder, previousLockedAt, trimmed, now));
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

    /// <summary>
    /// Releases the lock of a holder who may no longer see the record (roadmap 1.3, PR 4c): a restriction was applied to
    /// it, or their place on its access list ended, while they had it open. Without this their next save would be refused
    /// as "not found" and the record would stay locked against everyone who may still edit it until the lock lapsed. It is
    /// recorded as a release by <paramref name="userId"/>, whose change caused it, as the lock trail records every other
    /// release; the caller decides that the holder may no longer see the record.
    /// </summary>
    public virtual void ReleaseLockOfHolderWhoCannotSee(Guid userId)
    {
        if (LockedByUserId is null)
            return;

        LockedByUserId = null;
        LockedAtUtc = null;
        AddDomainEvent(new LockReleasedDomainEvent<TAggregate>(Id, userId));
    }

    /// <summary>
    /// A record deleted under a lock leaves it unlocked (1.25 PR 7, found by the citations session). Before, the lock
    /// stayed: the holder's release after the delete was a 404, and a restore brought the record back still locked to
    /// them. The delete commands refuse a live lock of anyone else's, so what is cleared here is the deleter's own lock or
    /// one that lapsed; it is recorded as a release by the deleter, as the lock trail records every other release.
    /// </summary>
    public override void SoftDelete(Guid userId)
    {
        base.SoftDelete(userId);
        if (LockedByUserId is null)
            return;

        LockedByUserId = null;
        LockedAtUtc = null;
        AddDomainEvent(new LockReleasedDomainEvent<TAggregate>(Id, userId));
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

