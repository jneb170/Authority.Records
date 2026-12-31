using FluentValidation;
using FluentValidation.Results;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Roles.Commands;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Application.Configurations.Setup;

/// <summary>What setup changes about one of the new agency's default roles (roadmap 1.3R PR 9, R22): its name, or that it is retired.</summary>
/// <param name="Role">The default role's key, which never changes.</param>
/// <param name="Name">The agency's name for it (R4); null or blank to keep the code's.</param>
/// <param name="Retire">Whether the agency starts with the role retired (R5): it grants nothing until reinstated on the Roles page.</param>
public sealed record SetupRole(
    [property: AuditKeep] string Role,
    [property: AuditRedact(AuditMask.FreeText)] string? Name = null,
    bool Retire = false);

/// <summary>A unit the new agency starts with, at the top of its structure (roadmap 1.3R PR 9, R22).</summary>
/// <param name="Code">The agency's short code for it; null or blank for none.</param>
public sealed record SetupUnit(
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    [property: AuditRedact(AuditMask.FreeText)] string? Code = null);

/// <summary>
/// The roles and units an agency is set up with (roadmap 1.3R PR 9, R22; 1.26, "Roles and units"). Setup renames default roles
/// and retires them, never <see cref="RoleNames.Admin"/>, and adds units. It makes no role, changes no role's permissions, gives
/// nobody a role and puts nobody in a unit, so what the caller may do in the new agency stays what its defaults give them (D37).
/// </summary>
/// <remarks>
/// For a new agency only: applying an existing agency's missing defaults, and the demo's reset, touch neither. Everything here is
/// judged from the request alone (<see cref="SetupStructureRules"/>), but whether a role can be retired here: that a setting names it,
/// or that the person setting the agency up holds it (<see cref="RefusalsAsync"/>).
/// </remarks>
internal static class AgencySetupStructure
{
    /// <summary>The most units one setup adds: a bound on the request, not on the agency, which adds more on the Units page.</summary>
    public const int MaxUnits = 50;

    /// <summary>The units a new agency can start from: those the Units page adds to an agency that has none.</summary>
    public static readonly IReadOnlyList<SetupUnit> DefaultUnits =
        SeedDefaultOrgUnitsHandler.Defaults.Select(unit => new SetupUnit(unit.Name, unit.Code)).ToList();

    /// <summary>
    /// The refusals of the roles to retire that the new agency cannot start without (<see cref="NotRetired"/>): those a setting names, as the
    /// new agency will have the setting, since setup chooses none of these (its default today, and its region's value should a region ever
    /// hold one), and those of <paramref name="callerRoles"/> it could not bring back. Keyed by the role's place in the request.
    /// </summary>
    public static async Task<IReadOnlyList<ValidationFailure>> RefusalsAsync(
        IApplicationDbContext db, Guid jurisdictionId, StateProfile state, IReadOnlyList<SetupRole>? roles, IReadOnlyList<string> callerRoles,
        CancellationToken cancellationToken)
    {
        if (roles is null || !roles.Any(r => r.Retire))
            return [];
        var start = await AgencySettings.ReadForNewAsync(db, jurisdictionId, state, cancellationToken);
        return roles
            .Select((role, i) => (role, i))
            .Where(x => x.role.Retire)
            .Select(x => (x.i, Refusal: NotRetired(x.role.Role, start, callerRoles)))
            .Where(x => x.Refusal is not null)
            .Select(x => new ValidationFailure($"{nameof(SetUpAgencyCommand.Roles)}[{x.i}].{nameof(SetupRole.Retire)}", x.Refusal))
            .ToList();
    }

    /// <summary>
    /// Why an agency that starts with <paramref name="start"/> cannot retire <paramref name="role"/> while it is set up, or null when it can (R5).
    /// </summary>
    /// <param name="callerRoles">The roles the person setting the agency up holds in every agency of theirs, so in this one too once it
    /// makes them a member. Leaving out one of them is allowed, or whoever holds several could leave none of them out, but not one that
    /// grants more than <c>Admin</c>'s default: reinstating a held role is a grant (R5, D37), which the agency's own administrators could
    /// then not make.</param>
    public static string? NotRetired(string role, AgencySettings start, IReadOnlyList<string> callerRoles)
    {
        if (role == RoleNames.Admin)
            return AgencyRoleWriter.AdminNotRetired;
        var settings = SettingsNamingRoles.ThatName(role, start);
        if (settings.Count > 0)
            return $"The {RoleNames.DisplayName(role)} role can't be retired yet: a new agency starts with it named by "
                + $"{string.Join(" and ", settings.Select(key => $"\"{SettingsCatalog.Get(key).Title}\""))}. "
                + "Change that on the agency's settings page once it is set up, then retire the role on the Roles page.";
        return callerRoles.Contains(role, StringComparer.Ordinal)
            && RoleGrants.NotHeldBy(RoleGrants.Defaults(role), RoleGrants.Defaults(RoleNames.Admin)).Count > 0
                ? $"You hold the {RoleNames.DisplayName(role)} role, so it can't be left out: it can do things the Admin role can't, "
                    + "so the new agency's administrators could not bring it back."
                : null;
    }

    /// <summary>
    /// Adds the rows of <paramref name="roles"/> and <paramref name="units"/> to the new agency <paramref name="agencyId"/>, for the
    /// caller's save. Both have passed <see cref="SetupStructureRules"/> and <see cref="RefusalsAsync"/>. A role neither renamed nor
    /// retired gets no row, so it goes on following the code.
    /// </summary>
    public static AgencyStructureSetUp Add(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, IReadOnlyList<SetupRole>? roles, IReadOnlyList<SetupUnit>? units, DateTime nowUtc)
    {
        List<string> renamed = [], retired = [];
        foreach (var role in roles ?? [])
        {
            var name = NameOf(role);
            if (name is null && !role.Retire)
                continue;
            var row = AgencyRole.Create(jurisdictionId, agencyId, role.Role);
            if (name is not null)
            {
                row.Rename(name, description: null);
                renamed.Add(role.Role);
            }
            if (role.Retire)
            {
                row.Retire(nowUtc);
                retired.Add(role.Role);
            }
            db.AgencyRoles.Add(row);
        }

        foreach (var unit in units ?? [])
            db.OrgUnits.Add(OrgUnit.Create(jurisdictionId, agencyId, unit.Name, unit.Code, OrgUnitKind.Unit, typeLabel: null, parent: null));
        return new AgencyStructureSetUp(renamed, retired, units?.Count ?? 0);
    }

    /// <summary>The name the request gives the role, or null when it keeps the code's (as <c>AgencyRoleWriter.RenameAsync</c> has it).</summary>
    internal static string? NameOf(SetupRole role) =>
        role.Name?.Trim() is { Length: > 0 } name && name != RoleNames.DisplayName(role.Role) ? name : null;
}

/// <summary>What setup did with the new agency's roles and units (roadmap 1.3R PR 9).</summary>
/// <param name="RolesRenamed">The default roles given a name of the agency's own, by key.</param>
/// <param name="RolesRetired">The default roles it starts with retired, by key.</param>
/// <param name="UnitsCreated">How many units it starts with.</param>
public sealed record AgencyStructureSetUp(IReadOnlyList<string> RolesRenamed, IReadOnlyList<string> RolesRetired, int UnitsCreated)
{
    /// <summary>Every role as the code has it, and no units.</summary>
    public static readonly AgencyStructureSetUp None = new([], [], 0);
}

/// <summary>
/// The rules on a setup's roles and units that the request alone decides (roadmap 1.3R PR 9): the Roles page's on a name (R4) and on
/// retiring (R5), the Units page's on a unit. A refusal is keyed by the entry's place, <c>Roles[2].Name</c>. The agency is new, so the
/// names and codes that must differ are the request's own.
/// </summary>
internal static class SetupStructureRules
{
    public static void Apply(AbstractValidator<SetUpAgencyCommand> validator)
    {
        validator.RuleFor(c => c.Roles).Custom((roles, context) =>
        {
            foreach (var failure in Roles(roles ?? []))
                context.AddFailure(failure);
        });
        validator.RuleFor(c => c.Units).Custom((units, context) =>
        {
            foreach (var failure in Units(units ?? []))
                context.AddFailure(failure);
        });
        validator.RuleFor(c => c).Custom((command, context) =>
        {
            foreach (var failure in Administrator(command))
                context.AddFailure(failure);
        });
    }

    private static IEnumerable<ValidationFailure> Roles(IReadOnlyList<SetupRole> roles)
    {
        // More entries than there are roles name one twice: one answer, not one for each entry of a list of any length.
        if (roles.Count > AgencyRoleNames.DefaultCount)
        {
            yield return new ValidationFailure(nameof(SetUpAgencyCommand.Roles),
                $"Setup names each of the {AgencyRoleNames.DefaultCount} default roles at most once.");
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < roles.Count; i++)
        {
            ValidationFailure At(string field, string message) => new($"{nameof(SetUpAgencyCommand.Roles)}[{i}].{field}", message);

            var role = roles[i];
            if (!AgencyRoleNames.IsDefaultKey(role?.Role))
            {
                yield return At(nameof(SetupRole.Role), role?.Role == RoleNames.Super
                    ? "The Super role works across jurisdictions and is not one of the agency's roles."
                    : $"\"{role?.Role}\" is not one of the default roles. Setup renames and retires those; the agency makes roles of its own on the Roles page.");
                continue;
            }
            if (!seen.Add(role!.Role))
            {
                yield return At(nameof(SetupRole.Role), $"The {RoleNames.DisplayName(role.Role)} role is listed twice.");
                continue;
            }
            if (role.Retire && role.Role == RoleNames.Admin)
                yield return At(nameof(SetupRole.Retire), AgencyRoleWriter.AdminNotRetired);

            if (AgencySetupStructure.NameOf(role) is not { } name)
                continue;
            if (AgencyRoleNames.NameRefusal(name, role.Role, []) is { } refusal)
                yield return At(nameof(SetupRole.Name), refusal);
            else if (!names.Add(name))
                yield return At(nameof(SetupRole.Name), $"Another role of the agency is called \"{name}\". Choose another name.");
        }
    }

    private static IEnumerable<ValidationFailure> Units(IReadOnlyList<SetupUnit> units)
    {
        if (units.Count > AgencySetupStructure.MaxUnits)
        {
            yield return new ValidationFailure(nameof(SetUpAgencyCommand.Units),
                $"Setup adds at most {AgencySetupStructure.MaxUnits} units. Add the others on the Units page.");
            yield break;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < units.Count; i++)
        {
            ValidationFailure At(string field, string message) => new($"{nameof(SetUpAgencyCommand.Units)}[{i}].{field}", message);

            var name = units[i]?.Name?.Trim();
            var code = units[i]?.Code?.Trim();
            if (string.IsNullOrEmpty(name))
                yield return At(nameof(SetupUnit.Name), "Give the unit a name.");
            else if (name.Length > OrgUnit.NameMaxLength)
                yield return At(nameof(SetupUnit.Name), $"A unit name is at most {OrgUnit.NameMaxLength} characters.");
            else if (!names.Add(name))
                yield return At(nameof(SetupUnit.Name), $"There is already a unit called {name} in the list.");

            if (string.IsNullOrEmpty(code))
                continue;
            if (code.Length > OrgUnit.CodeMaxLength)
                yield return At(nameof(SetupUnit.Code), $"A unit code is at most {OrgUnit.CodeMaxLength} characters.");
            else if (!codes.Add(code))
                yield return At(nameof(SetupUnit.Code), $"The code {code} is already used by another unit in the list.");
        }
    }

    /// <summary>
    /// A role the setup retires is offered nowhere (R5), so the first administrator is not given it either. The account's own check
    /// asks what the role would grant, not whether it is retired, since an account's roles act in every agency of theirs.
    /// </summary>
    private static IEnumerable<ValidationFailure> Administrator(SetUpAgencyCommand command)
    {
        // A list too long to be right is refused as one (Roles), and not read here.
        if (command.Administrator is not { Roles: { } given } || command.Roles is { Count: var count } && count > AgencyRoleNames.DefaultCount)
            yield break;
        var retired = (command.Roles ?? []).Where(r => r is { Retire: true, Role: not null } && r.Role != RoleNames.Admin && given.Contains(r.Role, StringComparer.Ordinal))
            .Select(r => AgencySetupStructure.NameOf(r) ?? RoleNames.DisplayName(r.Role))
            .ToList();
        if (retired.Count > 0)
            yield return new ValidationFailure($"{nameof(SetUpAgencyCommand.Administrator)}.{nameof(FirstAdministrator.Roles)}",
                $"This setup retires {string.Join(", ", retired)}, so the first administrator can't be given {(retired.Count == 1 ? "that role" : "those roles")}.");
    }
}
