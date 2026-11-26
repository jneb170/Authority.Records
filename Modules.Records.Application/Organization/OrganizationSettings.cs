using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Organization;

/// <summary>The agency's organisation settings (roadmap 1.3), read through the settings catalog.</summary>
public static class OrganizationSettings
{
    /// <summary>
    /// What unit and division scope cover in the agency: <see cref="OrganizationScopes.AgencyWide"/> (the default) or
    /// <see cref="OrganizationScopes.Units"/>. Scopes (1.3 PR 5) read it.
    /// </summary>
    public static async Task<string> GetScopeAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
        => (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).Effective(ConfigurationKeys.OrganizationScope)
           ?? OrganizationScopes.AgencyWide;
}
