using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.ProtectionOrders;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Warrants;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;

/// <summary>
/// Reads the record's most recent takeover of the current user's lock from the audit trail, where the
/// takeover is recorded with the previous holder (see <c>LockOverriddenDomainEvent</c>). It answers only
/// the user the lock was taken from, and only until they lock the record again, by acquiring it or by taking it
/// over in turn; a later takeover from someone else does not hide it.
/// </summary>
public sealed class GetLockTakeoverNoticeHandler(
    IApplicationDbContext db,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser,
    IUserLookupService users)
    : IRequestHandler<GetLockTakeoverNoticeQuery, LockTakeoverNoticeDto?>
{
    private const string LockOverridden = LockTakeoverRows.ActionType;
    private const string LockAcquired = "LockAcquired";

    public async Task<LockTakeoverNoticeDto?> Handle(GetLockTakeoverNoticeQuery request, CancellationToken cancellationToken)
    {
        var me = tenantProvider.GetUserId();
        if (me == Guid.Empty)
            return null;

        // The latest takeover of this user's lock, not just the latest takeover: when the lock was taken over
        // again since, from whoever took it from this user, this user still needs to hear who took it from them.
        // The previous holder is in the payload, so it is read here; a record is taken over only a few times.
        // A restricted incident, arrest or citation the user may no longer see answers as one with no notice (roadmap 1.3,
        // PR 4c): the notice says who took the lock and why, which is about the record. A narrative follows the records it is
        // on, as everywhere else, and a name that is closed to the user is asked of below: the mark a name can carry (1.17 D20, 1.20 PR 7b-4) is no
        // record's, and closes nothing once a live record opens the name. The other lockable records (locations, orders, warrants) carry no restrictions.
        var access = db.Access;
        var restrictableOwners = db.NarrativeLinks.AsNoTracking()
            .Where(l => l.NarrativeId == request.RecordId
                        && (l.OwnerType == RestrictableRecordTypes.Incident
                            || l.OwnerType == RestrictableRecordTypes.Arrest
                            || l.OwnerType == RestrictableRecordTypes.Citation))
            .Select(l => new { l.OwnerType, l.OwnerId });
        if (await restrictableOwners.AnyAsync(cancellationToken)
            && !await restrictableOwners.WhereRestrictionsAllow(access, l => l.OwnerId)
                .WhereInReadScope(access, l => l.OwnerType, l => l.OwnerId).AnyAsync(cancellationToken))
            return null;

        var takeovers = await db.AuditLogReadModels
            .AsNoTracking()
            .Where(a => a.AggregateId == request.RecordId && a.ActionType == LockOverridden && a.UserId != null)
            .WhereRestrictionsAllow(access, a => a.RecordType == AuditSubjects.Name ? Guid.Empty : a.AggregateId)
            // Nor one outside the user's read scope for its type (roadmap 1.3, PR 5); other lockable records pass.
            .WhereInReadScope(access, a => a.RecordType, a => a.AggregateId)
            .OrderByDescending(a => a.OccurredOnUtc)
            .Select(a => new { a.UserId, a.UserDisplayName, a.OccurredOnUtc, a.Payload, a.RecordType })
            .ToListAsync(cancellationToken);

        // Nor of a field contact that is gone from everybody's screens, past its retention period (roadmap 1.17, D17) or deleted.
        if (takeovers.Any(t => t.RecordType == RestrictableRecordTypes.FieldContact)
            && !await db.FieldContacts.AsNoTracking().WhereVisibleTo(access).AnyAsync(c => c.Id == request.RecordId, cancellationToken))
            return null;

        // Nor of a name that the user does not find any more (D15).
        if (takeovers.Any(t => t.RecordType == AuditSubjects.Name)
            && (await AgencyScopeExtensions.HiddenNamesAsync(db.JuvenileOnlyNameRecords, access, [request.RecordId], cancellationToken)).Count > 0)
            return null;

        foreach (var takeover in takeovers)
        {
            if (takeover.UserId is not { } takenBy
                || !LockTakeoverRows.TryRead(takeover.Payload, out var previousHolder, out var reason)
                || previousHolder != me)
                continue;

            // Locked again since, by acquiring the lock or by taking it over in turn (a takeover records only
            // LockOverridden, with this user as the one who took it; 1.25 PR 7): whatever refused this user now
            // is not that takeover.
            var reacquired = await db.AuditLogReadModels
                .AsNoTracking()
                .AnyAsync(a =>
                    a.AggregateId == request.RecordId &&
                    (a.ActionType == LockAcquired || a.ActionType == LockOverridden) &&
                    a.UserId == me &&
                    a.OccurredOnUtc > takeover.OccurredOnUtc,
                    cancellationToken);
            if (reacquired)
                return null;

            var name = takeover.UserDisplayName ?? await users.GetDisplayNameAsync(takenBy, cancellationToken);
            var lockMovedSince = await db.AuditLogReadModels
                .AsNoTracking()
                .AnyAsync(a =>
                    a.AggregateId == request.RecordId &&
                    a.ActionType.StartsWith("Lock") &&
                    a.OccurredOnUtc > takeover.OccurredOnUtc,
                    cancellationToken);
            var shown = await ReasonShownAsync(takeover.RecordType, request.RecordId, reason, cancellationToken);
            return new LockTakeoverNoticeDto(takenBy, name, takeover.OccurredOnUtc, shown) { LockUnchangedSince = !lockMovedSince };
        }

        return null;
    }

    /// <summary>
    /// Victim pseudonyms (roadmap 1.27; the owner's ruling of 24 December 2026 for an arrest's): the reason as the user is shown what else is
    /// typed on the record, under the incidents its own screens go by. On an approved report it is an amendment's reason, which the review shows
    /// so. A record whose screens keep the true name (a citation, a name) goes by none, and gives it as typed. A location is on no incident: its
    /// reason is shown as its comments are, without the name of a protected person whose place it is (roadmap 1.12).
    /// </summary>
    private async Task<string> ReasonShownAsync(string recordType, Guid recordId, string reason, CancellationToken cancellationToken)
    {
        if (recordType == AuditSubjects.Location)
            return (await ScreenPseudonyms.ForPlacesAsync(db, currentUser, [PlaceTyped.Saying(recordId, reason)], cancellationToken)).Text(recordId, reason) ?? reason;
        // Under those of the incidents a warrant or an order came from, but for whom it names itself: as what else is typed on it is shown. Withheld where it cannot
        // be read, and so not known which those are (the caller works in another agency now).
        if (recordType == AuditSubjects.Warrant)
            return await db.Warrants.AsNoTracking().ReadToDecide(db.Access).FirstOrDefaultAsync(w => w.Id == recordId, cancellationToken) is { } warrant
                ? (await WarrantPseudonyms.LoadAsync(db, currentUser, [warrant], cancellationToken)).For(warrant, isTold: false).Text(reason) ?? reason
                : PseudonymText.Withheld;
        if (recordType == AuditSubjects.ProtectionOrder)
            return await db.ProtectionOrders.AsNoTracking().ReadToDecide(db.Access).FirstOrDefaultAsync(o => o.Id == recordId, cancellationToken) is { } order
                ? (await ProtectionOrderPseudonyms.LoadAsync(db, currentUser, [order], cancellationToken)).For(order, isTold: false).Text(reason) ?? reason
                : PseudonymText.Withheld;
        var incidents = recordType == AuditSubjects.Narrative
            ? await ScreenPseudonyms.IncidentsOfNarrativeAsync(db, recordId, cancellationToken)
            : await ScreenPseudonyms.IncidentsOfAsync(db, recordType, recordId, cancellationToken);
        return (await ScreenPseudonyms.LoadAsync(db, currentUser, incidents, cancellationToken)).For(incidents).Text(reason) ?? reason;
    }
}
