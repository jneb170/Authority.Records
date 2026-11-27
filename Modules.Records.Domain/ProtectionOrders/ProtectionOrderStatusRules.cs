namespace Modules.Records.Domain.ProtectionOrders;

/// <summary>The facts the status of an order is worked out from (roadmap 1.18, D2).</summary>
/// <param name="EffectiveOn">The date the order takes effect, as written on it.</param>
/// <param name="ExpiryKind">How the order states its end.</param>
/// <param name="ExpiresOn">The stated expiry date; only with <see cref="ProtectionOrderExpiryKind.Date"/>.</param>
/// <param name="TerminatedOn">The date a standing termination takes effect, or null when none stands.</param>
/// <param name="ExpiryMayMoveByLaw">True when the type's state rule says the law can extend the order after its stated date.</param>
public sealed record ProtectionOrderStatusFacts(
    DateOnly EffectiveOn,
    ProtectionOrderExpiryKind ExpiryKind,
    DateOnly? ExpiresOn,
    DateOnly? TerminatedOn,
    bool ExpiryMayMoveByLaw);

/// <summary>
/// Whether an order is in effect by this agency's records, worked out from its facts and the agency's local date
/// (roadmap 1.18, D2), never stored. The list queries apply the same rules in SQL; one table of cases tests both.
/// </summary>
/// <remarks>
/// Dates are calendar dates as written on the order, read in the agency's time zone (D4). A stated expiry time is
/// shown but never applied: on the expiry date the status is <see cref="ProtectionOrderStatus.ExpiresToday"/> all
/// day, because the law gives no hour and the court's zone may not be the agency's.
/// </remarks>
public static class ProtectionOrderStatusRules
{
    /// <summary>The most days ahead the expiring-soon window may reach (setting <c>ProtectionOrderExpiringSoonDays</c>).</summary>
    public const int MaxExpiringSoonDays = 90;

    public const int DefaultExpiringSoonDays = 14;

    /// <summary>The status on <paramref name="today"/>; the first rule that applies wins.</summary>
    public static ProtectionOrderStatus Evaluate(ProtectionOrderStatusFacts facts, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(facts);

        if (facts.TerminatedOn is { } terminatedOn && terminatedOn <= today)
            return ProtectionOrderStatus.Terminated;

        if (facts.ExpiryKind == ProtectionOrderExpiryKind.Date && facts.ExpiresOn is { } expiresOn && expiresOn < today)
            return facts.ExpiryMayMoveByLaw ? ProtectionOrderStatus.PastStatedExpiry : ProtectionOrderStatus.Expired;

        if (facts.EffectiveOn > today)
            return ProtectionOrderStatus.NotYetInEffect;

        if (facts.ExpiryKind == ProtectionOrderExpiryKind.Date && facts.ExpiresOn == today)
            return ProtectionOrderStatus.ExpiresToday;

        if (facts.ExpiryKind == ProtectionOrderExpiryKind.NotStated)
            return ProtectionOrderStatus.ExpiryNotRecorded;

        return ProtectionOrderStatus.InEffect;
    }

    /// <summary>
    /// True for an order in effect whose stated expiry is within <paramref name="windowDays"/> days of today. A window of
    /// 0 switches the flag off.
    /// </summary>
    public static bool IsExpiringSoon(ProtectionOrderStatusFacts facts, DateOnly today, int windowDays) =>
        windowDays > 0
        && Evaluate(facts, today) == ProtectionOrderStatus.InEffect
        && facts.ExpiryKind == ProtectionOrderExpiryKind.Date
        && facts.ExpiresOn is { } expiresOn
        && expiresOn <= today.AddDays(windowDays);

    /// <summary>
    /// What the name section and the "in force" list mean: in effect, or possibly in effect and shown with a warning
    /// (expires today, expiry not recorded, past a stated expiry the law can move). Never a terminated, expired or
    /// not-yet-effective order.
    /// </summary>
    public static bool IsInForce(ProtectionOrderStatus status) => status is
        ProtectionOrderStatus.InEffect or ProtectionOrderStatus.ExpiresToday
        or ProtectionOrderStatus.ExpiryNotRecorded or ProtectionOrderStatus.PastStatedExpiry;
}
