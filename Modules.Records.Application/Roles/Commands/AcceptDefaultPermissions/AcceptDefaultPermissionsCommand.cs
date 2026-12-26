using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.AcceptDefaultPermissions;

/// <summary>
/// Gives one of the active agency's roles permissions its default gained since the role was last saved (roadmap 1.3R, R9):
/// <c>POST /api/v1/roles/{role}/accept-defaults</c>. Each is given at the default's scope, beside what the role holds; those not
/// named stay pending. Accepting is a grant: the editor holds the permission (D37), or it is one any role editor may accept as
/// the code's grant (<see cref="PendingDefaults"/>, the owner's exception). As every role save, it may not add to a conflict the
/// agency enforces (1.3 PR 7c), and restricted access, or a permission of a module limited to units, needs
/// <paramref name="ConfirmRestrictedAccess"/> (R10). <paramref name="ExpectedVersion"/> is the role's <c>Version</c> as loaded;
/// returns the new one.
/// </summary>
[RequiresPermission(Abstractions.Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record AcceptDefaultPermissionsCommand(
    [property: AuditKeep] string RoleName,
    [property: AuditKeep] IReadOnlyList<string> Permissions,
    long ExpectedVersion,
    bool ConfirmRestrictedAccess) : IRequest<long>;

public sealed class AcceptDefaultPermissionsValidator : AbstractValidator<AcceptDefaultPermissionsCommand>
{
    private static readonly HashSet<string> AgencyPermissions = new(Abstractions.Permissions.Agency, StringComparer.Ordinal);

    public AcceptDefaultPermissionsValidator()
    {
        RuleFor(c => c.RoleName)
            .Must(AgencyRoleNames.IsRoleKey)
            .WithMessage(c => c.RoleName == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{c.RoleName}\" is not one of the agency's roles.");
        RuleFor(c => c.Permissions)
            .NotEmpty().WithMessage("Choose at least one permission to accept.");
        RuleForEach(c => c.Permissions)
            .Must(p => AgencyPermissions.Contains(p ?? ""))
            .WithMessage((_, p) => $"\"{p}\" is not a permission of an agency role.");
        RuleFor(c => c.Permissions)
            .Must(list => list.Distinct(StringComparer.Ordinal).Count() == list.Count)
            .When(c => c.Permissions is not null)
            .WithMessage("A permission is accepted once.");
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class AcceptDefaultPermissionsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    ICurrentUserContext currentUser,
    ISeparationOfDuties separation,
    LastAdministratorRule administrators) : IRequestHandler<AcceptDefaultPermissionsCommand, long>
{
    public Task<long> Handle(AcceptDefaultPermissionsCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.AcceptDefaultsAsync(db, tenant, roles, modules, currentUser, separation, administrators, request.RoleName,
            request.Permissions, request.ExpectedVersion, request.ConfirmRestrictedAccess, cancellationToken);
}
