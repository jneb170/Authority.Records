using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Roles;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;

public sealed class DeleteAgencyConfigurationHandler : IRequestHandler<DeleteAgencyConfigurationCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyRolePermissions _agencyRoles;
    private readonly ICurrentUserContext? _currentUser;
    private readonly IAgencyModules? _modules;
    private readonly LastAdministratorRule? _administrators;

    public DeleteAgencyConfigurationHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyRolePermissions agencyRoles,
        ICurrentUserContext? currentUser = null, IAgencyModules? modules = null, LastAdministratorRule? administrators = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _agencyRoles = agencyRoles;
        _currentUser = currentUser;
        _modules = modules;
        _administrators = administrators;
    }

    public async Task Handle(DeleteAgencyConfigurationCommand request, CancellationToken cancellationToken)
    {
        // A delete resets a declared setting to its default, so it needs the setting's own permission, as the reset does.
        var definition = SettingsCatalog.Find(request.Key);
        if (definition is not null)
            SetAgencyConfigurationHandler.EnsureMayChange(definition, _currentUser);

        var agencyId = _tenantProvider.GetAgencyId();
        await using var serialized = definition is null
            ? null
            : await SetAgencyConfigurationHandler.SerializeMoveAsync(definition, _administrators, agencyId, cancellationToken);
        // This request carries no confirmation (roadmap 1.3R, R10), so a delete that needs one is refused: the reset asks it.
        if (definition is not null)
            await SetAgencyConfigurationHandler.EnsureMayResetAsync(
                _dbContext, definition, _currentUser, _agencyRoles, _modules, agencyId, confirmRestrictedAccess: false, cancellationToken);
        var userId = _tenantProvider.GetUserId();
        // Roadmap 1.11, D27: a delete is a reset, and going back to a looser default waits like any other loosening.
        if (SettingsCatalog.Find(request.Key) is { Loosening: not null } delayed)
        {
            await SettingWaits.SaveAsync(
                _dbContext, _tenantProvider.GetJurisdictionId(), agencyId, userId, delayed, value: null, cancellationToken);
            return;
        }

        var config = await _dbContext.AgencyConfigurations
            .FirstOrDefaultAsync(c => c.AgencyId == agencyId && c.Key == request.Key, cancellationToken);

        if (config is null)
            return;

        config.SoftDelete(userId);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
