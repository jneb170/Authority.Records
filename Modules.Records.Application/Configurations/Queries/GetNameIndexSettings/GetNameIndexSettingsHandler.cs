using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Configurations.Queries.GetNameIndexSettings;

public sealed class GetNameIndexSettingsHandler : IRequestHandler<GetNameIndexSettingsQuery, NameIndexSettingsDto>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetNameIndexSettingsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<NameIndexSettingsDto> Handle(GetNameIndexSettingsQuery request, CancellationToken cancellationToken)
    {
        var settings = await AgencySettings.ReadAsync(_dbContext, _tenantProvider.GetAgencyId(), cancellationToken);
        return new NameIndexSettingsDto(
            settings.Effective(ConfigurationKeys.AutoLinkNamesOnDefinitiveIdentifier) == AttachmentSettingValues.On);
    }
}
