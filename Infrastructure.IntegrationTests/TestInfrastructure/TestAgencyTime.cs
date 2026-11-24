using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.TestInfrastructure;

/// <summary>
/// Arrest and citation times are agency wall-clock time, and the "not in the future" rules compare
/// them with the agency's clock (#134). Test agencies have no <c>TimeZoneId</c> set, so they use the
/// default zone (Central); <see cref="DateTime.UtcNow"/> is hours ahead of it.
/// </summary>
internal static class TestAgencyTime
{
    /// <summary>Now, as wall-clock time in the default agency zone.</summary>
    public static DateTime Now => AgencyTimeZone.ToAgencyTime(DateTime.UtcNow, AgencyTimeZone.FromConfigValue(null));
}
