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
}
