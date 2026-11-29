using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.ModuleAccess.Queries.GetAgencyModules;

/// <summary>Every module, with whether the active agency uses it (roadmap 1.3, "Modules switched off").</summary>
[RequiresPermission(Permissions.AdminRoles)]
[Audited(AuditKind.Admin)]
public sealed record GetAgencyModulesQuery : IRequest<IReadOnlyList<AgencyModuleDto>>;

/// <summary>
/// One module as the agency has it. <see cref="IsSwitchedOn"/> is the agency's own choice; <see cref="IsEnabled"/>
/// also counts the modules it depends on, and is what decides access. <see cref="Version"/> is what
/// <c>SetAgencyModuleCommand</c> expects back, so a save does not overwrite a change someone else made; 0 for a
/// module never changed. <see cref="LimitedToUnitIds"/> is null when the module is not limited to units, and empty when
/// it is limited to no unit (hidden from everyone).
/// </summary>
public sealed record AgencyModuleDto(
    string Key,
    string Name,
    string Description,
    bool Switchable,
    IReadOnlyList<string> DependsOn,
    IReadOnlyList<string> Permissions,
    bool IsSwitchedOn,
    bool IsEnabled,
    long Version,
    IReadOnlyList<Guid>? LimitedToUnitIds = null);

public sealed class GetAgencyModulesHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetAgencyModulesQuery, IReadOnlyList<AgencyModuleDto>>
{
    public async Task<IReadOnlyList<AgencyModuleDto>> Handle(GetAgencyModulesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = tenant.GetAgencyId();
        var stored = await db.AgencyModules
            .AsNoTracking()
            .Where(m => m.AgencyId == agencyId)
            .ToDictionaryAsync(m => m.ModuleKey, StringComparer.Ordinal, cancellationToken);

        // As the resolver reads them: only a switchable module can be off, and one never chosen takes its default.
        bool SwitchedOn(ModuleInfo module)
            => module.IsSwitchedOn(stored.TryGetValue(module.Key, out var row) ? row.IsEnabled : null);

        var switchedOn = ModuleCatalog.All.ToDictionary(m => m.Key, SwitchedOn, StringComparer.Ordinal);

        return ModuleCatalog.All.Select(module => new AgencyModuleDto(
            module.Key,
            module.Name,
            module.Description,
            module.Switchable,
            module.DependsOn,
            Permissions.Agency.Where(p => ModuleCatalog.ForPermission(p)?.Key == module.Key).ToArray(),
            switchedOn[module.Key],
            switchedOn[module.Key] && ModuleCatalog.DependenciesOf(module.Key).All(d => switchedOn[d]),
            stored.TryGetValue(module.Key, out var row) ? row.Version : 0,
            module.Switchable && stored.TryGetValue(module.Key, out var limited) && limited.LimitedToUnitIds is { } units
                ? units.Order().ToArray()
                : null)).ToList();
    }
}
