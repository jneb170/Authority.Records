using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Application.FieldContacts;
using Modules.Records.Application.Narratives;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Common.Locks;

/// <summary>What a takeover needs once every check has passed: the override context, the record's lock timeout.</summary>
internal sealed record LockTakeoverGrant(IModificationContext Context, TimeSpan LockTimeout, Guid AgencyId);

/// <summary>The services <see cref="LockTakeover.EnsureAllowedAsync{T}"/> reads.</summary>
internal sealed record LockTakeoverServices(
    IApplicationDbContext Db,
    ITenantProvider Tenant,
    IModificationContext Modification,
    ICurrentUserContext CurrentUser,
    IUserLookupService Users);

/// <summary>
/// Server-side checks shared by the TakeOver*Lock handlers (issue #127). The handlers, not only the
/// page, decide who may take over a lock: the agency's <see cref="LockTakeoverRoles"/> setting, and
/// for a shared master-index record, that the holder works for the same agency.
/// </summary>
internal static class LockTakeover
{
    /// <summary>
    /// A takeover acts on a lock holder the caller was shown, so it needs what lets them see who holds locks:
    /// <c>records.read</c>, beside the record's write permission the command's pipeline checks (agreed with the Permissions
    /// track after #314's review). The lock-refusal advice needs it too, so the two agree for every role an agency builds.
    /// Each take-over handler asks it before it looks the record up, so a role without it learns nothing of the record;
    /// <see cref="AuthorizeAsync"/> and <see cref="EnsureAllowedAsync{T}"/> ask it again, for any path that skips that.
    /// </summary>
    public static void EnsureMayTakeOver(ICurrentUserContext currentUser)
    {
        if (!currentUser.HasPermission(Permissions.RecordsRead))
            throw new UnauthorizedAccessException("Taking over a lock needs the records.read permission, which shows who holds locks.");
    }

    /// <summary>The record a takeover is for: by id, in the caller's jurisdiction, as the query filters let them see it.</summary>
    public static Task<T?> FindAsync<T>(IQueryable<T> records, Guid id, ITenantProvider tenant, CancellationToken cancellationToken)
        where T : LockableAggregateRoot<T>, IMultiTenant
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        return records.FirstOrDefaultAsync(r => r.Id == id && r.JurisdictionId == jurisdictionId, cancellationToken);
    }

    /// <summary>
    /// Every check a TakeOver*Lock handler makes before it moves the lock, in its order: <c>records.read</c>; for a
    /// narrative, that the caller may reach and change it; for a field contact, that the caller could take its lock were it free
    /// (<see cref="FieldContactAuthority.EnsureMayLockAsync"/>); the agency's takeover roles; for a shared record (a name, a
    /// location, a narrative, a property item), that the holder works for the caller's agency; and the record's own rules
    /// (<see cref="LockableAggregateRoot{TAggregate}.EnsureCanTakeOverLock"/>). A vehicle is shared as a property item is. Each refusal is the exception the
    /// takeover answers with. <c>CanTakeOverRecordLockQuery</c> runs the same checks, so the advice a lock refusal
    /// gives and the takeover itself agree. The take-over command's permission is the pipeline's, checked before.
    /// </summary>
    /// <param name="expectedHolderUserId">The holder the caller was shown, if any (1.25 PR 7): refused as a conflict
    /// (<see cref="ConflictCode"/>) when another user holds the lock by now, so a takeover offered for one holder
    /// never takes the lock from another.</param>
    public static async Task<LockTakeoverGrant> EnsureAllowedAsync<T>(
        T record, LockTakeoverServices services, Guid? expectedHolderUserId, CancellationToken cancellationToken)
        where T : LockableAggregateRoot<T>
    {
        var (db, tenant, _, currentUser, users) = services;
        EnsureMayTakeOver(currentUser);

        if (record is Narrative narrative)
        {
            await AgencyRecordAccess.EnsureCanAccessNarrativeAsync(db, narrative.Id, cancellationToken);
            await IncidentNarrativeGuard.EnsureCanChangeAsync(
                db, currentUser, tenant.GetUserId(), narrative.Id, narrative.CreatedBy, NarrativeChange.Edit, cancellationToken);
        }

        if (record is FieldContact contact)
            await FieldContactAuthority.EnsureMayLockAsync(db, currentUser, tenant.GetUserId(), contact, cancellationToken);

        var agencyId = tenant.GetAgencyId();
        var context = await AuthorizeAsync(db, currentUser, services.Modification, agencyId, cancellationToken);

        // Narratives use their own, much longer timeout, as AcquireNarrativeLock does. A held property item's lock
        // runs on its holder's agency's timeout, as TakeOverPropertyItemLock reads it.
        var lockTimeout = record switch
        {
            Narrative => await LockTimeoutResolver.ResolveAsync(
                db, agencyId, ConfigurationKeys.NarrativeLockTimeoutSeconds, ConfigurationKeys.DefaultNarrativeLockTimeoutSeconds, cancellationToken),
            PropertyItem { LockedByUserId: not null, LockedByAgencyId: { } holder } =>
                await LockTimeoutResolver.ResolveAsync(db, holder, cancellationToken),
            Vehicle { LockedByUserId: not null, LockedByAgencyId: { } holder } =>
                await LockTimeoutResolver.ResolveAsync(db, holder, cancellationToken),
            _ => await LockTimeoutResolver.ResolveAsync(db, agencyId, cancellationToken),
        };

        // The holder the caller was shown, checked before the rules that depend on who holds the lock (their agency),
        // so a screen that named another holder is told to reload, not refused for a holder it never showed. A lock
        // that is free by now is left to the record's own rule (record.lock.takeover.free).
        if (expectedHolderUserId is { } expected && record.GetActiveLockHolder(lockTimeout) is { } holderNow && holderNow != expected)
            throw new DomainException(
                ConflictCode,
                "Someone else holds this lock now, not the user you were shown. Reload to see who holds it, then try again.");

        switch (record)
        {
            case Name name:
                await EnsureHolderInAgencyAsync(users, name.GetActiveLockHolder(lockTimeout), agencyId, cancellationToken);
                break;
            case Location location when location.IsLockActive(lockTimeout):
                EnsureHolderInAgency(location.LockedByAgencyId, agencyId);
                break;
            case Narrative shared when shared.IsLockActive(lockTimeout):
                EnsureHolderInAgency(shared.LockedByAgencyId, agencyId);
                break;
            case PropertyItem item when item.IsLockActive(lockTimeout):
                EnsureHolderInAgency(item.LockedByAgencyId, agencyId);
                break;
            case Vehicle vehicle when vehicle.IsLockActive(lockTimeout):
                EnsureHolderInAgency(vehicle.LockedByAgencyId, agencyId);
                break;
        }

        record.EnsureCanTakeOverLock(context, lockTimeout);
        return new LockTakeoverGrant(context, lockTimeout, agencyId);
    }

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
        // Every takeover reaches here, the property item's too, whichever way its handler is written.
        EnsureMayTakeOver(currentUser);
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
