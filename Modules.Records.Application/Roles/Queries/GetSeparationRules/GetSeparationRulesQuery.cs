using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Roles.Queries.GetSeparationRules;

/// <summary>
/// The agency's separation-of-duties rules (roadmap 1.3 PR 7c, D27; <c>GET /api/v1/separation-rules</c>): the catalogue's
/// rules (<see cref="SeparationRules.Named"/>) with the mode each has in the agency, then the agency's own pairs of
/// permissions. For each rule that keeps permissions apart and is not off, the roles that hold both sides and how many of the
/// agency's active users do, or will by a role assigned from a later day (roadmap 1.3R PR 5b); <c>GetSeparationRuleUsersQuery</c> lists those users a page at a time. Names no user, so no user
/// is named in the audit row.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record GetSeparationRulesQuery : IRequest<SeparationRulesDto>;

/// <summary>The agency's rules: the catalogue's in its order, then the agency's pairs by their permissions.</summary>
public sealed record SeparationRulesDto(IReadOnlyList<SeparationRuleDto> Rules);

/// <summary>
/// One rule. <see cref="Kind"/> is <c>fixed</c> (always applies), <c>on-off</c> (a setting holds it: <see cref="SettingKey"/>),
/// <c>mode</c> (Off, Warn or Enforce) or <c>agency-pair</c> (the agency's own; <see cref="Id"/> is the pair's id, which
/// <c>DELETE /permission-conflicts/{id}</c> removes). <see cref="SideA"/> and <see cref="SideB"/> are the permissions it keeps
/// apart (empty for a rule that does not); <see cref="RolesInConflict"/> and <see cref="UsersInConflict"/> are empty and 0 for
/// those and for a rule that is off.
/// </summary>
public sealed record SeparationRuleDto(
    string Id,
    string Kind,
    string Title,
    string Description,
    string Mode,
    string DefaultMode,
    IReadOnlyList<string> Modes,
    string? SettingKey,
    IReadOnlyList<string> SideA,
    IReadOnlyList<string> SideB,
    IReadOnlyList<SeparationRoleConflictDto> RolesInConflict,
    int UsersInConflict);

/// <summary>A role that holds both sides of a rule, with the permissions of each side it holds.</summary>
public sealed record SeparationRoleConflictDto(string Role, string DisplayName, IReadOnlyList<string> SideA, IReadOnlyList<string> SideB);

public sealed class GetSeparationRulesHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    ISeparationOfDuties separation,
    IAgencyRolePermissions roles,
    IUserDirectory users,
    IUserOrganization organization) : IRequestHandler<GetSeparationRulesQuery, SeparationRulesDto>
{
    public async Task<SeparationRulesDto> Handle(GetSeparationRulesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var agency = await separation.ReadAsync(agencyId, cancellationToken);
        var agencyUsers = await SeparationConflictReading.UsersAsync(users, tenant, cancellationToken);
        var today = organization.TodayIn(agencyId);

        var rules = new List<SeparationRuleDto>();
        foreach (var rule in SeparationRules.Named)
        {
            if (rule.Kind != SeparationRuleKind.Mode)
            {
                rules.Add(new SeparationRuleDto(rule.Id, KindName(rule.Kind), rule.Title, rule.Description,
                    SeparationRules.ModeOf(rule, settings), rule.DefaultMode, rule.Modes, rule.SettingKey, [], [], [], 0));
                continue;
            }
            var conflict = agency.Rules.First(r => r.Id == rule.Id);
            rules.Add(Conflicts(conflict, KindName(rule.Kind), rule.Description, rule.DefaultMode, rule.Modes, rule.SettingKey));
        }
        foreach (var pair in agency.Rules.Where(r => r.ConflictId is not null))
            rules.Add(Conflicts(pair, KindName(SeparationRuleKind.AgencyPair),
                $"Whoever holds {pair.SideA.Single()} and {pair.SideB.Single()} together is in conflict. Warn lists them; "
                + "Enforce refuses a role or user save that adds to a conflict.",
                SeparationModes.Default, SeparationModes.All, null));
        return new SeparationRulesDto(rules);

        SeparationRuleDto Conflicts(
            ConflictRule rule, string kind, string description, string defaultMode, IReadOnlyList<string> modes, string? settingKey)
        {
            var listed = rule.Mode != SeparationModes.Off;
            return new SeparationRuleDto(rule.Id, kind, rule.Title, description, rule.Mode, defaultMode, modes, settingKey,
                rule.SideA.Order(StringComparer.Ordinal).ToList(), rule.SideB.Order(StringComparer.Ordinal).ToList(),
                listed ? SeparationConflictReading.Roles(rule, agencyId, roles) : [],
                listed ? SeparationConflictReading.Users(rule, agencyId, roles, agencyUsers, today).Count : 0);
        }
    }

    /// <summary>The name a kind has in the API.</summary>
    public static string KindName(SeparationRuleKind kind) => kind switch
    {
        SeparationRuleKind.Fixed => "fixed",
        SeparationRuleKind.OnOff => "on-off",
        SeparationRuleKind.Mode => "mode",
        _ => "agency-pair",
    };
}

/// <summary>
/// Who is in conflict under a rule that keeps permissions apart (roadmap 1.3 PR 7c): the reads of
/// <see cref="GetSeparationRulesQuery"/> and <c>GetSeparationRuleUsersQuery</c>, with what roles hold as the checks of
/// <see cref="ISeparationOfDuties"/> read it (as stored, by role). Users are the agency's active users as
/// <see cref="IUserDirectory"/> lists them, of the agency's jurisdiction: an inactive account holds nothing until it is
/// reactivated, which is held to the rules.
/// </summary>
internal static class SeparationConflictReading
{
    public static async Task<IReadOnlyList<AgencyUserDto>> UsersAsync(IUserDirectory users, ITenantProvider tenant, CancellationToken cancellationToken)
        => (await AgencyUsers.ListAsync(users, tenant, cancellationToken)).Where(u => u.IsActive).ToList();

    /// <summary>
    /// The agency's active roles that hold both sides of <paramref name="rule"/>, in <see cref="IAgencyRolePermissions.ActiveRoles"/>
    /// order (custom ones included, by the names the agency gave them, 1.3R PR 3a).
    /// </summary>
    public static IReadOnlyList<SeparationRoleConflictDto> Roles(ConflictRule rule, Guid agencyId, IAgencyRolePermissions roles) =>
        roles.ActiveRoles(agencyId)
            .Select(role => (Role: role, Conflict: rule.ConflictIn(roles.For(agencyId, role))))
            .Where(x => x.Conflict is not null)
            .Select(x => new SeparationRoleConflictDto(x.Role, roles.NameOf(agencyId, x.Role), x.Conflict!.Value.A, x.Conflict.Value.B))
            .ToList();

    /// <summary>
    /// The users of <paramref name="agencyUsers"/> whose roles hold both sides of <paramref name="rule"/> on a day, <paramref name="today"/>
    /// or later, each as on the first such day: that day, their roles and what those hold of each side.
    /// </summary>
    public static IReadOnlyList<SeparationUserConflict> Users(
        ConflictRule rule, Guid agencyId, IAgencyRolePermissions roles, IReadOnlyList<AgencyUserDto> agencyUsers, DateOnly today)
    {
        var found = new List<SeparationUserConflict>();
        foreach (var user in agencyUsers)
        {
            // What somebody holds grows only on a day a role of theirs starts, so a conflict begins today or on one of those.
            var days = user.HeldFromToday.Where(h => h.StartsAfter(today)).Select(h => h.StartsOn!.Value).Append(today).Distinct().Order();
            foreach (var day in days)
            {
                var held = user.HeldFromToday.Where(h => h.Covers(day)).Select(h => h.Role).Distinct(StringComparer.Ordinal).ToList();
                var permissions = held.Where(r => r != RoleNames.Super).SelectMany(r => roles.For(agencyId, r)).ToHashSet(StringComparer.Ordinal);
                if (rule.ConflictIn(permissions) is not { } conflict)
                    continue;
                found.Add(new SeparationUserConflict(user, day, held, conflict.A, conflict.B));
                break;
            }
        }
        return found;
    }
}

/// <summary>Somebody in conflict under a rule from <paramref name="From"/> on, today or a later day, with their roles of that day and what they hold of each side.</summary>
internal sealed record SeparationUserConflict(AgencyUserDto User, DateOnly From, IReadOnlyList<string> Roles, IReadOnlyList<string> A, IReadOnlyList<string> B);
