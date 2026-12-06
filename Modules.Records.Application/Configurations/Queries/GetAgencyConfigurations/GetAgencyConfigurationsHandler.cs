using Modules.Records.Application.Admin;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Queries.GetAgencyConfigurations;

public sealed class GetAgencyConfigurationsHandler
    : IRequestHandler<GetAgencyConfigurationsQuery, IReadOnlyList<AgencyConfigurationDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetAgencyConfigurationsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<AgencyConfigurationDto>> Handle(
        GetAgencyConfigurationsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = _tenantProvider.GetAgencyId();
        // Not the audit settings: they are read only with audit.manage, through GetAuditSettingsQuery (roadmap 1.4, D20).
        var auditKeys = AuditSettings.Keys.ToList();

        return await _dbContext.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && !auditKeys.Contains(c.Key))
            .OrderBy(c => c.Key)
            .Select(c => new AgencyConfigurationDto(c.Id, c.Key, c.Value, c.ModifiedAt))
            .ToListAsync(cancellationToken);
    }
}
