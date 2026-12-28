using System.Linq.Expressions;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;

namespace Modules.Records.Application.Roles.Commands;

/// <summary>
/// The rules a role's grants keep wherever a request gives them (roadmap 1.3 PR 5, D34): the grants request and the create
/// request (1.3R, R3). Each grant is an agency permission, never a jurisdiction-level power, at a scope it takes; a
/// permission is granted once; and only with what it requires. A role's locked permissions are the grants request's own rule.
/// </summary>
internal static class RoleGrantRules
{
    private static readonly HashSet<string> AgencyPermissions = new(Permissions.Agency, StringComparer.Ordinal);

    /// <summary>Adds the rules to <paramref name="validator"/> for the grants <paramref name="grants"/> reads; none apply to no list.</summary>
    /// <param name="withRequirements">Whether a permission needs what it requires in the list. False for the preview (1.3R, R7),
    /// which takes a list still being edited and says what is missing.</param>
    public static void AddGrantRules<T>(
        this AbstractValidator<T> validator, Expression<Func<T, IEnumerable<RoleGrantInput>>> grants, bool withRequirements = true)
    {
        var get = grants.Compile();

        validator.RuleForEach(grants)
            .Must(g => g is not null && AgencyPermissions.Contains(g.Permission ?? ""))
            .WithMessage((_, g) => Permissions.IsJurisdictionLevel(g?.Permission ?? "")
                ? $"\"{g!.Permission}\" is a jurisdiction-level power (the Super role's, or a jurisdiction admin's) and cannot be given to an agency role."
                : $"\"{g?.Permission}\" is not a permission.")
            .DependentRules(() =>
            {
                validator.RuleForEach(grants)
                    .Must(g => PermissionScopes.TryParse(g.Scope, out _))
                    .WithMessage((_, g) => $"\"{g.Scope}\" is not a scope: use own, assigned, unit, division or agency.")
                    .DependentRules(() =>
                        validator.RuleForEach(grants)
                            .Must(g => PermissionScopes.TryParse(g.Scope, out var scope) && PermissionScopes.Refusal(g.Permission, scope) is null)
                            .WithMessage((_, g) => PermissionScopes.TryParse(g.Scope, out var scope)
                                ? PermissionScopes.Refusal(g.Permission, scope)
                                : null));
            });

        validator.RuleFor(grants)
            .Must(list => list.Where(g => g is not null).GroupBy(g => g.Permission, StringComparer.Ordinal).All(g => g.Count() == 1))
            .When(c => get(c) is not null)
            .WithMessage("A permission is granted once, at one scope.");

        if (!withRequirements)
            return;

        // A permission only with what it requires (roadmap 1.3, D34), at any scope, naming both.
        validator.RuleFor(grants)
            .Must(list => PermissionCatalog.MissingRequirements(list.Select(g => g.Permission)) is null)
            .When(c => get(c) is { } list && list.All(g => g?.Permission is not null))
            .WithMessage(c => PermissionCatalog.MissingRequirements(get(c).Select(g => g.Permission))!);
    }
}
