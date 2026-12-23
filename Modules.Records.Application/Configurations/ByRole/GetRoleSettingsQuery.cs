using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.ByRole;

/// <summary>
/// The agency's role order and what it gave each role of the settings a role may hold (roadmap 3.11, D20 to D22): what the
/// people of the role get, and whether they may choose their own. It names no person.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record GetRoleSettingsQuery : IRequest<RoleSettingsDto>;

/// <param name="Order">Every role of the agency, highest-ranked first, the retired ones included where they keep their place.</param>
/// <param name="OrderIsOwn">Whether the agency chose the order; false for the standard one.</param>
/// <param name="Settings">The settings an agency may set by role.</param>
public sealed record RoleSettingsDto(IReadOnlyList<RoleRankDto> Order, bool OrderIsOwn, IReadOnlyList<SettingByRoleDto> Settings);

/// <param name="Role">The role's key.</param>
/// <param name="Name">What people read for it.</param>
/// <param name="IsRetired">Retired: nobody gets its settings, and it keeps its place for when it is reinstated.</param>
public sealed record RoleRankDto(string Role, string Name, bool IsRetired);

/// <param name="AgencyValue">What the agency's people have where their role has no value: the agency's, its region's or the product's.</param>
/// <param name="AgencySource">The layer it came from.</param>
/// <param name="AgencyOwnValue">What the agency itself has set for everyone, or null when nothing.</param>
/// <param name="AgencyLocked">Whether the agency's own value is locked, which stops its roles' values and its people's own.</param>
/// <param name="MayLock">Whether a role's value may be locked against the people's own.</param>
/// <param name="Roles">Every role of the agency, in the order of <see cref="RoleSettingsDto.Order"/>.</param>
public sealed record SettingByRoleDto(
    string Key, string Title, string Description, IReadOnlyList<SettingChoice> Choices, string? AgencyValue, SettingSource AgencySource,
    string? AgencyOwnValue, bool AgencyLocked, bool MayLock, IReadOnlyList<RoleSettingDto> Roles);

/// <param name="Role">The role's key.</param>
/// <param name="OwnValue">What the agency gave the role, in use or not; null when nothing.</param>
/// <param name="Locked">Whether it is locked against the people's own.</param>
/// <param name="Value">What somebody has who holds this role and no other, with nothing of their own.</param>
/// <param name="Source">The layer that came from.</param>
/// <param name="LockedAbove">The layer above the role whose lock stops a value of its own, or null when it may have one.</param>
/// <param name="CanOpen">
/// False where <paramref name="OwnValue"/> names a screen the role alone does not open: it is passed over for anyone whose other
/// roles do not open it.
/// </param>
public sealed record RoleSettingDto(
    string Role, string? OwnValue, bool Locked, string? Value, SettingSource Source, SettingSource? LockedAbove, bool CanOpen);

public sealed class GetRoleSettingsHandler(IApplicationDbContext db, ITenantProvider tenant, IAgencyRolePermissions permissions)
    : IRequestHandler<GetRoleSettingsQuery, RoleSettingsDto>
{
    public async Task<RoleSettingsDto> Handle(GetRoleSettingsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = AgencyRoleWriter.ActiveAgency(tenant);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (standard, retired) = await StandardOrderAsync(db, permissions, agencyId, cancellationToken);
        var order = RoleOrder.Rank(MySettings.OrderOf(settings), standard);
        var rows = (await MySettings.RoleRows(db, agencyId).ToListAsync(cancellationToken)).ToLookup(r => r.RoleName, StringComparer.Ordinal);
        var all = MySettings.Over(settings);

        return new RoleSettingsDto(
            [.. order.Select(r => new RoleRankDto(r, permissions.NameOf(agencyId, r), retired.Contains(r)))],
            all.InUse(Domain.Common.ConfigurationKeys.RoleOrder).Source == SettingSource.Agency,
            [
                .. SettingsCatalog.All.Where(SettingLayerRules.HeldByRole).Select(d =>
                {
                    var above = all.InUse(d);
                    var own = settings.Row(d);
                    return new SettingByRoleDto(
                        d.Key, d.Title, d.Description, d.AllowedValues, above.Value, above.Source,
                        own?.Value, own?.Locked == true, SettingLayerRules.RoleMayLock(d),
                        [.. order.Select(r => Describe(d, r))]);
                }),
            ]);

        RoleSettingDto Describe(SettingDefinition definition, string role)
        {
            var own = rows[role].FirstOrDefault(s => s.Key == definition.Key);
            var holds = RoleSettingChange.Holds(permissions, agencyId, role);
            var theirs = MySettings.OverRole(settings, rows[role].Select(s => new RoleSetting(s.Key, s.Value, s.Locked)), holds);
            var inUse = theirs.InUse(definition);
            return new RoleSettingDto(
                role, own?.Value, own?.Locked == true, inUse.Value, inUse.Source,
                theirs.LockedBy(definition) is { } by && by != SettingSource.Role ? by : null,
                own is null || definition.CanOpen(own.Value, holds));
        }
    }

    /// <summary>
    /// The order of the agency's roles where it ranks none: the default roles as the code lists them, then the agency's own as they
    /// were made. A retired role is in it where it ranks once it is reinstated, so that saving the order as it is shown moves nobody.
    /// </summary>
    internal static async Task<(IReadOnlyList<string> Order, IReadOnlyList<string> Retired)> StandardOrderAsync(
        IApplicationDbContext db, IAgencyRolePermissions permissions, Guid agencyId, CancellationToken cancellationToken)
    {
        var active = permissions.ActiveRoles(agencyId);
        var stored = await db.AgencyRoles.AsNoTracking().Where(r => r.AgencyId == agencyId).OrderBy(r => r.CreatedAt).ToListAsync(cancellationToken);
        var retired = stored.Where(r => r.IsRetired && AgencyRoleNames.Counts(r)).Select(r => r.RoleName).Except(active).ToList();
        return ([.. RoleNames.Agency.Concat(stored.Select(r => r.RoleName)).Where(r => active.Contains(r) || retired.Contains(r)).Union(active)], retired);
    }
}
