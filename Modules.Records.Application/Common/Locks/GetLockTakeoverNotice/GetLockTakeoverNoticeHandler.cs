using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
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
    IUserLookupService users)
    : IRequestHandler<GetLockTakeoverNoticeQuery, LockTakeoverNoticeDto?>
{
    private const string LockOverridden = "LockOverridden";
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
        // on, as everywhere else; the other lockable records (the shared indices, orders, warrants) carry no restrictions.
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
            .WhereRestrictionsAllow(access, a => a.AggregateId)
            // Nor one outside the user's read scope for its type (roadmap 1.3, PR 5); other lockable records pass.
            .WhereInReadScope(access, a => a.RecordType, a => a.AggregateId)
            .OrderByDescending(a => a.OccurredOnUtc)
            .Select(a => new { a.UserId, a.UserDisplayName, a.OccurredOnUtc, a.Payload })
            .ToListAsync(cancellationToken);

        foreach (var takeover in takeovers)
        {
            if (takeover.UserId is not { } takenBy
                || !TryReadPayload(takeover.Payload, out var previousHolder, out var reason)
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
            return new LockTakeoverNoticeDto(takenBy, name, takeover.OccurredOnUtc, reason) { LockUnchangedSince = !lockMovedSince };
        }

        return null;
    }

    private static bool TryReadPayload(string payload, out Guid previousHolder, out string reason)
    {
        previousHolder = Guid.Empty;
        reason = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (!root.TryGetProperty("PreviousHolderUserId", out var holder) || !holder.TryGetGuid(out previousHolder))
                return false;
            if (root.TryGetProperty("Reason", out var r) && r.ValueKind == JsonValueKind.String)
                reason = r.GetString() ?? string.Empty;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
