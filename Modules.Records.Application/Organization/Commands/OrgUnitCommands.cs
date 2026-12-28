using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Organization;

namespace Modules.Records.Application.Organization.Commands;

/// <summary>Adds a unit to the active agency's structure, under <paramref name="ParentId"/> or at the top (roadmap 1.3). Returns its id.</summary>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record CreateOrgUnitCommand(string Name, string? Code, OrgUnitKind Kind, string? TypeLabel, Guid? ParentId) : IRequest<Guid>;

/// <summary>
/// Renames, recodes, re-kinds or moves one of the agency's units (roadmap 1.3). <paramref name="ExpectedVersion"/> is the
/// version the editor loaded; returns the new one.
/// </summary>
/// <param name="ConfirmRestrictedAccess">Confirms the access a move gives (roadmap 1.3R, R10): under a unit a module is limited
/// to, its people and those of the units beneath it use that module. Without it such a move is refused
/// (<see cref="ConfirmationRequiredException"/>).</param>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record UpdateOrgUnitCommand(
    Guid UnitId, string Name, string? Code, OrgUnitKind Kind, string? TypeLabel, Guid? ParentId, long ExpectedVersion,
    bool ConfirmRestrictedAccess = false) : IRequest<long>;

/// <summary>Deactivates a unit; refused while a unit beneath it is active or someone is, or will be, assigned to it.</summary>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record DeactivateOrgUnitCommand(Guid UnitId) : IRequest;

/// <summary>Reactivates a unit; refused while the unit above it is inactive.</summary>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record ReactivateOrgUnitCommand(Guid UnitId) : IRequest;

/// <summary>
/// Creates the default investigative units (crimes against persons, property crimes, juvenile, narcotics, traffic
/// investigations, patrol follow-up) at the top of the structure when the agency has no units yet (roadmap 1.3).
/// Returns how many it created: none for an agency that already has units.
/// </summary>
[RequiresPermission(Permissions.AdminOrg)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record SeedDefaultOrgUnitsCommand : IRequest<int>;

public sealed class CreateOrgUnitValidator : AbstractValidator<CreateOrgUnitCommand>
{
    public CreateOrgUnitValidator()
    {
        RuleFor(c => c.Name).NotEmpty().MaximumLength(OrgUnit.NameMaxLength);
        RuleFor(c => c.Code).MaximumLength(OrgUnit.CodeMaxLength);
        RuleFor(c => c.TypeLabel).MaximumLength(OrgUnit.TypeLabelMaxLength);
        RuleFor(c => c.Kind).IsInEnum();
    }
}

public sealed class UpdateOrgUnitValidator : AbstractValidator<UpdateOrgUnitCommand>
{
    public UpdateOrgUnitValidator()
    {
        RuleFor(c => c.UnitId).NotEmpty();
        RuleFor(c => c.Name).NotEmpty().MaximumLength(OrgUnit.NameMaxLength);
        RuleFor(c => c.Code).MaximumLength(OrgUnit.CodeMaxLength);
        RuleFor(c => c.TypeLabel).MaximumLength(OrgUnit.TypeLabelMaxLength);
        RuleFor(c => c.Kind).IsInEnum();
        RuleFor(c => c.ParentId).NotEqual(c => c.UnitId).WithMessage("A unit cannot be placed under itself.");
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

/// <summary>Rules the unit handlers share: the agency's units, uniqueness of names and codes, and the cache.</summary>
internal static class OrgUnitRules
{
    internal const string ChangedMeanwhile = "Someone else changed this unit at the same time. Reload the units and try again.";

    public static Guid RequireAgency(ITenantProvider tenant)
    {
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Choose an agency before changing its structure.");
        return agencyId;
    }

    /// <summary>The agency's unit, or "Unit record not found."; the agency is named because units are per agency.</summary>
    public static async Task<OrgUnit> FindAsync(IApplicationDbContext db, Guid agencyId, Guid unitId, CancellationToken cancellationToken)
        => await db.OrgUnits.FirstOrDefaultAsync(u => u.Id == unitId && u.AgencyId == agencyId, cancellationToken)
           ?? throw new InvalidOperationException("Unit record not found.");

    public static async Task EnsureUniqueAsync(
        IApplicationDbContext db, Guid agencyId, Guid? unitId, Guid? parentId, string name, string? code, CancellationToken cancellationToken)
    {
        var trimmedName = name.Trim();
        var siblings = await db.OrgUnits
            .Where(u => u.AgencyId == agencyId && u.IsActive && u.ParentId == parentId && u.Id != unitId)
            .Select(u => u.Name)
            .ToListAsync(cancellationToken);
        if (siblings.Any(n => string.Equals(n, trimmedName, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("unit.name-taken", $"There is already a unit called {trimmedName} at this level.");

        if (string.IsNullOrWhiteSpace(code))
            return;
        var trimmedCode = code.Trim();
        var codes = await db.OrgUnits
            .Where(u => u.AgencyId == agencyId && u.IsActive && u.Code != null && u.Id != unitId)
            .Select(u => u.Code!)
            .ToListAsync(cancellationToken);
        if (codes.Any(c => string.Equals(c, trimmedCode, StringComparison.OrdinalIgnoreCase)))
            throw new DomainException("unit.code-taken", $"The code {trimmedCode} is already used by another unit.");
    }

    /// <summary>Whether <paramref name="userId"/> has a current or future, not cancelled, assignment to any of the units.</summary>
    public static async Task<bool> IsAssignedToAnyAsync(
        IApplicationDbContext db, Guid agencyId, Guid userId, IReadOnlySet<Guid> unitIds, DateOnly today, CancellationToken cancellationToken)
    {
        var personnel = await db.Personnel.AsNoTracking()
            .FirstOrDefaultAsync(p => p.AgencyId == agencyId && p.UserId == userId, cancellationToken);
        return personnel is not null && personnel.Assignments
            .Any(a => unitIds.Contains(a.UnitId) && !a.IsCancelled && (a.EndsOn is null || a.EndsOn >= today));
    }

    /// <summary>
    /// The units whose members would newly reach <paramref name="unit"/> by its move under <paramref name="parent"/>: the
    /// units the move newly places above it (unit scope covers a unit's subtree), and, for each of those that is a
    /// division or a top-level unit, everything beneath it (division scope, as <c>UserOrganizationResolver.DivisionOf</c>
    /// finds a user's division). Units already above it before the move are left out: their members' reach does not
    /// change. A superset where divisions nest, which fails closed.
    /// </summary>
    public static async Task<IReadOnlyCollection<Guid>> NewlyReachingAsync(
        IApplicationDbContext db, Guid agencyId, OrgUnit unit, OrgUnit parent, CancellationToken cancellationToken)
    {
        var above = unit.AncestorsAndSelf().Where(id => id != unit.Id).ToHashSet();
        var newlyAbove = parent.AncestorsAndSelf().Where(id => !above.Contains(id)).ToList();
        if (newlyAbove.Count == 0)
            return [];

        var chain = await db.OrgUnits.AsNoTracking()
            .Where(u => u.AgencyId == agencyId && newlyAbove.Contains(u.Id))
            .Select(u => new { u.Kind, u.ParentId, u.Path })
            .ToListAsync(cancellationToken);
        var reaching = newlyAbove.ToHashSet();
        foreach (var division in chain.Where(u => u.Kind == OrgUnitKind.Division || u.ParentId is null))
        {
            var prefix = division.Path;
            reaching.UnionWith(await db.OrgUnits.AsNoTracking()
                .Where(u => u.AgencyId == agencyId && u.Path.StartsWith(prefix))
                .Select(u => u.Id)
                .ToListAsync(cancellationToken));
        }
        return reaching;
    }

    public static async Task<bool> HasCurrentOrFutureAssignmentsAsync(
        IApplicationDbContext db, Guid agencyId, Guid unitId, DateOnly today, CancellationToken cancellationToken)
    {
        var personnel = await db.Personnel.Where(p => p.AgencyId == agencyId).ToListAsync(cancellationToken);
        return personnel.SelectMany(p => p.Assignments)
            .Any(a => a.UnitId == unitId && !a.IsCancelled && (a.EndsOn is null || a.EndsOn >= today));
    }
}

public sealed class CreateOrgUnitHandler(IApplicationDbContext db, ITenantProvider tenant, IUserOrganization organization)
    : IRequestHandler<CreateOrgUnitCommand, Guid>
{
    public async Task<Guid> Handle(CreateOrgUnitCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var parent = request.ParentId is { } parentId ? await OrgUnitRules.FindAsync(db, agencyId, parentId, cancellationToken) : null;
        await OrgUnitRules.EnsureUniqueAsync(db, agencyId, null, parent?.Id, request.Name, request.Code, cancellationToken);

        var unit = OrgUnit.Create(tenant.GetJurisdictionId(), agencyId, request.Name, request.Code, request.Kind, request.TypeLabel, parent);
        db.OrgUnits.Add(unit);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            organization.Invalidate(agencyId);
        }
        return unit.Id;
    }
}

public sealed class UpdateOrgUnitHandler(
    IApplicationDbContext db, ITenantProvider tenant, IUserOrganization organization, IAgencyRolePermissions roles, IAgencyModules modules)
    : IRequestHandler<UpdateOrgUnitCommand, long>
{
    public async Task<long> Handle(UpdateOrgUnitCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var unit = await OrgUnitRules.FindAsync(db, agencyId, request.UnitId, cancellationToken);
        if (unit.Version != request.ExpectedVersion)
            throw new InvalidOperationException(OrgUnitRules.ChangedMeanwhile);

        var parent = request.ParentId is { } parentId ? await OrgUnitRules.FindAsync(db, agencyId, parentId, cancellationToken) : null;
        await OrgUnitRules.EnsureUniqueAsync(db, agencyId, unit.Id, parent?.Id, request.Name, request.Code, cancellationToken);

        var moved = parent?.Id != unit.ParentId;
        var path = unit.Path;
        var descendants = moved || request.Kind != unit.Kind
            ? await db.OrgUnits
                .Where(u => u.AgencyId == agencyId && u.Path.StartsWith(path) && u.Id != unit.Id)
                .ToListAsync(cancellationToken)
            : [];

        // Separation of duties (D27): moving a unit, or changing whether it is a division, changes what its members can
        // reach (modules limited to units, and unit and division scopes), so nobody may do it to a unit they are, or will
        // be, assigned to, or to one above such a unit; nor move a unit where it would come within their own unit or
        // division scope.
        if (moved || request.Kind != unit.Kind)
        {
            var affected = descendants.Select(d => d.Id).Append(unit.Id).ToHashSet();
            if (moved && parent is not null)
                affected.UnionWith(await OrgUnitRules.NewlyReachingAsync(db, agencyId, unit, parent, cancellationToken));
            if (await OrgUnitRules.IsAssignedToAnyAsync(db, agencyId, tenant.GetUserId(), affected, organization.TodayIn(agencyId), cancellationToken))
                throw new UnauthorizedAccessException(
                    "You are assigned to this unit or a unit beneath it, or the move would bring it within your own unit or division, so someone else must move it or change its kind.");
        }

        unit.Update(request.Name, request.Code, request.Kind, request.TypeLabel);
        if (moved)
        {
            var opened = parent is null
                ? []
                : StructureConfirmation.ForPlace(
                    roles, modules, agencyId, parent.AncestorsAndSelf().ToHashSet(), unit.AncestorsAndSelf().ToHashSet(), maybeElsewhere: true);
            var previousParent = unit.ParentId is { } oldParentId
                ? await db.OrgUnits.AsNoTracking().Where(u => u.Id == oldParentId).Select(u => u.Name).FirstOrDefaultAsync(cancellationToken)
                : null;
            unit.MoveTo(parent, descendants, previousParent, opened);

            // Asked last, once nothing else refuses the move, and before anything is saved (1.3R, R10).
            await RestrictedAccessConfirmation.RequireAsync(db, agencyId, opened, request.ConfirmRestrictedAccess, cancellationToken);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException(OrgUnitRules.ChangedMeanwhile, ex);
        }
        finally
        {
            organization.Invalidate(agencyId);
        }
        return unit.Version;
    }
}

public sealed class DeactivateOrgUnitHandler(IApplicationDbContext db, ITenantProvider tenant, IUserOrganization organization)
    : IRequestHandler<DeactivateOrgUnitCommand>
{
    public async Task Handle(DeactivateOrgUnitCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var unit = await OrgUnitRules.FindAsync(db, agencyId, request.UnitId, cancellationToken);
        var hasActiveChildren = await db.OrgUnits.AnyAsync(u => u.AgencyId == agencyId && u.ParentId == unit.Id && u.IsActive, cancellationToken);
        var assigned = await OrgUnitRules.HasCurrentOrFutureAssignmentsAsync(db, agencyId, unit.Id, organization.TodayIn(agencyId), cancellationToken);

        // A module limited to this unit would silently vanish for everyone once the unit is inactive.
        var limits = await db.AgencyModules.AsNoTracking()
            .Where(m => m.AgencyId == agencyId && m.LimitedToUnits != null)
            .Select(m => new { m.ModuleKey, m.LimitedToUnits })
            .ToListAsync(cancellationToken);
        if (limits.FirstOrDefault(m => m.LimitedToUnits!.Contains(unit.Id.ToString("N"), StringComparison.Ordinal)) is { } limited)
            throw new DomainException("unit.module-limit",
                $"The {ModuleCatalog.Find(limited.ModuleKey)?.Name ?? limited.ModuleKey} module is limited to this unit. Change or lift that limit first.");

        unit.Deactivate(hasActiveChildren, assigned);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            organization.Invalidate(agencyId);
        }
    }
}

public sealed class ReactivateOrgUnitHandler(IApplicationDbContext db, ITenantProvider tenant, IUserOrganization organization)
    : IRequestHandler<ReactivateOrgUnitCommand>
{
    public async Task Handle(ReactivateOrgUnitCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        var unit = await OrgUnitRules.FindAsync(db, agencyId, request.UnitId, cancellationToken);
        var parent = unit.ParentId is { } parentId ? await OrgUnitRules.FindAsync(db, agencyId, parentId, cancellationToken) : null;
        await OrgUnitRules.EnsureUniqueAsync(db, agencyId, unit.Id, unit.ParentId, unit.Name, unit.Code, cancellationToken);

        unit.Reactivate(parent);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            organization.Invalidate(agencyId);
        }
    }
}

public sealed class SeedDefaultOrgUnitsHandler(IApplicationDbContext db, ITenantProvider tenant, IUserOrganization organization)
    : IRequestHandler<SeedDefaultOrgUnitsCommand, int>
{
    /// <summary>The investigative units a new agency starts with: the former default <c>InvestigativeUnit</c> picklist.</summary>
    internal static readonly IReadOnlyList<(string Code, string Name)> Defaults =
    [
        ("CrimesAgainstPersons", "Crimes Against Persons"),
        ("PropertyCrimes",       "Property Crimes"),
        ("Juvenile",             "Juvenile"),
        ("Narcotics",            "Narcotics"),
        ("TrafficInvestigations","Traffic Investigations"),
        ("PatrolFollowUp",       "Patrol Follow-up"),
    ];

    public async Task<int> Handle(SeedDefaultOrgUnitsCommand request, CancellationToken cancellationToken)
    {
        var agencyId = OrgUnitRules.RequireAgency(tenant);
        if (await db.OrgUnits.AnyAsync(u => u.AgencyId == agencyId, cancellationToken))
            return 0;

        var jurisdictionId = tenant.GetJurisdictionId();
        foreach (var (code, name) in Defaults)
            db.OrgUnits.Add(OrgUnit.Create(jurisdictionId, agencyId, name, code, OrgUnitKind.Unit, null, parent: null));

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        finally
        {
            organization.Invalidate(agencyId);
        }
        return Defaults.Count;
    }
}
