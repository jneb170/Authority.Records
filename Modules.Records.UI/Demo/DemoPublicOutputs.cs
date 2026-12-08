using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Demo;

/// <summary>
/// The media blotter and public statistics on the demo (roadmap 1.21 PR 10, <c>Documents/specs/1.21-reports.md</c>, D37 to
/// D40), so a visitor can prepare one and another visitor issue it, as an agency would set it up:
/// <list type="bullet">
/// <item>the demo agency's Supervisor role, which visitors hold, given <c>reports.public</c> (restricted access, so no role
/// but Command holds it by default) and <c>restricted.juvenile</c> and <c>restricted.sensitive</c> agency-wide rather than
/// for the supervisor's unit (roadmap 1.3 PR 6): a preparer reads every juvenile and sensitive record of the day to leave it
/// out (D37), so preparing and issuing need them at agency scope;</item>
/// <item>the agency's <c>PublicOutputPreparerRoles</c> naming Supervisor beside Command.</item>
/// </list>
/// The agency's default separation (<c>PublicOutputIssueSeparation</c> = <c>AnotherUser</c>) is kept: whoever prepared an
/// output, or decided one of its held rows, does not issue it, so a second visitor does.
/// Runs until the agency has its preparer roles stored; after that, nothing is touched again (an administrator's later
/// change to the role or the setting stays). Both are written to their rows directly, as <see cref="DemoRelease"/> gives the
/// Supervisor its release permissions, because the demo admin does not hold <c>reports.public</c> and so may change neither
/// (D27); the rows' changes are audited all the same.
/// </summary>
internal static class DemoPublicOutputs
{
    /// <summary>The roles that prepare on the demo: the default's Command, and the visitors' Supervisor.</summary>
    internal static readonly string PreparerRoles = PublicOutputPreparerRoles.Canonical($"{RoleNames.Command}, {RoleNames.Supervisor}");

    /// <summary>The permissions the demo agency's Supervisor role holds agency-wide, so a visitor prepares and issues.</summary>
    internal static readonly string[] SupervisorAgencyWide =
        [Permissions.ReportsPublic, Permissions.RestrictedJuvenile, Permissions.RestrictedSensitive];

    public static async Task EnsureSafelyAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId, ILogger logger)
    {
        try
        {
            if (await db.AgencyConfigurations.IgnoreQueryFilters()
                    .AnyAsync(c => c.AgencyId == agencyId && c.Key == ConfigurationKeys.PublicOutputPreparerRoles))
                return;
            await GrantSupervisorAsync(sp, db, jurisdictionId, agencyId);
            db.AgencyConfigurations.Add(new AgencyConfiguration(jurisdictionId, agencyId, ConfigurationKeys.PublicOutputPreparerRoles, PreparerRoles));
            await db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Demo dataset: could not let visitors prepare and issue the media blotter and public statistics.");
        }
    }

    /// <summary>
    /// Gives the demo agency's Supervisor role <see cref="SupervisorAgencyWide"/> at agency scope, keeping every other grant as
    /// stored (a scope narrower than agency stays narrow).
    /// </summary>
    private static async Task GrantSupervisorAsync(IServiceProvider sp, AppDbContext db, Guid jurisdictionId, Guid agencyId)
    {
        var defaults = RoleGrants.StoredDefaults(RoleNames.Supervisor).ToArray();
        var row = await db.AgencyRoles.FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == RoleNames.Supervisor);
        var fallback = row is null ? defaults : RoleGrants.StoredFallback(row).ToArray();
        var current = row?.EffectiveGrants(fallback) ?? defaults.ToHashSet(StringComparer.Ordinal);
        var wanted = current.Where(g => !SupervisorAgencyWide.Contains(AgencyRole.PermissionOf(g)))
            .Concat(SupervisorAgencyWide.Select(p => PermissionScopes.Grant(p, PermissionScope.Agency)))
            .ToHashSet(StringComparer.Ordinal);
        if (wanted.SetEquals(current))
            return;
        if (row is null)
        {
            row = AgencyRole.Create(jurisdictionId, agencyId, RoleNames.Supervisor);
            db.AgencyRoles.Add(row);
        }
        row.SetPermissions([.. wanted], defaults, fallback);
        await db.SaveChangesAsync();
        sp.GetRequiredService<IAgencyRolePermissions>().Invalidate(agencyId);
    }
}
