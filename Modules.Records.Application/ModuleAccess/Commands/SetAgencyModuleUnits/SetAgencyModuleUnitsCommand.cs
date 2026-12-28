using FluentValidation;
using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ModuleAccess.Commands.SetAgencyModuleUnits;

/// <summary>
/// Limits one of the active agency's modules to members of <paramref name="UnitIds"/> and the units beneath them, or,
/// with <paramref name="Limited"/> false, lifts the limit (roadmap 1.3, "Modules restricted to units"). Anyone outside
/// those units holds none of the module's permissions, so its pages, links, requests and routes go for them. Limited
/// to no unit, the module is hidden from everyone. Only switchable modules can be limited, so administration can never
/// be. Returns the module's new version.
/// </summary>
/// <param name="ConfirmRestrictedAccess">Confirms the access a wider limit, or none, gives (roadmap 1.3R, R10); without it such a
/// change is refused (<see cref="ConfirmationRequiredException"/>). A limit that only narrows needs none.</param>
[RequiresPermission(Permissions.AdminRoles)]
[PrivilegedFunction]
[Audited(AuditKind.Admin)]
public sealed record SetAgencyModuleUnitsCommand(
    string ModuleKey, bool Limited, IReadOnlyList<Guid> UnitIds, long ExpectedVersion,
    bool ConfirmRestrictedAccess = false) : IRequest<long>;

public sealed class SetAgencyModuleUnitsValidator : AbstractValidator<SetAgencyModuleUnitsCommand>
{
    public SetAgencyModuleUnitsValidator()
    {
        RuleFor(c => c.ModuleKey)
            .Must(k => ModuleCatalog.Find(k) is not null)
            .WithMessage(c => $"\"{c.ModuleKey}\" is not a module.");

        RuleFor(c => c.ModuleKey)
            .Must(k => ModuleCatalog.Find(k) is not { Switchable: false })
            .When(c => c.Limited)
            .WithMessage(c => $"{ModuleCatalog.Find(c.ModuleKey)?.Name} is a core module and cannot be limited to units.");

        RuleFor(c => c.UnitIds).NotNull();
        RuleFor(c => c.UnitIds)
            .Must(ids => ids.Count == 0)
            .When(c => !c.Limited && c.UnitIds is not null)
            .WithMessage("Name units only when limiting the module.");
        RuleFor(c => c.UnitIds.Count).LessThanOrEqualTo(100).When(c => c.UnitIds is not null);
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class SetAgencyModuleUnitsHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyModules modules,
    IAgencyRolePermissions roles,
    LastAdministratorRule administrators) : IRequestHandler<SetAgencyModuleUnitsCommand, long>
{
    public async Task<long> Handle(SetAgencyModuleUnitsCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Choose an agency before changing its modules.");

        var unitIds = request.UnitIds.Distinct().ToList();
        if (unitIds.Count > 0)
        {
            var active = await db.OrgUnits
                .Where(u => u.AgencyId == agencyId && u.IsActive && unitIds.Contains(u.Id))
                .CountAsync(cancellationToken);
            if (active != unitIds.Count)
                throw new InvalidOperationException("Limit a module only to active units of the agency.");
        }

        // One module change at a time: what one opens depends on the modules beside it.
        await using var serialized = await administrators.EnterAsync(agencyId, cancellationToken);
        var row = await db.AgencyModules
            .FirstOrDefaultAsync(m => m.AgencyId == agencyId && m.ModuleKey == request.ModuleKey, cancellationToken);
        if ((row?.Version ?? 0) != request.ExpectedVersion)
            throw new InvalidOperationException(SetAgencyModule.SetAgencyModuleHandler.ChangedMeanwhile);

        if (row is null)
        {
            // A module never changed is unlimited; lifting a limit it does not have changes nothing.
            if (!request.Limited)
                return 0;
            row = AgencyModule.Create(jurisdictionId, agencyId, request.ModuleKey);
            db.AgencyModules.Add(row);
        }

        // Lifting the limit, or naming a unit outside it, opens the module to people it was closed to, now or when it is
        // switched on again (1.3R, R10).
        var confirmed = await RestrictedAccessConfirmation.RequireAsync(db, agencyId,
            StructureConfirmation.ForLimit(roles, modules, agencyId, request.ModuleKey,
                row.LimitedToUnitIds, request.Limited ? unitIds.ToHashSet() : null,
                await StructureConfirmation.PlacesAsync(db, agencyId, cancellationToken)),
            request.ConfirmRestrictedAccess, cancellationToken);
        row.LimitToUnits(request.Limited ? unitIds : null, confirmed);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            throw new InvalidOperationException(SetAgencyModule.SetAgencyModuleHandler.ChangedMeanwhile, ex);
        }
        catch (DbUpdateException ex) when (request.ExpectedVersion == 0)
        {
            // Lost a race only if another save created the row (the unique index) first; any other failure stays itself.
            var createdMeanwhile = await db.AgencyModules
                .AsNoTracking()
                .AnyAsync(m => m.AgencyId == agencyId && m.ModuleKey == request.ModuleKey && m.Id != row.Id, cancellationToken);
            if (createdMeanwhile)
                throw new InvalidOperationException(SetAgencyModule.SetAgencyModuleHandler.ChangedMeanwhile, ex);
            throw;
        }
        finally
        {
            modules.Invalidate(agencyId);
        }

        return row.Version;
    }
}
