using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Common.Locks;

/// <summary>
/// The audit rows of a record's lock takeovers (<c>LockOverriddenDomainEvent</c>), the only place that keeps who lost the lock and the
/// reason typed.
/// </summary>
internal static class LockTakeoverRows
{
    public const string ActionType = "LockOverridden";

    /// <summary>
    /// Why the lock of each of the records was ever taken over, as typed, by the record's id, whatever the caller may read of the log: only to
    /// decide, never to show.
    /// </summary>
    public static async Task<ILookup<Guid, string>> ReasonsAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> recordIds, CancellationToken cancellationToken)
    {
        var rows = await db.AuditLogReadModels.AsNoTracking()
            .Where(a => recordIds.Contains(a.AggregateId) && a.ActionType == ActionType)
            .Select(a => new { a.AggregateId, a.Payload }).ToListAsync(cancellationToken);
        return rows.Select(r => (r.AggregateId, Reason: TryRead(r.Payload, out _, out var reason) ? reason : string.Empty))
            .Where(r => r.Reason.Length > 0).ToLookup(r => r.AggregateId, r => r.Reason);
    }

    /// <summary>False for a row that says nothing of a takeover, as one emptied after a court order.</summary>
    public static bool TryRead(string payload, out Guid previousHolder, out string reason)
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
