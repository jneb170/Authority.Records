using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;

namespace Modules.Records.Application.Roles;

/// <summary>
/// The separation rules that keep permissions apart, read and checked (roadmap 1.3 PR 7c, <see cref="ISeparationOfDuties"/>):
/// the <see cref="SeparationRules.UserAdminRestricted"/> mode from the agency's settings, its own pairs from
/// <c>PermissionConflicts</c>, what each role holds from <see cref="IAgencyRolePermissions"/>, and the accounts from
/// <see cref="IUserRoleStore"/>. Somebody's roles are compared on every day from today on (roadmap 1.3R, R13): two sides of a rule
/// that meet next month, in a role assigned from then, are refused now. Transient, on its own context, as every handler's.
/// </summary>
public sealed class SeparationOfDuties : ISeparationOfDuties
{
    private readonly IAgencyRolePermissions roles;
    private readonly IUserRoleStore store;
    private readonly IUserOrganization organization;
    private readonly Func<Guid, CancellationToken, Task<AgencySeparation>> read;

    public SeparationOfDuties(IApplicationDbContext db, IAgencyRolePermissions roles, IUserRoleStore store, IUserOrganization organization)
        : this(roles, store, organization, (agencyId, ct) => ReadFromAsync(db, agencyId, ct))
    {
    }

    /// <summary>The checks over rules read by <paramref name="read"/>: for tests, which set each agency's rules.</summary>
    internal SeparationOfDuties(
        IAgencyRolePermissions roles, IUserRoleStore store, IUserOrganization organization,
        Func<Guid, CancellationToken, Task<AgencySeparation>> read)
    {
        this.organization = organization;
        this.roles = roles;
        this.store = store;
        this.read = read;
    }

    public Task<AgencySeparation> ReadAsync(Guid agencyId, CancellationToken cancellationToken = default) => read(agencyId, cancellationToken);

    /// <summary>The agency's rules as stored: the mode from its settings, its pairs from <c>PermissionConflicts</c>.</summary>
    private static async Task<AgencySeparation> ReadFromAsync(IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var mode = SeparationRules.ModeOf(SeparationRules.Find(SeparationRules.UserAdminRestricted)!, settings);

        // Read by agency (a user's save is checked in every agency they belong to), in the jurisdiction the context works in.
        var pairs = await db.PermissionConflicts.AsNoTracking()
            .Where(c => c.AgencyId == agencyId)
            .OrderBy(c => c.First).ThenBy(c => c.Second)
            .Select(c => new { c.Id, c.First, c.Second, c.Mode })
            .ToListAsync(cancellationToken);

        List<ConflictRule> rules = [SeparationRules.UserAdminRestrictedIn(mode)];
        rules.AddRange(pairs.Select(p => new ConflictRule(
            p.Id.ToString("D"), $"{p.First} and {p.Second}",
            new HashSet<string>([p.First], StringComparer.Ordinal), new HashSet<string>([p.Second], StringComparer.Ordinal),
            p.Mode, p.Id)));
        return new AgencySeparation(agencyId, rules);
    }

    public async Task ThrowIfRoleChangesConflictAsync(
        Guid agencyId, IReadOnlyDictionary<string, RolePermissionChange> changes, CancellationToken cancellationToken = default)
    {
        if (changes.Count == 0)
            return;
        var enforced = (await ReadAsync(agencyId, cancellationToken)).Enforced.ToList();
        if (enforced.Count == 0)
            return;

        foreach (var rule in enforced)
            foreach (var (roleName, change) in changes)
                if (rule.AddsTo(change.Before, change.After))
                    throw new SeparationOfDutiesRefusedException(rule.Id,
                        $"This agency enforces \"{rule.Title}\", so the {roles.NameOf(agencyId, roleName)} role can't hold "
                        + $"{ConflictRule.Describe(rule.ConflictIn(change.After)!.Value)}.");

        // The changed roles' holders, each with every change applied and their other roles as they are: an active account of
        // the agency that holds a changed role today or later.
        var today = organization.TodayIn(agencyId);
        var holders = (await store.GetAgencyAccountsAsync(agencyId, cancellationToken))
            .Where(a => a.IsActive && a.RolesFrom(agencyId, today).Any(changes.ContainsKey))
            .ToList();
        // The changed roles in RoleNames.All order, so the refusal reads the same whatever order they came in.
        var names = RoleNames.All.Where(changes.ContainsKey).Concat(changes.Keys.Where(k => !RoleNames.All.Contains(k)))
            .Select(role => roles.NameOf(agencyId, role)).ToList();
        var changed = names.Count == 1 ? $"the {names[0]} role" : $"one of the {string.Join(", ", names)} roles";
        foreach (var rule in enforced)
        {
            // Once for each holder, on the first day it would be so.
            var conflicts = holders
                .Select(account => account.ChangesIn(agencyId, today, to: null)
                    .Select(day =>
                    {
                        var held = Held(agencyId, account, day, changes, after: true);
                        return rule.AddsTo(Held(agencyId, account, day, changes, after: false), held) ? rule.ConflictIn(held) : null;
                    })
                    .FirstOrDefault(conflict => conflict is not null))
                .OfType<(IReadOnlyList<string> A, IReadOnlyList<string> B)>()
                .ToList();
            if (conflicts.Count > 0)
                throw new SeparationOfDutiesRefusedException(rule.Id,
                    $"This agency enforces \"{rule.Title}\", so this change can't be saved: {Users(conflicts.Count)} who "
                    + $"{(conflicts.Count == 1 ? "holds" : "hold")} {changed} would then hold, with their other roles, "
                    + ConflictRule.Describe((Merged(conflicts.SelectMany(c => c.A)), Merged(conflicts.SelectMany(c => c.B))))
                    + ". Take the other role away from them first, or change the rule.");
        }
    }

    public async Task ThrowIfUserChangeConflictsAsync(UserRoleAccount before, UserRoleAccount after, CancellationToken cancellationToken = default)
    {
        foreach (var agencyId in after.Agencies.Where(a => a != Guid.Empty).Distinct())
        {
            var today = organization.TodayIn(agencyId);
            if (!after.IsActive || after.RolesFrom(agencyId, today).Count == 0)
                continue;
            var enforced = (await ReadAsync(agencyId, cancellationToken)).Enforced.ToList();
            if (enforced.Count == 0)
                continue;

            // Each day on which what they hold there changes, before or after the change: what holds then holds until the next.
            foreach (var day in before.ChangesIn(agencyId, today, to: null).Union(after.ChangesIn(agencyId, today, to: null)).Order())
            {
                var heldBefore = before.IsActive ? Held(agencyId, before, day) : Empty;
                var heldAfter = Held(agencyId, after, day);
                foreach (var rule in enforced)
                    if (rule.AddsTo(heldBefore, heldAfter))
                        throw new SeparationOfDutiesRefusedException(rule.Id,
                            $"An agency of this user enforces \"{rule.Title}\", so they can't hold "
                            + $"{ConflictRule.Describe(rule.ConflictIn(heldAfter)!.Value)} there{(day > today ? $" (from {day:yyyy-MM-dd})" : "")}.");
            }
        }
    }

    /// <summary>
    /// What <paramref name="account"/> holds in <paramref name="agencyId"/> on <paramref name="day"/> as stored, by role: every
    /// role they hold there, standing or assigned for the day, default or the agency's own, as the agency holds it now (a retired
    /// one, or a key it does not have, holds nothing). Not Super's: the rules are about an agency's permissions.
    /// </summary>
    private IReadOnlySet<string> Held(Guid agencyId, UserRoleAccount account, DateOnly day) =>
        Held(agencyId, account, day, NoChanges, after: false);

    /// <summary>
    /// As <see cref="Held(Guid, UserRoleAccount, DateOnly)"/>, with <paramref name="changes"/> taken before or after: a changed role as the
    /// change says (one reinstated is retired until then), every other as the agency holds it now.
    /// </summary>
    private IReadOnlySet<string> Held(
        Guid agencyId, UserRoleAccount account, DateOnly day, IReadOnlyDictionary<string, RolePermissionChange> changes, bool after) =>
        account.RolesIn(agencyId, day).Where(r => r != RoleNames.Super)
            .SelectMany(r => changes.TryGetValue(r, out var change) ? (after ? change.After : change.Before) : roles.For(agencyId, r))
            .ToHashSet(StringComparer.Ordinal);

    private static string Users(int count) => count == 1 ? "1 user" : $"{count} users";

    private static IReadOnlyList<string> Merged(IEnumerable<string> permissions) =>
        permissions.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    private static readonly IReadOnlyDictionary<string, RolePermissionChange> NoChanges = new Dictionary<string, RolePermissionChange>();

    private static readonly IReadOnlySet<string> Empty = new HashSet<string>(StringComparer.Ordinal);
}
