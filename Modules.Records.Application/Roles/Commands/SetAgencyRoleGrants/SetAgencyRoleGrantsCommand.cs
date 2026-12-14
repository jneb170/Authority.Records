using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;

/// <summary>
/// Gives one of the active agency's roles exactly <paramref name="Grants"/>, each a permission at a scope (roadmap 1.3,
/// PR 5): <c>PUT /api/v1/roles/{role}/grants</c>, for the roles screens of 1.3R. Grants equal to the role's default reset it,
/// so it follows the default from then on. <paramref name="ExpectedVersion"/> is the role's <c>Version</c> as the editor
/// loaded it; returns the new one. The editor may give only what they hold, at a scope no wider than theirs (D37); a scope
/// narrower than agency is accepted only where it is enforced (<see cref="PermissionScopes.AllowedFor"/>). The role is a
/// default role or one of the agency's custom roles, not retired (roadmap 1.3R, R1 and R5); a custom role always stores its
/// grants (R2). Restricted access, or a permission of a module limited to units, given or widened needs
/// <paramref name="ConfirmRestrictedAccess"/> (R10).
/// </summary>
/// <param name="ConfirmRestrictedAccess">The R10 confirmation: true or false from the HTTP API, which always sends one; null
/// only from the Blazor Roles page (its "Use the Default" followed by a change), which asks none, until 1.3R PR 6 replaces
/// the page and this becomes a plain <c>bool</c>.</param>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record SetAgencyRoleGrantsCommand(
    string RoleName,
    IReadOnlyList<RoleGrantInput> Grants,
    long ExpectedVersion,
    bool? ConfirmRestrictedAccess = null) : IRequest<long>;

/// <summary>One grant: a permission of the catalogue, and the scope it is held at (<c>own</c>, <c>assigned</c>, <c>unit</c>, <c>division</c> or <c>agency</c>).</summary>
public sealed record RoleGrantInput(string Permission, string Scope);

public sealed class SetAgencyRoleGrantsValidator : AbstractValidator<SetAgencyRoleGrantsCommand>
{
    public SetAgencyRoleGrantsValidator()
    {
        // A default key or a custom one (1.3R, R1); whether the agency has it is the handler's "Role not found." (404).
        RuleFor(c => c.RoleName)
            .Must(AgencyRoleNames.IsRoleKey)
            .WithMessage(c => c.RoleName == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{c.RoleName}\" is not one of the agency's roles.");

        RuleFor(c => c.Grants).NotNull();
        this.AddGrantRules(c => c.Grants);

        RuleFor(c => c)
            .Must(c => RolePermissions.LockedFor(c.RoleName).All(locked => c.Grants.Any(g =>
                g is not null && g.Permission == locked && PermissionScopes.TryParse(g.Scope, out var scope) && scope == PermissionScope.Agency)))
            .When(c => c.Grants is not null && c.RoleName is not null)
            .WithName(nameof(SetAgencyRoleGrantsCommand.Grants))
            .WithMessage(c =>
                $"The {c.RoleName} role always keeps {string.Join(" and ", RolePermissions.LockedFor(c.RoleName).Order(StringComparer.Ordinal))}, " +
                "agency-wide, so someone in the agency can always manage users and roles.");

        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class SetAgencyRoleGrantsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    ICurrentUserContext currentUser,
    ISeparationOfDuties separation) : IRequestHandler<SetAgencyRoleGrantsCommand, long>
{
    public Task<long> Handle(SetAgencyRoleGrantsCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.WriteAsync(db, tenant, roles, modules, currentUser, separation, request.RoleName,
            _ => request.Grants.ToDictionary(
                g => g.Permission,
                g => PermissionScopes.TryParse(g.Scope, out var scope) ? scope : throw new InvalidOperationException("Validated."),
                StringComparer.Ordinal),
            request.ExpectedVersion, request.ConfirmRestrictedAccess, cancellationToken);
}
