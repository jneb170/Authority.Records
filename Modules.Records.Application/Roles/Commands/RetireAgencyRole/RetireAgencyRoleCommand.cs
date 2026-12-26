using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.RetireAgencyRole;

/// <summary>
/// Retires one of the active agency's roles (roadmap 1.3R, R5): <c>POST /api/v1/roles/{role}/retire</c>. A retired role grants
/// nothing, is offered nowhere, and keeps its grants and history until reinstated. Refused for <c>Admin</c>, for a role already
/// retired (422 <c>role-retired</c>), and while anyone holds it or a setting names it (422 <c>role-in-use</c>, naming them),
/// so retiring takes nobody's access away. <paramref name="ExpectedVersion"/> is the role's <c>Version</c> as loaded (0 for a
/// default role never changed); returns the new one.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record RetireAgencyRoleCommand([property: AuditKeep] string RoleName, long ExpectedVersion) : IRequest<long>;

public sealed class RetireAgencyRoleValidator : AbstractValidator<RetireAgencyRoleCommand>
{
    public RetireAgencyRoleValidator()
    {
        RuleFor(c => c.RoleName)
            .Must(AgencyRoleNames.IsRoleKey)
            .WithMessage(c => c.RoleName == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{c.RoleName}\" is not one of the agency's roles.");
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class RetireAgencyRoleHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    IUserRoleStore store,
    IUserOrganization organization,
    LastAdministratorRule administrators,
    TimeProvider? time = null) : IRequestHandler<RetireAgencyRoleCommand, long>
{
    public Task<long> Handle(RetireAgencyRoleCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.RetireAsync(db, tenant, roles, store, organization, administrators, request.RoleName, request.ExpectedVersion,
            (time ?? TimeProvider.System).GetUtcNow().UtcDateTime, cancellationToken);
}
