using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.ReinstateAgencyRole;

/// <summary>
/// Reinstates one of the active agency's retired roles (roadmap 1.3R, R5): <c>POST /api/v1/roles/{role}/reinstate</c>. It
/// grants again what it kept. A standing role can be given while the role is retired, so reinstating a role someone holds is a
/// grant to them: the editor must then hold everything it grants at a scope at least as wide (D37), and restricted access, or a
/// permission of a module limited to units, needs <paramref name="ConfirmRestrictedAccess"/> (R10). As every role save, it may
/// not add to a conflict the agency enforces (1.3 PR 7c). <paramref name="ExpectedVersion"/> is the role's <c>Version</c> as
/// loaded; returns the new one.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record ReinstateAgencyRoleCommand(
    [property: AuditKeep] string RoleName,
    long ExpectedVersion,
    bool ConfirmRestrictedAccess) : IRequest<long>;

public sealed class ReinstateAgencyRoleValidator : AbstractValidator<ReinstateAgencyRoleCommand>
{
    public ReinstateAgencyRoleValidator()
    {
        RuleFor(c => c.RoleName)
            .Must(AgencyRoleNames.IsRoleKey)
            .WithMessage(c => c.RoleName == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{c.RoleName}\" is not one of the agency's roles.");
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class ReinstateAgencyRoleHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    ICurrentUserContext currentUser,
    ISeparationOfDuties separation,
    LastAdministratorRule administrators,
    IUserRoleStore store,
    IUserOrganization organization) : IRequestHandler<ReinstateAgencyRoleCommand, long>
{
    public Task<long> Handle(ReinstateAgencyRoleCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.ReinstateAsync(db, tenant, roles, modules, currentUser, separation, administrators, store, organization,
            request.RoleName, request.ExpectedVersion, request.ConfirmRestrictedAccess, cancellationToken);
}
