using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Application.ProtectionOrders;

/// <summary>Reads the protection order setting (roadmap 1.18, D15).</summary>
public static class ProtectionOrderSettings
{
    /// <summary>The expiring-soon window: a stored whole number from 0 to 90, otherwise the default.</summary>
    public static int ExpiringSoonDays(string? stored) =>
        int.TryParse(stored?.Trim(), out var days) && days is >= 0 and <= ProtectionOrderStatusRules.MaxExpiringSoonDays
            ? days
            : ConfigurationKeys.DefaultProtectionOrderExpiringSoonDays;
}

/// <summary>
/// What a protection order request needs to know about the caller's agency, read in one query: its state (for the
/// type rules and the state gate), its calendar (for "today") and the expiring-soon window.
/// </summary>
internal sealed record ProtectionOrderAgency(StateProfile State, TimeZoneInfo TimeZone, int ExpiringSoonDays, int AdultCriminalAge)
{
    /// <summary>Today in the agency's calendar: the date every order's status is worked out on (D4).</summary>
    public DateOnly Today(DateTime nowUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), TimeZone));

    public static async Task<ProtectionOrderAgency> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new ProtectionOrderAgency(
            settings.State,
            AgencyTimeZone.FromConfigValue(settings.StoredValue(ConfigurationKeys.TimeZoneId)),
            ProtectionOrderSettings.ExpiringSoonDays(settings.StoredValue(ConfigurationKeys.ProtectionOrderExpiringSoonDays)),
            settings.State.AdultCriminalAge(settings.StoredValue(ConfigurationKeys.AdultCriminalAge)));
    }

    /// <summary>The type's state rule (D7): null for any value the agency's state has no rule for.</summary>
    public ProtectionOrderTypeRule? RuleFor(string? typeValue) => State.ProtectionOrderTypeRule(typeValue);
}
