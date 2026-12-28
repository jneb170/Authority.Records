using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Roles.Commands;
using Modules.Records.Application.Roles.Commands.SetAgencyRoleGrants;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Roles.Queries.PreviewRoleGrants;

/// <summary>
/// What somebody with a role can see and do in the active agency, in plain words (roadmap 1.3R, R7):
/// <c>POST /api/v1/roles/preview</c>. <paramref name="Role"/> alone previews one of the agency's roles as it is saved;
/// <paramref name="Grants"/> alone a set of grants that belongs to no role yet; both, a set not yet saved for that role. The list
/// may lack what a permission requires (D34): the preview says so, where a save refuses it. Changes nothing.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record PreviewRoleGrantsQuery(
    [property: AuditKeep] string? Role,
    [property: AuditKeep] IReadOnlyList<RoleGrantInput>? Grants) : IRequest<RoleGrantPreviewDto>;

/// <summary>
/// The preview of a role's grants. <see cref="Role"/> and <see cref="DisplayName"/> are null for grants that belong to no role.
/// <see cref="OrganizationScope"/> is <c>AgencyWide</c> or <c>Units</c>: until <c>Units</c>, unit and division scope reach the whole
/// agency. <see cref="Modules"/> are those the grants touch, in the catalogue's order. <see cref="Restricted"/> is the
/// restricted access among them and why it is kept apart; <see cref="RequirementsMissing"/> what keeps a permission from being held
/// (D34); <see cref="Separation"/> the rules the agency warns of or enforces that the grants conflict with; and
/// <see cref="CannotGrant"/> what the caller could not save (D37): of a set given for a role, what it widens beyond the caller's own
/// access; of a role as saved, or a set for no role, what the caller could not give to another.
/// </summary>
public sealed record RoleGrantPreviewDto(
    string? Role,
    string? DisplayName,
    bool IsRetired,
    string OrganizationScope,
    IReadOnlyList<PreviewModuleDto> Modules,
    IReadOnlyList<PreviewRestrictedDto> Restricted,
    IReadOnlyList<PreviewRequirementDto> RequirementsMissing,
    IReadOnlyList<PreviewSeparationDto> Separation,
    IReadOnlyList<PreviewCannotGrantDto> CannotGrant);

/// <summary>The states a module of a preview has in the agency.</summary>
public static class PreviewModuleStates
{
    public const string On = "on";
    public const string Off = "off";
    public const string Limited = "limited";
}

/// <summary>
/// A module the grants touch. <see cref="State"/> is <c>on</c>, <c>off</c> (it, or one it needs, is switched off) or <c>limited</c> (it, or
/// one it needs, to the units <see cref="Limits"/> names), which <see cref="Note"/> says in words.
/// </summary>
public sealed record PreviewModuleDto(
    string Module, string Name, string State, string? Note, IReadOnlyList<PreviewLimitDto> Limits, IReadOnlyList<PreviewLineDto> Lines);

/// <summary>The units a module is limited to; somebody must be in one of each limit's.</summary>
public sealed record PreviewLimitDto(string Module, string Name, IReadOnlyList<PreviewUnitDto> Units);

/// <summary>A unit a module is limited to.</summary>
public sealed record PreviewUnitDto(Guid Id, string Name);

/// <summary>
/// One permission in words: <see cref="Text"/> what it lets somebody do, <see cref="ScopeText"/> how far. <see cref="NotHeldBecause"/> is
/// why nobody holds it through this role in this agency; null when somebody with the role does (in a limited module, somebody in
/// its units). <see cref="Note"/> is what stops it short of its scope: a record is reached only where the role reads it.
/// </summary>
public sealed record PreviewLineDto(string Permission, string Text, string Scope, string ScopeText, string? NotHeldBecause, string? Note);

/// <summary>A restricted-access permission: the category it opens and why that is kept apart.</summary>
public sealed record PreviewRestrictedDto(string Permission, string Category, string Text);

/// <summary>A permission that is not held for want of what it requires (D34).</summary>
public sealed record PreviewRequirementDto(string Permission, IReadOnlyList<string> Needs);

/// <summary>A separation rule the grants conflict with, and its mode: <c>Warn</c> or <c>Enforce</c>.</summary>
public sealed record PreviewSeparationDto(string Rule, string Title, string Mode, string Text);

/// <summary>A grant the caller could not give (D37); <see cref="YouHold"/> is the narrower scope they hold it at, null when they don't.</summary>
public sealed record PreviewCannotGrantDto(string Permission, string Scope, string? YouHold);

public sealed class PreviewRoleGrantsValidator : AbstractValidator<PreviewRoleGrantsQuery>
{
    public PreviewRoleGrantsValidator()
    {
        RuleFor(q => q.Grants)
            .NotNull()
            .When(q => q.Role is null)
            .WithMessage("Name a role, or give the grants to preview.");
        RuleFor(q => q.Role)
            .Must(AgencyRoleNames.IsRoleKey)
            .When(q => q.Role is not null)
            .WithMessage(q => q.Role == RoleNames.Super
                ? "The Super role works across jurisdictions and is not one of the agency's roles."
                : $"\"{q.Role}\" is not one of the agency's roles.");
        this.AddGrantRules(q => q.Grants!, withRequirements: false);
    }
}

public sealed class PreviewRoleGrantsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyRolePermissions roles,
    IAgencyModules modules,
    IUserOrganization organization,
    ISeparationOfDuties separation,
    ICurrentUserContext currentUser) : IRequestHandler<PreviewRoleGrantsQuery, RoleGrantPreviewDto>
{
    public async Task<RoleGrantPreviewDto> Handle(PreviewRoleGrantsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var row = request.Role is null
            ? null
            : await db.AgencyRoles.AsNoTracking()
                .FirstOrDefaultAsync(r => r.AgencyId == agencyId && r.RoleName == request.Role, cancellationToken);
        if (request.Role is { } key && !AgencyRoleNames.IsDefaultKey(key) && (row is null || !AgencyRoleNames.Counts(row)))
            throw new InvalidOperationException(AgencyRoleWriter.RoleNotFound);

        var current = request.Role is null ? null : RoleGrants.Held(request.Role, row);
        var given = request.Grants?.ToDictionary(
            g => g.Permission,
            g => PermissionScopes.TryParse(g.Scope, out var scope) ? scope : throw new InvalidOperationException("Not a scope."),
            StringComparer.Ordinal);

        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var limitedTo = ModuleCatalog.All.SelectMany(m => modules.LimitedTo(agencyId, m.Key) ?? new HashSet<Guid>()).Distinct().ToList();
        var unitNames = limitedTo.Count == 0
            ? []
            : await db.OrgUnits.AsNoTracking()
                .Where(u => u.AgencyId == agencyId && limitedTo.Contains(u.Id))
                .ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);

        return RoleGrantPreview.Build(new RoleGrantPreview.Source(
            agencyId,
            request.Role,
            request.Role is null ? null : AgencyRoleNames.NameShown(request.Role, row),
            row?.IsRetired == true,
            given ?? current!,
            // A set given for a role is a change to it, so only what it widens is a grant (D37).
            given is null ? null : current,
            roles.ScopesGrantedBy(agencyId, currentUser.HoldsRoleForGood),
            modules,
            unitNames,
            await separation.ReadAsync(agencyId, cancellationToken),
            organization.ScopesByUnit(agencyId),
            settings.State));
    }
}
