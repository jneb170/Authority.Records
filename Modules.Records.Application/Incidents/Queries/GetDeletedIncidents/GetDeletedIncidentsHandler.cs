using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetDeletedIncidents;

public sealed class GetDeletedIncidentsHandler
    : IRequestHandler<GetDeletedIncidentsQuery, IReadOnlyList<IncidentDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetDeletedIncidentsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<IncidentDto>> Handle(
        GetDeletedIncidentsQuery request,
        CancellationToken cancellationToken)
    {
        // Soft-deleted incidents stay in the read model with IsDeleted = true.
        var items = await _dbContext.IncidentReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(i => i.JurisdictionId == request.JurisdictionId && i.IsDeleted)
            .OrderByDescending(i => i.UpdatedAtUtc)
            .ToListAsync(cancellationToken);

        return items.Select(rm => rm.ToDto(_dbContext.Access)).ToList();
    }
}
