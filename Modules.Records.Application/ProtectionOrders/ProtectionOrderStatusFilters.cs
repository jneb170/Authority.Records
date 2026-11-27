using System.Linq.Expressions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Application.ProtectionOrders;

/// <summary>What a list asks for (D2): one of the statuses, or one of the two groups the screens offer.</summary>
public enum ProtectionOrderStatusFilter
{
    InForce,
    ExpiringSoon,
    InEffect,
    ExpiresToday,
    ExpiryNotRecorded,
    PastStatedExpiry,
    Expired,
    NotYetInEffect,
    Terminated,
}

/// <summary>
/// The status rules of <see cref="ProtectionOrderStatusRules"/> as query expressions, so a list filters in the database.
/// The dates are worked out in C# (today, today plus the window) and passed in as values; no date arithmetic runs in
/// SQL. <c>ProtectionOrderStatusFilterTests</c> runs one table of cases through both.
/// </summary>
internal static class ProtectionOrderStatusFilters
{
    /// <summary>
    /// <see cref="ProtectionOrder.ServiceState"/> is <see cref="ProtectionOrderServiceState.Served"/>: a standing served
    /// entry for the latest standing version (the latest standing modification, or the original order when there is none).
    /// </summary>
    public static readonly Expression<Func<ProtectionOrder, bool>> Served = o =>
        o.ServiceEntries.Any(e => e.WithdrawnAtUtc == null && e.Outcome == ProtectionOrderServiceOutcome.Served
            && e.ModificationId == o.Modifications.Where(m => m.WithdrawnAtUtc == null)
                .OrderByDescending(m => m.ModifiedOn).ThenByDescending(m => m.RecordedAtUtc)
                .Select(m => (Guid?)m.Id)
                .FirstOrDefault());

    /// <summary>Not <see cref="Served"/>: nothing recorded, attempts only, or the latest modification not served.</summary>
    public static readonly Expression<Func<ProtectionOrder, bool>> NotServed = o =>
        !o.ServiceEntries.Any(e => e.WithdrawnAtUtc == null && e.Outcome == ProtectionOrderServiceOutcome.Served
            && e.ModificationId == o.Modifications.Where(m => m.WithdrawnAtUtc == null)
                .OrderByDescending(m => m.ModifiedOn).ThenByDescending(m => m.RecordedAtUtc)
                .Select(m => (Guid?)m.Id)
                .FirstOrDefault());

    /// <param name="today">The agency's date.</param>
    /// <param name="soonUntil">The last date an expiring-soon order may expire on; null when the flag is off.</param>
    /// <param name="movableTypeIds">The agency's order types whose expiry the law can move (D7).</param>
    public static Expression<Func<ProtectionOrder, bool>> For(
        ProtectionOrderStatusFilter filter, DateOnly today, DateOnly? soonUntil, IReadOnlyCollection<Guid> movableTypeIds)
    {
        var date = ProtectionOrderExpiryKind.Date;
        var notStated = ProtectionOrderExpiryKind.NotStated;
        var never = ProtectionOrderExpiryKind.NonExpiring;

        // D17: a standing termination taking effect on or before today ends the order, whatever its dates say.
        return filter switch
        {
            ProtectionOrderStatusFilter.Terminated => o =>
                o.Terminations.Any(t => t.WithdrawnAtUtc == null && t.EffectiveOn <= today),
            ProtectionOrderStatusFilter.PastStatedExpiry => o =>
                !o.Terminations.Any(t => t.WithdrawnAtUtc == null && t.EffectiveOn <= today)
                && o.ExpiryKind == date && o.ExpiresOn < today && movableTypeIds.Contains(o.TypeId),
            ProtectionOrderStatusFilter.Expired => o =>
                !o.Terminations.Any(t => t.WithdrawnAtUtc == null && t.EffectiveOn <= today)
                && o.ExpiryKind == date && o.ExpiresOn < today && !movableTypeIds.Contains(o.TypeId),
            ProtectionOrderStatusFilter.NotYetInEffect => o =>
                !o.Terminations.Any(t => t.WithdrawnAtUtc == null && t.EffectiveOn <= today)
                && o.EffectiveOn > today && !(o.ExpiryKind == date && o.ExpiresOn < today),
            ProtectionOrderStatusFilter.ExpiresToday => o =>
                !o.Terminations.Any(t => t.WithdrawnAtUtc == null && t.EffectiveOn <= today)
                && o.EffectiveOn <= today && o.ExpiryKind == date && o.ExpiresOn == today,
            ProtectionOrderStatusFilter.ExpiryNotRecorded => o =>
                !o.Terminations.Any(t => t.WithdrawnAtUtc == null && t.EffectiveOn <= today)
                && o.EffectiveOn <= today && o.ExpiryKind == notStated,
            ProtectionOrderStatusFilter.InEffect => o =>
                !o.Terminations.Any(t => t.WithdrawnAtUtc == null && t.EffectiveOn <= today)
                && o.EffectiveOn <= today && (o.ExpiryKind == never || (o.ExpiryKind == date && o.ExpiresOn > today)),
            ProtectionOrderStatusFilter.ExpiringSoon => soonUntil is { } until
                ? o => !o.Terminations.Any(t => t.WithdrawnAtUtc == null && t.EffectiveOn <= today)
                       && o.EffectiveOn <= today && o.ExpiryKind == date && o.ExpiresOn > today && o.ExpiresOn <= until
                : o => false,
            ProtectionOrderStatusFilter.InForce => o =>
                !o.Terminations.Any(t => t.WithdrawnAtUtc == null && t.EffectiveOn <= today)
                && ((o.EffectiveOn <= today && (o.ExpiryKind == never || o.ExpiryKind == notStated
                                                || (o.ExpiryKind == date && o.ExpiresOn >= today)))
                    || (o.ExpiryKind == date && o.ExpiresOn < today && movableTypeIds.Contains(o.TypeId))),
            _ => o => false,
        };
    }
}
