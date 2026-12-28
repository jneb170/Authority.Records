using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.ResetAgencyRole;

/// <summary>
/// Puts one of the active agency's roles back to its recommended default, scopes included (roadmap 1.3, PR 5):
/// <c>POST /api/v1/roles/{role}/reset</c>. A default role then follows the default, including permissions later added to it;
/// a custom role is given its <c>BasedOn</c> default's grants as they are now, and still does not follow it (roadmap 1.3R,
/// R2 and R8), and its change row says it was reset to that default. A reset is a grant of whatever it adds or widens, so the editor must hold that at least as widely (D37), and
/// restricted access it gives needs <paramref name="ConfirmRestrictedAccess"/> (R10). Returns the role's new version (0 for
/// a default role that was never changed).
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record ResetAgencyRoleCommand(string RoleName, long ExpectedVersion, bool ConfirmRestrictedAccess) : IRequest<long>;

public sealed class ResetAgencyRoleValidator : AbstractValidator<ResetAgencyRoleCommand>
{
    public ResetAgencyRoleValidator()
    {
        // A default key or a custom one (1.3R, R1); whether the agency has it is the handler's "Role not found." (404).
        RuleFor(c => c.RoleName)
            .Must(AgencyRoleNames.IsRoleKey)
            .WithMessage(c => c.RoleName == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{c.RoleName}\" is not one of the agency's roles.");
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class ResetAgencyRoleHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    ICurrentUserContext currentUser,
    ISeparationOfDuties separation,
    LastAdministratorRule administrators) : IRequestHandler<ResetAgencyRoleCommand, long>
{
    public Task<long> Handle(ResetAgencyRoleCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.ResetAsync(db, tenant, roles, modules, currentUser, separation, administrators, request.RoleName,
            request.ExpectedVersion, request.ConfirmRestrictedAccess, cancellationToken);
}
