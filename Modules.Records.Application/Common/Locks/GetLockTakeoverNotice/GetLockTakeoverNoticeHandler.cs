using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;

/// <summary>
/// Reads the record's most recent lock takeover from the audit trail, where the takeover is
/// recorded with the previous holder (see <c>LockOverriddenDomainEvent</c>). It answers only the
/// user the lock was taken from, and only until they lock the record again.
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

        var takeover = await db.AuditLogReadModels
            .AsNoTracking()
            .Where(a => a.AggregateId == request.RecordId && a.ActionType == LockOverridden)
            .OrderByDescending(a => a.OccurredOnUtc)
            .Select(a => new { a.UserId, a.UserDisplayName, a.OccurredOnUtc, a.Payload })
            .FirstOrDefaultAsync(cancellationToken);

        if (takeover?.UserId is not { } takenBy)
            return null;

        if (!TryReadPayload(takeover.Payload, out var previousHolder, out var reason) || previousHolder != me)
            return null;

        // Locked again since: whatever refused this user now is not that takeover.
        var reacquired = await db.AuditLogReadModels
            .AsNoTracking()
            .AnyAsync(a =>
                a.AggregateId == request.RecordId &&
                a.ActionType == LockAcquired &&
                a.UserId == me &&
                a.OccurredOnUtc > takeover.OccurredOnUtc,
                cancellationToken);
        if (reacquired)
            return null;

        var name = takeover.UserDisplayName ?? await users.GetDisplayNameAsync(takenBy, cancellationToken);
        return new LockTakeoverNoticeDto(takenBy, name, takeover.OccurredOnUtc, reason);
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
