using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationsByIncident;

public sealed class GetCitationsByIncidentHandler
    : IRequestHandler<GetCitationsByIncidentQuery, IReadOnlyList<CitationDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetCitationsByIncidentHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<CitationDto>> Handle(
        GetCitationsByIncidentQuery request,
        CancellationToken cancellationToken)
    {
        // The incident's related records only for a reader who can see the incident: another agency's, a deleted one
        // (roadmap 1.3, D30) or one the reader cannot read is not found, and nothing hangs off it.
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, InvolvementOwnerTypes.Incident, request.IncidentId, cancellationToken))
            return [];

        var citationIds = await _dbContext.IncidentCitationLinkReadModels
            .AsNoTracking()
            .Where(l => l.IncidentId == request.IncidentId)
            .Select(l => l.CitationId)
            .ToListAsync(cancellationToken);

        var results = await _dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(c => citationIds.Contains(c.Id))
            .ToListAsync(cancellationToken);

        return await CitationDtoMapper.ToDtosAsync(results, _dbContext, cancellationToken);
    }
}
