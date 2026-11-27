using Modules.Records.Domain.ProtectionOrders;
using Xunit;

namespace Modules.Records.Domain.Tests.ProtectionOrders;

/// <summary>
/// The table of status cases shared by the domain rule and the SQL filters (D2). <c>Infrastructure.IntegrationTests</c>
/// compiles this file in by a link, so the two cannot drift apart.
/// </summary>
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
