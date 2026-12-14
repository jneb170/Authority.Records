using FluentValidation;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;

public sealed class SetAgencyRolePermissionsValidator : AbstractValidator<SetAgencyRolePermissionsCommand>
{
    private static readonly HashSet<string> AgencyPermissions = new(Permissions.Agency, StringComparer.Ordinal);

    public SetAgencyRolePermissionsValidator()
    {
        RuleFor(c => c.RoleName)
            // A default key or a custom one (1.3R, R1), as the grants request: the Blazor Roles page lists the agency's custom
            // roles too (the demo's reserve officer) until 1.3R PR 6 replaces it.
            .Must(AgencyRoleNames.IsRoleKey)
            .WithMessage(c => c.RoleName == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{c.RoleName}\" is not one of the agency's roles.");

        RuleFor(c => c.Permissions).NotNull();

        RuleForEach(c => c.Permissions)
            .Must(p => AgencyPermissions.Contains(p))
            .WithMessage((_, p) => Permissions.IsJurisdictionLevel(p ?? "")
                ? $"\"{p}\" is a jurisdiction-level power (the Super role's, or a jurisdiction admin's) and cannot be given to an agency role."
                : $"\"{p}\" is not a permission.");

        RuleFor(c => c)
            .Must(c => RolePermissions.LockedFor(c.RoleName).All(c.Permissions.Contains))
            .When(c => c.Permissions is not null && c.RoleName is not null)
            .WithName(nameof(SetAgencyRolePermissionsCommand.Permissions))
            .WithMessage(c =>
                $"The {c.RoleName} role always keeps {string.Join(" and ", RolePermissions.LockedFor(c.RoleName).Order(StringComparer.Ordinal))}, " +
                "so someone in the agency can always manage users and roles.");

        // A permission only with what it requires (roadmap 1.3, D34), naming both, so the Roles page cannot store one alone.
        RuleFor(c => c.Permissions)
            .Must(p => PermissionCatalog.MissingRequirements(p) is null)
            .When(c => c.Permissions is not null && c.Permissions.All(p => p is not null))
            .WithMessage(c => PermissionCatalog.MissingRequirements(c.Permissions)!);

        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}
