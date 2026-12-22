using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;

public sealed class DeleteAgencyConfigurationHandler : IRequestHandler<DeleteAgencyConfigurationCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext? _currentUser;

    public DeleteAgencyConfigurationHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task Handle(DeleteAgencyConfigurationCommand request, CancellationToken cancellationToken)
    {
        // A delete resets a declared setting to its default, so it needs the setting's own permission, as the reset does.
        if (SettingsCatalog.Find(request.Key) is { } definition)
            SetAgencyConfigurationHandler.EnsureMayChange(definition, _currentUser);

        var agencyId = _tenantProvider.GetAgencyId();
        if (SettingsCatalog.Find(request.Key) is { } declared)
            await SetAgencyConfigurationHandler.EnsureMayResetAsync(_dbContext, declared, _currentUser, agencyId, cancellationToken);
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
