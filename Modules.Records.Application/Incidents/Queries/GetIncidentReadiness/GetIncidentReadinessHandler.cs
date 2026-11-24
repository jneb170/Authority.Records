using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentReadiness;

public sealed class GetIncidentReadinessHandler : IRequestHandler<GetIncidentReadinessQuery, IncidentReadinessDto>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetIncidentReadinessHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IncidentReadinessDto> Handle(GetIncidentReadinessQuery request, CancellationToken cancellationToken)
    {
        await AgencyRecordAccess.EnsureCanAccessOwnerAsync(
            _dbContext, NarrativeOwnerTypes.Incident, request.IncidentId, cancellationToken);

        var incident = await _dbContext.Incidents
            .AsNoTracking()
            .FirstOrDefaultAsync(i =>
                i.Id == request.IncidentId &&
                i.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken)
            ?? throw new InvalidOperationException("Incident not found.");

        var missing = await IncidentReportReadiness.GetMissingAsync(_dbContext, incident, cancellationToken);
        return new IncidentReadinessDto(missing, IncidentReportRequirements.JoinLabels(missing));
    }
}
