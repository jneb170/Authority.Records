using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Application.Common.Locks;

/// <summary>
/// Server-side checks shared by the TakeOver*Lock handlers (issue #127). The handlers, not only the
/// page, decide who may take over a lock: the agency's <see cref="LockTakeoverRoles"/> setting, and
/// for a shared master-index record, that the holder works for the same agency.
/// </summary>
internal static class LockTakeover
{
    /// <summary>
    /// Refuses unless the current user holds one of the agency's takeover roles, then returns a
    /// modification context carrying the override permission for this one operation. The ambient
    /// context never carries it, so a takeover is the only way to move a live lock.
    /// </summary>
    public static async Task<IModificationContext> AuthorizeAsync(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        IModificationContext context,
        Guid agencyId,
        CancellationToken cancellationToken)
    {
        if (!await LockTakeoverRoles.IsPermittedAsync(db, currentUser, agencyId, cancellationToken))
            throw new UnauthorizedAccessException(
                "Your agency does not let your role take over another user's lock.");

        return new UserModificationContext(
            context.UserId,
            canOverrideLocks: true,
            canModifyClosedRecords: context.CanModifyClosedRecords,
            isSystem: context.IsSystem);
    }

    /// <summary>
    /// Names and locations are shared by every agency in the jurisdiction. A supervisor supervises
    /// their own agency, so a lock held by a user of another agency is not theirs to take over.
    /// When the holder's agency is unknown (a lock taken before the agency was recorded, or a
    /// removed user) the takeover is allowed: the lock would expire on its own anyway.
    /// </summary>
    public static void EnsureHolderInAgency(Guid? holderAgencyId, Guid agencyId)
    {
        if (holderAgencyId is { } holderAgency && holderAgency != Guid.Empty && holderAgency != agencyId)
            throw new UnauthorizedAccessException(
                "This record is locked by a user of another agency. Only their agency can take the lock over.");
    }

    /// <summary><see cref="EnsureHolderInAgency"/> for a record that stores no locking agency (a name).</summary>
    public static async Task EnsureHolderInAgencyAsync(
        IUserLookupService users,
        Guid? holderUserId,
        Guid agencyId,
        CancellationToken cancellationToken)
    {
        if (holderUserId is not { } holder)
            return;

        EnsureHolderInAgency(await users.GetAgencyIdAsync(holder, cancellationToken), agencyId);
    }

    /// <summary>Code of the refusal when another save to the record won the race.</summary>
    public const string ConflictCode = "record.lock.takeover.conflict";

    /// <summary>
    /// Saves a takeover. When two people take the same lock over at once, or the holder saves at that
    /// moment, the record's concurrency check stops the later save; that user is told so in words,
    /// not with EF's exception text.
    /// </summary>
    public static async Task SaveAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new DomainException(ConflictCode, "Someone else took over or changed this lock first. Reload and try again.", ex);
        }
    }

    /// <summary>The reason rules every TakeOver*Lock validator applies.</summary>
    public static IRuleBuilderOptions<T, string> LockTakeoverReason<T>(this IRuleBuilder<T, string> rule) =>
        rule
            .Must(r => !string.IsNullOrWhiteSpace(r))
                .WithMessage("Give a reason for taking over the lock.")
            .Must(r => r is null || r.Trim().Length <= LockTakeoverRules.ReasonMaxLength)
                .WithMessage($"The reason can be at most {LockTakeoverRules.ReasonMaxLength} characters.");
}
