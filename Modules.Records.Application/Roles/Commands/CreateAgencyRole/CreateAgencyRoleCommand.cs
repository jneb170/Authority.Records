using FluentValidation;
using Microsoft.EntityFrameworkCore;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Commands.CreateAgencyRole;

/// <summary>
/// Makes one of the active agency's own roles (roadmap 1.3R, R1 to R4, R10, R18): <c>POST /api/v1/roles</c>. With
/// <paramref name="CopyFrom"/> (a default role's key or a custom role's, not retired) it copies that role's grants and scopes
/// as held now, unless <paramref name="Grants"/> is given, and is based on the default the source is or is based on (R3);
/// without it the role holds <paramref name="Grants"/>, or nothing, and is based on none. The server makes the key
/// (<c>custom-</c> and twelve letters and digits, never reused in the agency). A copy is a grant: the editor must hold every
/// grant at a scope at least as wide (D37), it may not add to a conflict the agency enforces (1.3 PR 7c), and restricted
/// access, or a permission of a module limited to units, needs <paramref name="ConfirmRestrictedAccess"/> (R10). The name is
/// 2 to 60 characters, unique among the agency's roles (retired ones included, case ignored), never a default role's key or
/// code name nor <c>Super</c>, and holds no double quote nor control character (R4); at most 50 custom roles (R18). Nobody
/// holds the new role until it is given to somebody, for dates (PR 5b).
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record CreateAgencyRoleCommand(
    [property: AuditRedact(AuditMask.FreeText)] string Name,
    [property: AuditRedact(AuditMask.FreeText)] string? Description,
    [property: AuditKeep] string? CopyFrom,
    IReadOnlyList<RoleGrantInput>? Grants,
    bool ConfirmRestrictedAccess) : IRequest<AgencyRoleCreated>;

/// <summary>The new role's key, which never changes, and its version, for its first change.</summary>
public sealed record AgencyRoleCreated(string Role, long Version);

public sealed class CreateAgencyRoleValidator : AbstractValidator<CreateAgencyRoleCommand>
{
    public CreateAgencyRoleValidator()
    {
        // The name's form here; whether another role of the agency has it is the handler's, under the role saves' gate.
        RuleFor(c => c.Name)
            .Must(name => AgencyRoleNames.NameRefusal(name, key: null, []) is null)
            .WithMessage(c => AgencyRoleNames.NameRefusal(c.Name, key: null, []));
        RuleFor(c => c.Description)
            .Must(d => AgencyRoleNames.DescriptionRefusal(d) is null)
            .WithMessage(c => AgencyRoleNames.DescriptionRefusal(c.Description));
        RuleFor(c => c.CopyFrom)
            .Must(AgencyRoleNames.IsRoleKey)
            .When(c => c.CopyFrom is not null)
            .WithMessage(c => c.CopyFrom == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{c.CopyFrom}\" is not one of the agency's roles.");
        this.AddGrantRules(c => c.Grants!);
    }
}

public sealed class CreateAgencyRoleHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    ICurrentUserContext currentUser,
    ISeparationOfDuties separation,
    LastAdministratorRule administrators,
    IRoleAssignments assignments) : IRequestHandler<CreateAgencyRoleCommand, AgencyRoleCreated>
{
    public async Task<AgencyRoleCreated> Handle(CreateAgencyRoleCommand request, CancellationToken cancellationToken)
    {
        string? basedOn = null;
        IReadOnlyDictionary<string, PermissionScope>? copied = null;
        if (request.CopyFrom is { } source)
        {
            // The source as held now (R3): a default role's row or its default, or one of the agency's custom roles; a retired
            // one is offered nowhere (R5).
            var agencyId = AgencyRoleWriter.ActiveAgency(tenant);
            var row = await db.AgencyRoles.AsNoTracking()
                .FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == source, cancellationToken);
            if (!AgencyRoleNames.IsDefaultKey(source) && (row is null || !AgencyRoleNames.Counts(row)))
                throw new InvalidOperationException($"\"{source}\" is not one of the agency's roles, so it can't be copied.");
            if (row?.IsRetired == true)
                throw new RoleRetiredException(source);
            basedOn = AgencyRoleNames.IsDefaultKey(source) ? source : row!.BasedOn;
            copied = RoleGrants.Held(source, row);
        }

        var grants = request.Grants is { } given
            ? given.ToDictionary(
                g => g.Permission,
                g => PermissionScopes.TryParse(g.Scope, out var scope) ? scope : throw new InvalidOperationException("Validated."),
                StringComparer.Ordinal)
            : copied ?? new Dictionary<string, PermissionScope>(StringComparer.Ordinal);

        var (key, version) = await AgencyRoleWriter.CreateAsync(db, tenant, roles, modules, currentUser, separation, administrators, assignments,
            request.Name, request.Description, basedOn, request.CopyFrom, grants, request.ConfirmRestrictedAccess, cancellationToken);
        return new AgencyRoleCreated(key, version);
    }
}
