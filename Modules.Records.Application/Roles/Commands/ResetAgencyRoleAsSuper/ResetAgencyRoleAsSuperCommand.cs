using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.ResetAgencyRoleAsSuper;

/// <summary>
/// Super's reset of one of an agency's roles to its recommended default, scopes included (roadmap 1.3 PR 7b, D37's "Super
/// may grant anything"): <c>POST /api/v1/agencies/{agencyId}/roles/{role}/reset</c>, for any agency of any jurisdiction. It
/// gives back a permission no role in the agency still holds, which nobody in the agency can (D37), and replaces the
/// runbook's manual restore. Needs <c>super.jurisdictions</c> (Super's agency-setup power; no new permission), which no
/// agency role holds. Not held to D37, since Super holds no agency role to compare with; the role then follows its default,
/// including permissions later added to it. Returns the role's new version (0 for a role that was never changed and still
/// follows the default). Its audit row names the agency (Super works in none); the role's change row, under the same
/// correlation, names the role. Refused when it would leave the agency with no administrator on a day (<see cref="LastAdministratorRule"/>, 1.3R R14). A retired role is refused (422
/// <c>role-retired</c>, roadmap 1.3R PR 3a): it grants nothing, so its reset would give nobody anything, and reinstating it is
/// the agency's own decision under D37 and R10; <c>Admin</c>, the role this reset exists to repair, can never be retired.
/// </summary>
[RequiresPermission(Permissions.SuperJurisdictions)]
[PrivilegedFunction]
[Audited(AuditKind.Admin, Subject = AuditSubjects.Agency, SubjectKey = nameof(AgencyId))]
public sealed record ResetAgencyRoleAsSuperCommand(Guid AgencyId, string RoleName) : IRequest<long>;

public sealed class ResetAgencyRoleAsSuperValidator : AbstractValidator<ResetAgencyRoleAsSuperCommand>
{
    public ResetAgencyRoleAsSuperValidator()
    {
        RuleFor(c => c.AgencyId).NotEqual(Guid.Empty);
        RuleFor(c => c.RoleName)
            .Must(r => RoleNames.Agency.Contains(r))
            .WithMessage(c => c.RoleName == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{c.RoleName}\" is not one of the agency's roles.");
    }
}

public sealed class ResetAgencyRoleAsSuperHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyDirectory agencies,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    ISeparationOfDuties separation,
    LastAdministratorRule administrators) : IRequestHandler<ResetAgencyRoleAsSuperCommand, long>
{
    public const string AgencyNotFound = "Agency not found.";

    public async Task<long> Handle(ResetAgencyRoleAsSuperCommand request, CancellationToken cancellationToken)
    {
        var agency = await agencies.FindAsync(request.AgencyId, cancellationToken)
                     ?? throw new InvalidOperationException(AgencyNotFound);

        // Super works in no jurisdiction: this request works in the agency's, so the role is read and its change saved and
        // recorded there, as background work names its jurisdiction.
        tenant.SetJurisdictionId(agency.JurisdictionId);
        // Super puts back the code's default, which the agency's own administrators set it up from; it asks no confirmation of
        // restricted access (1.3R, R10 names the agency's role writes), as it is held to no D37.
        return await Commands.AgencyRoleWriter.ResetAsSuperAsync(db, agency.JurisdictionId, agency.Id, roles, modules, separation, administrators,
            request.RoleName, cancellationToken);
    }
}
