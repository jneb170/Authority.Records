using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.ResetAgencyRole;

/// <summary>
/// Puts one of the active agency's roles back to its recommended default, scopes included (roadmap 1.3, PR 5):
/// <c>POST /api/v1/roles/{role}/reset</c>. It then follows the default, including permissions later added to it. A reset is
/// a grant of whatever it adds or widens, so the editor must hold that at least as widely (D37). Returns the role's new
/// version (0 for a role that was never changed).
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record ResetAgencyRoleCommand(string RoleName, long ExpectedVersion) : IRequest<long>;

public sealed class ResetAgencyRoleValidator : AbstractValidator<ResetAgencyRoleCommand>
{
    public ResetAgencyRoleValidator()
    {
        RuleFor(c => c.RoleName)
            .Must(r => RoleNames.Agency.Contains(r))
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
    ICurrentUserContext currentUser,
    ISeparationOfDuties separation) : IRequestHandler<ResetAgencyRoleCommand, long>
{
    public Task<long> Handle(ResetAgencyRoleCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.WriteAsync(db, tenant, roles, currentUser, separation, request.RoleName,
            _ => RoleGrants.Defaults(request.RoleName), request.ExpectedVersion, cancellationToken);
}
