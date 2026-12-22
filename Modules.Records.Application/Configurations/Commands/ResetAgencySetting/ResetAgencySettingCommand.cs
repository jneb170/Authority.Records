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
/// Returns a setting to its recommended default (roadmap 1.26) by removing the agency's stored value, so the agency
/// follows the default from then on, including when a later release changes it. A required setting can't be reset.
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
            .WithMessage(x => $"{x.Key} is kept by the application and can't be reset by hand.");

        RuleFor(x => x.Key)
            .Must(key => SettingsCatalog.Find(key)?.Scope != SettingScope.Audit)
            .WithMessage(x => SettingWrites.AuditSettingRefusal(x.Key));

        RuleFor(x => x.Key)
            .Must(key => !SettingWrites.IsTheRegions(key))
            .WithMessage(x => SettingWrites.RegionSettingRefusal(x.Key));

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
        var config = await _dbContext.AgencyConfigurations
            .FirstOrDefaultAsync(c => c.AgencyId == agencyId && c.Key == request.Key, cancellationToken);

        // Already on the default.
        if (config is null)
            return;

        config.SoftDelete(_tenantProvider.GetUserId());
        await _dbContext.SaveChangesAsync(cancellationToken);
    }
}
