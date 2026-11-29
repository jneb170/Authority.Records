using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;

/// <summary>
/// Switches one module on or off for the active agency (roadmap 1.3). Switched off, every permission of the module,
/// and of the modules that depend on it, is held by nobody in the agency until it is switched on again; nothing is
/// deleted. <paramref name="ExpectedVersion"/> is the <c>Version</c> the editor loaded; returns the new one.
/// </summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record SetAgencyModuleCommand(string ModuleKey, bool Enabled, long ExpectedVersion) : IRequest<long>;

public sealed class SetAgencyModuleValidator : AbstractValidator<SetAgencyModuleCommand>
{
    public SetAgencyModuleValidator()
    {
        RuleFor(c => c.ModuleKey)
            .Must(k => ModuleCatalog.Find(k) is not null)
            .WithMessage(c => $"\"{c.ModuleKey}\" is not a module.");

        RuleFor(c => c.ModuleKey)
            .Must(k => ModuleCatalog.Find(k) is not { Switchable: false })
            .When(c => !c.Enabled)
            .WithMessage(c => $"{ModuleCatalog.Find(c.ModuleKey)?.Name} is a core module and cannot be switched off.");

        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0);
    }
}

public sealed class SetAgencyModuleHandler(
    IApplicationDbContext db,
    ITenantProvider tenant,
    IAgencyModules modules) : IRequestHandler<SetAgencyModuleCommand, long>
{
    internal const string ChangedMeanwhile =
        "Someone else changed this module at the same time. Reload the modules and try again.";

    public async Task<long> Handle(SetAgencyModuleCommand request, CancellationToken cancellationToken)
    {
        var jurisdictionId = tenant.GetJurisdictionId();
        var agencyId = tenant.GetAgencyId();
        if (agencyId == Guid.Empty)
            throw new InvalidOperationException("Choose an agency before changing its modules.");

        var row = await db.AgencyModules
            .FirstOrDefaultAsync(m => m.AgencyId == agencyId && m.ModuleKey == request.ModuleKey, cancellationToken);
        if ((row?.Version ?? 0) != request.ExpectedVersion)
            throw new InvalidOperationException(ChangedMeanwhile);

        if (row is null)
        {
            // A module never changed is as the catalogue has it (on, or off for one that is off until switched on);
            // asking for that changes nothing and needs no row.
            var onByDefault = ModuleCatalog.Find(request.ModuleKey)?.OnByDefault ?? true;
            if (request.Enabled == onByDefault)
                return 0;
            row = AgencyModule.Create(jurisdictionId, agencyId, request.ModuleKey, onByDefault);
            db.AgencyModules.Add(row);
        }

        row.SetEnabled(request.Enabled);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            // Lost a race: another save changed the row first.
            throw new InvalidOperationException(ChangedMeanwhile, ex);
        }
        catch (DbUpdateException ex) when (request.ExpectedVersion == 0)
        {
            // Lost a race only if another save created the row (the unique index) first; any other failure stays itself.
            var createdMeanwhile = await db.AgencyModules
                .AsNoTracking()
                .AnyAsync(m => m.AgencyId == agencyId && m.ModuleKey == request.ModuleKey && m.Id != row.Id, cancellationToken);
            if (!createdMeanwhile)
                throw;
            throw new InvalidOperationException(ChangedMeanwhile, ex);
        }
        finally
        {
            modules.Invalidate(agencyId);
        }

        return row.Version;
    }
}
