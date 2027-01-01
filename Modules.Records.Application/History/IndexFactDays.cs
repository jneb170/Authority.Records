using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.History;

/// <summary>The agencies' own days (roadmap 1.29, D6): never UTC's, which is the day after for hours of every evening.</summary>
public sealed class IndexFactDays
{
    private readonly AgencySettingsByAgency _settings;
    private readonly HashSet<Guid> _read;

    private IndexFactDays(AgencySettingsByAgency settings, HashSet<Guid> read) => (_settings, _read) = (settings, read);

    /// <summary>With no agency read: every day is one in the time zone an agency has until it says another.</summary>
    internal static readonly IndexFactDays OfNobody = new(null!, []);

    public static async Task<IndexFactDays> ReadAsync(IApplicationDbContext db, IEnumerable<Guid?> agencies, CancellationToken cancellationToken)
    {
        var read = agencies.OfType<Guid>().Where(id => id != Guid.Empty).ToHashSet();
        return new IndexFactDays(
            await AgencySettings.ReadAgenciesAsync(db, read, [ConfigurationKeys.TimeZoneId], anyJurisdiction: true, cancellationToken), read);
    }

    /// <summary>The day it was for the agency at that moment; for one that was not read, or for nobody's, in the time zone an agency has until it says another.</summary>
    public DateOnly Of(Guid jurisdictionId, Guid? agencyId, DateTime utc) =>
        DateOnly.FromDateTime(AgencyTimeZone.ToAgencyTime(utc, ZoneOf(jurisdictionId, agencyId)));

    /// <summary>The moment the agency's day is over: what happened on it was before this.</summary>
    public DateTime EndOf(Guid jurisdictionId, Guid? agencyId, DateOnly day) =>
        day == DateOnly.MaxValue ? DateTime.MaxValue : AgencyTimeZone.DayStartUtc(day.AddDays(1), ZoneOf(jurisdictionId, agencyId));

    private TimeZoneInfo ZoneOf(Guid jurisdictionId, Guid? agencyId) => AgencyTimeZone.FromConfigValue(
        agencyId is { } id && _read.Contains(id) ? _settings.For(jurisdictionId, id).Effective(ConfigurationKeys.TimeZoneId) : null);
}
