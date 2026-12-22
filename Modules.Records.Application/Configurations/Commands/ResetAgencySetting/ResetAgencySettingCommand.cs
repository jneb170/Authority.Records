using Modules.Records.Application.Abstractions.Audit;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Configurations.Validators;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Commands.ResetAgencySetting;

/// <summary>
/// Returns a setting to what the agency has without a value of its own, its region's value or else the recommended default
/// (roadmaps 1.26 and 3.11), by removing the stored value, so the agency follows that from then on, including when the region
/// or a later release changes it. A required setting can't be reset.
/// Audited as a reset, with the value it had.
/// </summary>
[RequiresPermission(Permissions.AdminConfig)]
[Audited(AuditKind.Admin)]
public sealed record ResetAgencySettingCommand(string Key) : IRequest;

public sealed class ResetAgencySettingCommandValidator : AbstractValidator<ResetAgencySettingCommand>
{
    public ResetAgencySettingCommandValidator()
    {
        RuleFor(x => x.Key)
            .Must(key => SettingsCatalog.Find(key) is not null)
            .WithMessage(x => $"{x.Key} is not a setting.");

        RuleFor(x => x.Key)
            .Must(key => SettingsCatalog.Find(key)?.Scope != SettingScope.System)
            .WithMessage(x => SettingWrites.SystemSettingRefusal(x.Key));

        RuleFor(x => x.Key)
            .Must(key => SettingsCatalog.Find(key)?.Scope != SettingScope.Audit)
            .WithMessage(x => SettingWrites.AuditSettingRefusal(x.Key));

        RuleFor(x => x.Key)
            .Must(key => !SettingWrites.IsNotTheAgencys(key))
            .WithMessage(x => SettingWrites.NotTheAgencysRefusal(x.Key));

        RuleFor(x => x.Key)
            .Must(key => !SettingsCatalog.RequiredKeys.Contains(key))
            .WithMessage(x => $"{x.Key} is a required setting and can't be deleted. Change its value instead.");
    }
}

public sealed class ResetAgencySettingHandler : IRequestHandler<ResetAgencySettingCommand>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext? _currentUser;

    public ResetAgencySettingHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext? currentUser = null)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task Handle(ResetAgencySettingCommand request, CancellationToken cancellationToken)
    {
        SetAgencyConfigurationHandler.EnsureMayChange(SettingsCatalog.Get(request.Key), _currentUser);

        var agencyId = _tenantProvider.GetAgencyId();
        await SetAgencyConfigurationHandler.EnsureMayResetAsync(_dbContext, SettingsCatalog.Get(request.Key), _currentUser, agencyId, cancellationToken);
        // Roadmap 1.11, D27: going back to a looser default waits like any other loosening.
        if (SettingsCatalog.Get(request.Key) is { Loosening: not null } delayed)
        {
            await SettingWaits.SaveAsync(
                _dbContext, _tenantProvider.GetJurisdictionId(), agencyId, _tenantProvider.GetUserId(), delayed, value: null, cancellationToken);
            return;
        }

        var config = await _dbContext.AgencyConfigurations
            .FirstOrDefaultAsync(c => c.AgencyId == agencyId && c.Key == request.Key, cancellationToken);

        // Already on the default.
        if (config is null)
            return;

        config.SoftDelete(_tenantProvider.GetUserId());
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
