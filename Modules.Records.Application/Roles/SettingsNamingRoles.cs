using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Reports;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The settings that give something to the roles they name, a record lock taken over or a public output prepared (roadmap 1.3R, R5 and
/// R16): a role one of them names is not retired. <see cref="ConfigurationKeys.RoleOrder"/> names roles too and gives nothing.
/// </summary>
internal static class SettingsNamingRoles
{
    /// <summary>The keys of those that name <paramref name="role"/> by their effective value, the region's and the default included.</summary>
    public static IReadOnlyList<string> ThatName(string role, AgencySettings settings)
    {
        var named = new List<string>();
        if (LockTakeoverRoles.Of(settings).Contains(role))
            named.Add(ConfigurationKeys.LockTakeoverRoles);
        if (PublicOutputPreparerRoles.Parse(settings.Effective(ConfigurationKeys.PublicOutputPreparerRoles)).Contains(role))
            named.Add(ConfigurationKeys.PublicOutputPreparerRoles);
        return named;
    }
}
