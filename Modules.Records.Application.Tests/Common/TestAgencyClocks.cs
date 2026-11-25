using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Tests.Common;

/// <summary>Agency wall clocks for validator tests.</summary>
internal static class TestAgencyClocks
{
    /// <summary>An agency on UTC at the real current time, so a test can use <see cref="DateTime.UtcNow"/> as "now".</summary>
    public static IAgencyWallClock Utc() => new AgencyWallClock(new FixedZone(TimeZoneInfo.Utc), new AgencyTenant(Guid.NewGuid()));

    /// <summary>A Central-time agency (America/Chicago) at a fixed UTC instant.</summary>
    public static IAgencyWallClock Central(DateTime utcNow) => new AgencyWallClock(
        new FixedZone(TimeZoneInfo.FindSystemTimeZoneById("America/Chicago")),
        new AgencyTenant(Guid.NewGuid()),
        new FixedTimeProvider(utcNow));

    /// <summary>An agency in <paramref name="zoneId"/> at a fixed UTC instant.</summary>
    public static IAgencyWallClock InZone(string zoneId, DateTime utcNow) => new AgencyWallClock(
        new FixedZone(TimeZoneInfo.FindSystemTimeZoneById(zoneId)),
        new AgencyTenant(Guid.NewGuid()),
        new FixedTimeProvider(utcNow));

    /// <summary>An agency in <paramref name="zoneId"/> at a fixed UTC instant, with a time-entry policy (#134).</summary>
    public static IAgencyWallClock InZone(string zoneId, DateTime utcNow, LocalTimeEntryPolicy policy) => new AgencyWallClock(
        new FixedZone(TimeZoneInfo.FindSystemTimeZoneById(zoneId)),
        new AgencyTenant(Guid.NewGuid()),
        new FixedTimeProvider(utcNow),
        new FixedPolicy(policy));

    private sealed class FixedPolicy(LocalTimeEntryPolicy policy) : ILocalTimeEntryPolicyProvider
    {
        public LocalTimeEntryPolicy GetPolicy(Guid agencyId) => policy;
    }

    private sealed class FixedZone(TimeZoneInfo zone) : IAgencyTimeZoneProvider
    {
        public TimeZoneInfo GetTimeZone(Guid agencyId) => zone;
    }

    private sealed class AgencyTenant(Guid agencyId) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => agencyId;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
    }
}
