using Modules.Records.Domain.ProtectionOrders;
using Xunit;

namespace Modules.Records.Domain.Tests.ProtectionOrders;

/// <summary>
/// Roadmap 1.18, D2 to D5: what this agency's records say about an order today, at every boundary. The same table
/// runs through the SQL filters in <c>ProtectionOrderStatusFilterTests</c> (integration tests).
/// </summary>
public sealed class ProtectionOrderStatusRulesTests
{
    private static readonly DateOnly Today = new(2026, 11, 26);

    public static TheoryData<string, DateOnly, ProtectionOrderExpiryKind, DateOnly?, DateOnly?, bool, ProtectionOrderStatus> Cases() =>
        ProtectionOrderStatusCases.All(Today);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Each_case_has_the_status_its_dates_give(
        string name, DateOnly effectiveOn, ProtectionOrderExpiryKind kind, DateOnly? expiresOn, DateOnly? terminatedOn,
        bool movable, ProtectionOrderStatus expected)
    {
        var facts = new ProtectionOrderStatusFacts(effectiveOn, kind, expiresOn, terminatedOn, movable);
        Assert.True(expected == ProtectionOrderStatusRules.Evaluate(facts, Today), name);
    }

    [Fact]
    public void An_order_without_a_stated_expiry_is_never_plainly_in_effect()
    {
        var facts = new ProtectionOrderStatusFacts(Today.AddYears(-5), ProtectionOrderExpiryKind.NotStated, null, null, false);

        var status = ProtectionOrderStatusRules.Evaluate(facts, Today);

        Assert.Equal(ProtectionOrderStatus.ExpiryNotRecorded, status);
        Assert.True(ProtectionOrderStatusRules.IsInForce(status));
    }

    [Theory]
    [InlineData(0, 3, false)]   // the window switched off
    [InlineData(1, 1, true)]    // tomorrow is within one day
    [InlineData(1, 2, false)]
    [InlineData(14, 14, true)]
    [InlineData(14, 15, false)]
    public void Expiring_soon_follows_the_window(int window, int daysToExpiry, bool soon)
    {
        var facts = new ProtectionOrderStatusFacts(Today.AddDays(-10), ProtectionOrderExpiryKind.Date, Today.AddDays(daysToExpiry), null, false);
        Assert.Equal(soon, ProtectionOrderStatusRules.IsExpiringSoon(facts, Today, window));
    }

    [Fact]
    public void An_order_expiring_today_is_not_also_expiring_soon_but_is_in_force()
    {
        var facts = new ProtectionOrderStatusFacts(Today.AddDays(-10), ProtectionOrderExpiryKind.Date, Today, null, false);

        Assert.Equal(ProtectionOrderStatus.ExpiresToday, ProtectionOrderStatusRules.Evaluate(facts, Today));
        Assert.False(ProtectionOrderStatusRules.IsExpiringSoon(facts, Today, 14));
        Assert.True(ProtectionOrderStatusRules.IsInForce(ProtectionOrderStatus.ExpiresToday));
    }

    [Theory]
    [InlineData(ProtectionOrderStatus.InEffect, true)]
    [InlineData(ProtectionOrderStatus.ExpiresToday, true)]
    [InlineData(ProtectionOrderStatus.ExpiryNotRecorded, true)]
    [InlineData(ProtectionOrderStatus.PastStatedExpiry, true)]
    [InlineData(ProtectionOrderStatus.Expired, false)]
    [InlineData(ProtectionOrderStatus.NotYetInEffect, false)]
    [InlineData(ProtectionOrderStatus.Terminated, false)]
    public void In_force_is_in_effect_or_possibly_in_effect(ProtectionOrderStatus status, bool inForce) =>
        Assert.Equal(inForce, ProtectionOrderStatusRules.IsInForce(status));
}

/// <summary>The table of status cases shared by the domain rule and the SQL filters (D2).</summary>
public static class ProtectionOrderStatusCases
{
    public static TheoryData<string, DateOnly, ProtectionOrderExpiryKind, DateOnly?, DateOnly?, bool, ProtectionOrderStatus> All(DateOnly today)
    {
        var date = ProtectionOrderExpiryKind.Date;
        return new()
        {
            { "expires tomorrow", today.AddDays(-30), date, today.AddDays(1), null, false, ProtectionOrderStatus.InEffect },
            { "expires today", today.AddDays(-30), date, today, null, false, ProtectionOrderStatus.ExpiresToday },
            { "expired yesterday", today.AddDays(-30), date, today.AddDays(-1), null, false, ProtectionOrderStatus.Expired },
            { "past its stated expiry, movable type", today.AddDays(-30), date, today.AddDays(-1), null, true, ProtectionOrderStatus.PastStatedExpiry },
            { "movable type still in effect", today.AddDays(-30), date, today.AddDays(5), null, true, ProtectionOrderStatus.InEffect },
            { "takes effect tomorrow", today.AddDays(1), date, today.AddDays(60), null, false, ProtectionOrderStatus.NotYetInEffect },
            { "takes effect today", today, date, today.AddDays(60), null, false, ProtectionOrderStatus.InEffect },
            { "non-expiring", today.AddYears(-3), ProtectionOrderExpiryKind.NonExpiring, null, null, false, ProtectionOrderStatus.InEffect },
            { "non-expiring, not yet effective", today.AddDays(2), ProtectionOrderExpiryKind.NonExpiring, null, null, false, ProtectionOrderStatus.NotYetInEffect },
            { "no expiry stated", today.AddDays(-30), ProtectionOrderExpiryKind.NotStated, null, null, false, ProtectionOrderStatus.ExpiryNotRecorded },
            { "no expiry stated, not yet effective", today.AddDays(3), ProtectionOrderExpiryKind.NotStated, null, null, false, ProtectionOrderStatus.NotYetInEffect },
            { "terminated today", today.AddDays(-30), date, today.AddDays(30), today, false, ProtectionOrderStatus.Terminated },
            { "termination dated tomorrow", today.AddDays(-30), date, today.AddDays(30), today.AddDays(1), false, ProtectionOrderStatus.InEffect },
            { "terminated, and also past expiry", today.AddDays(-30), date, today.AddDays(-2), today.AddDays(-5), false, ProtectionOrderStatus.Terminated },
        };
    }
}
