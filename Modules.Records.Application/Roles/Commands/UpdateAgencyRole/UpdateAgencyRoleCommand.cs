using FluentValidation;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.UpdateAgencyRole;

/// <summary>
/// Names and describes one of the active agency's roles (roadmap 1.3R, R4): <c>PUT /api/v1/roles/{role}</c>. The key and the
/// grants never change, and a retired role may be renamed. On a default role a null or blank <paramref name="Name"/> or
/// <paramref name="Description"/> restores the code's; a custom role always has a name. The name follows R4 (2 to 60
/// characters, unique among the agency's roles, retired ones included, case ignored; never another default role's key or
/// code name nor <c>Super</c>; no double quote nor control character). <paramref name="ExpectedVersion"/> is the role's
/// <c>Version</c> as the editor loaded it (0 for a default role never changed); returns the new one.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record UpdateAgencyRoleCommand(
    [property: AuditKeep] string RoleName,
    [property: AuditRedact(AuditMask.FreeText)] string? Name,
    [property: AuditRedact(AuditMask.FreeText)] string? Description,
    long ExpectedVersion) : IRequest<long>;

public sealed class UpdateAgencyRoleValidator : AbstractValidator<UpdateAgencyRoleCommand>
{
    public UpdateAgencyRoleValidator()
    {
        // A default key or a custom one (1.3R, R1); whether the agency has it is the handler's "Role not found." (404).
        RuleFor(c => c.RoleName)
            .Must(AgencyRoleNames.IsRoleKey)
            .WithMessage(c => c.RoleName == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{c.RoleName}\" is not one of the agency's roles.");
        // The name's form here (a custom role always has one); whether another role of the agency has it is the handler's.
        RuleFor(c => c.Name)
            .Must((c, name) => AgencyRoleNames.NameRefusal(name, c.RoleName, []) is null)
            .When(c => AgencyRoleNames.IsCustomKey(c.RoleName) || !string.IsNullOrWhiteSpace(c.Name))
            .WithMessage(c => AgencyRoleNames.NameRefusal(c.Name, c.RoleName, []));
        RuleFor(c => c.Description)
            .Must(d => AgencyRoleNames.DescriptionRefusal(d) is null)
            .WithMessage(c => AgencyRoleNames.DescriptionRefusal(c.Description));
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class UpdateAgencyRoleHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    LastAdministratorRule administrators) : IRequestHandler<UpdateAgencyRoleCommand, long>
{
    public Task<long> Handle(UpdateAgencyRoleCommand request, CancellationToken cancellationToken)
        => AgencyRoleWriter.RenameAsync(db, tenant, roles, administrators, request.RoleName, request.Name, request.Description,
            request.ExpectedVersion, cancellationToken);
}
