using Modules.Records.Application.Admin;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Configurations.Queries.GetAgencyConfiguration;

public sealed class GetAgencyConfigurationHandler
    : IRequestHandler<GetAgencyConfigurationQuery, AgencyConfigurationDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetAgencyConfigurationHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<AgencyConfigurationDto?> Handle(
        GetAgencyConfigurationQuery request, CancellationToken cancellationToken)
    {
        // An audit setting is read only with audit.manage, through GetAuditSettingsQuery (roadmap 1.4, D20): whether removing
        // the agency's access entries is suspended would tell a reader being looked into that someone looks.
        if (AuditSettings.Keys.Contains(request.Key))
            return null;

        var agencyId = _tenantProvider.GetAgencyId();

        return await _dbContext.AgencyConfigurations
            .AsNoTracking()
            .Where(c => c.AgencyId == agencyId && c.Key == request.Key)
            .Select(c => new AgencyConfigurationDto(c.Id, c.Key, c.Value, c.ModifiedAt))
            .FirstOrDefaultAsync(cancellationToken);
    }
}
