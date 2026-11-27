using FluentValidation;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Roles.Commands.SetAgencyRolePermissions;

public sealed class SetAgencyRolePermissionsValidator : AbstractValidator<SetAgencyRolePermissionsCommand>
{
    private static readonly HashSet<string> AgencyPermissions = new(Permissions.Agency, StringComparer.Ordinal);

    public SetAgencyRolePermissionsValidator()
    {
        RuleFor(c => c.RoleName)
            .Must(r => RoleNames.Agency.Contains(r))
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

        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}
