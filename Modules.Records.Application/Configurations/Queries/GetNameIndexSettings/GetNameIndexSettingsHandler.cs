using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;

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
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        var enabled = await _dbContext.JurisdictionConfigurations
            .AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId)
            .Select(c => c.AutoLinkNamesOnDefinitiveIdentifier)
            .FirstOrDefaultAsync(cancellationToken);

        return new NameIndexSettingsDto(enabled);
    }
}
