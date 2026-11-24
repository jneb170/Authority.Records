using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations;

/// <summary>
/// The agency's state (<see cref="ConfigurationKeys.AgencyState"/>) and the state-dependent settings
/// resolved against it: the setting when the agency set a valid one, otherwise the state's default.
/// </summary>
public sealed record AgencyStateSettings(StateProfile State, int AdultCriminalAge, string? DisclosureLaw)
{
    public static AgencyStateSettings From(string? state, string? adultAge, string? disclosureLaw)
    {
        var profile = StateProfile.FromConfigValue(state);
        return new AgencyStateSettings(profile, profile.AdultCriminalAge(adultAge), profile.DisclosureLaw(disclosureLaw));
    }

    /// <summary>The authority line printed under the prosecutor-filing statement, or null.</summary>
    public string? FilingStatementAuthority => State.FilingStatementAuthority(DisclosureLaw);

    /// <summary>Reads the agency's state settings in one query.</summary>
    public static async Task<AgencyStateSettings> GetAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        string[] keys = [ConfigurationKeys.AgencyState, ConfigurationKeys.AdultCriminalAge, ConfigurationKeys.CaseFilingDisclosureLaw];
        var values = await db.AgencyConfigurations.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && keys.Contains(c.Key))
            .Select(c => new { c.Key, c.Value })
            .ToListAsync(cancellationToken);
        string? Value(string key) => values.FirstOrDefault(v => v.Key == key)?.Value;

        return From(Value(ConfigurationKeys.AgencyState), Value(ConfigurationKeys.AdultCriminalAge), Value(ConfigurationKeys.CaseFilingDisclosureLaw));
    }
}
