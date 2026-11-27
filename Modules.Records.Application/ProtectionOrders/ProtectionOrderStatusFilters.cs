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
    /// <param name="today">The agency's date.</param>
    /// <param name="soonUntil">The last date an expiring-soon order may expire on; null when the flag is off.</param>
    /// <param name="movableTypeIds">The agency's order types whose expiry the law can move (D7).</param>
    public static Expression<Func<ProtectionOrder, bool>> For(
        ProtectionOrderStatusFilter filter, DateOnly today, DateOnly? soonUntil, IReadOnlyCollection<Guid> movableTypeIds)
    {
        var date = ProtectionOrderExpiryKind.Date;
        var notStated = ProtectionOrderExpiryKind.NotStated;
        var never = ProtectionOrderExpiryKind.NonExpiring;

        return filter switch
        {
            // No termination is recorded yet in this slice (roadmap 1.18, PR 3 adds it), so none is terminated.
            ProtectionOrderStatusFilter.Terminated => o => false,
            ProtectionOrderStatusFilter.PastStatedExpiry => o =>
                o.ExpiryKind == date && o.ExpiresOn < today && movableTypeIds.Contains(o.TypeId),
            ProtectionOrderStatusFilter.Expired => o =>
                o.ExpiryKind == date && o.ExpiresOn < today && !movableTypeIds.Contains(o.TypeId),
            ProtectionOrderStatusFilter.NotYetInEffect => o =>
                o.EffectiveOn > today && !(o.ExpiryKind == date && o.ExpiresOn < today),
            ProtectionOrderStatusFilter.ExpiresToday => o =>
                o.EffectiveOn <= today && o.ExpiryKind == date && o.ExpiresOn == today,
            ProtectionOrderStatusFilter.ExpiryNotRecorded => o =>
                o.EffectiveOn <= today && o.ExpiryKind == notStated,
            ProtectionOrderStatusFilter.InEffect => o =>
                o.EffectiveOn <= today && (o.ExpiryKind == never || (o.ExpiryKind == date && o.ExpiresOn > today)),
            ProtectionOrderStatusFilter.ExpiringSoon => soonUntil is { } until
                ? o => o.EffectiveOn <= today && o.ExpiryKind == date && o.ExpiresOn > today && o.ExpiresOn <= until
                : o => false,
            ProtectionOrderStatusFilter.InForce => o =>
                (o.EffectiveOn <= today && (o.ExpiryKind == never || o.ExpiryKind == notStated
                                            || (o.ExpiryKind == date && o.ExpiresOn >= today)))
                || (o.ExpiryKind == date && o.ExpiresOn < today && movableTypeIds.Contains(o.TypeId)),
            _ => o => false,
        };
    }
}
