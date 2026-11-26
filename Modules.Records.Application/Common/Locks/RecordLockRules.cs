using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Application.Common.Locks;

/// <summary>Lock rules a command applies where the aggregate method it calls has none of its own.</summary>
public static class RecordLockRules
{
    /// <summary>
    /// Refuses a change to a record while another user holds a live lock on it. The pages offer such changes (a
    /// name's or location's Delete) only to the user editing the record; the command keeps them from happening under
    /// someone else's edit, whoever sends it.
    /// </summary>
    /// <param name="what">The record, as the message names it ("name").</param>
    /// <param name="done">What would be done to it ("deleted").</param>
    public static void EnsureNotBeingEditedByAnother<TAggregate>(
        LockableAggregateRoot<TAggregate> record, Guid userId, TimeSpan lockTimeout, string what, string done)
        where TAggregate : LockableAggregateRoot<TAggregate>
    {
        if (record.IsLocked && record.LockedByUserId != userId && record.IsLockActive(lockTimeout))
            throw new DomainException(
                "record.locked",
                $"This {what} is being edited by another user. It can't be {done} until they release it.");
    }

    /// <summary>
    /// Requires the caller's own live lock, for a change the page makes only while the user edits the record and
    /// that its state could otherwise leave open to anyone: a closed arrest cannot be locked, so a rule that only
    /// refuses another user's lock would let any writer archive it. Another user's live lock is refused as in
    /// <see cref="EnsureNotBeingEditedByAnother{TAggregate}"/>; no lock, or a lapsed one, is <c>record.lock.required</c>.
    /// </summary>
    public static void EnsureHeldByCaller<TAggregate>(
        LockableAggregateRoot<TAggregate> record, Guid userId, TimeSpan lockTimeout, string what, string done)
        where TAggregate : LockableAggregateRoot<TAggregate>
    {
        EnsureNotBeingEditedByAnother(record, userId, lockTimeout, what, done);
        if (!record.IsLocked || record.LockedByUserId != userId || !record.IsLockActive(lockTimeout))
            throw new DomainException(
                "record.lock.required",
                $"Edit the {what} (take its lock) before it can be {done}.");
    }
}
