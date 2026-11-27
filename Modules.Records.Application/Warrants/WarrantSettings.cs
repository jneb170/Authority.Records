using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Warrants;

/// <summary>Reads the warrant settings (roadmap 1.16, D22): a stored value inside its range, otherwise the default.</summary>
public static class WarrantSettings
{
    public static int FirstValidationDays(string? stored) =>
        int.TryParse(stored?.Trim(), out var days) && days is >= WarrantValidationLimits.MinFirstDays and <= WarrantValidationLimits.MaxFirstDays
            ? days
            : ConfigurationKeys.DefaultWarrantFirstValidationDays;

    public static int ValidationMonths(string? stored) =>
        int.TryParse(stored?.Trim(), out var months) && months is >= WarrantValidationLimits.MinMonths and <= WarrantValidationLimits.MaxMonths
            ? months
            : ConfigurationKeys.DefaultWarrantValidationMonths;

    /// <summary>The sealed-warrant notice mode (D21): <c>Hidden</c> only when stored exactly so, otherwise the restricted notice.</summary>
    public static string SealedNotice(string? stored) =>
        stored?.Trim() == SealedWarrantNoticeModes.Hidden ? SealedWarrantNoticeModes.Hidden : SealedWarrantNoticeModes.RestrictedNotice;
}

/// <summary>
/// What a warrant request needs to know about the agency, read in one query: its state (for the type gate), its
/// calendar (for "today"), the validation cycle, the sealed-warrant notice and the adult criminal age.
/// </summary>
internal sealed record WarrantAgency(
    StateProfile State,
    TimeZoneInfo TimeZone,
    int FirstValidationDays,
    int ValidationMonths,
    string SealedNotice,
    int AdultCriminalAge)
{
    /// <summary>Today in the agency's calendar (D7).</summary>
    public DateOnly Today(DateTime nowUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc), TimeZone));

    public bool ShowsRestrictedNotice => SealedNotice == SealedWarrantNoticeModes.RestrictedNotice;

    public static async Task<WarrantAgency> ReadAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        return new WarrantAgency(
            settings.State,
            AgencyTimeZone.FromConfigValue(settings.StoredValue(ConfigurationKeys.TimeZoneId)),
            // Through the catalog (roadmap 1.26), so the readers and the settings page can never drift apart.
            WarrantSettings.FirstValidationDays(settings.Effective(ConfigurationKeys.WarrantFirstValidationDays)),
            WarrantSettings.ValidationMonths(settings.Effective(ConfigurationKeys.WarrantValidationMonths)),
            WarrantSettings.SealedNotice(settings.Effective(ConfigurationKeys.SealedWarrantNotice)),
            settings.State.AdultCriminalAge(settings.StoredValue(ConfigurationKeys.AdultCriminalAge)));
    }
}
