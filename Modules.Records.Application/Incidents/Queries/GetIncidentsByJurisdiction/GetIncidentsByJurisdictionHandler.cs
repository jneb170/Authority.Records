using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.GetIncidentsByJurisdiction;

public sealed class GetIncidentsByJurisdictionHandler
    : IRequestHandler<GetIncidentsByJurisdictionQuery, IReadOnlyList<IncidentDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetIncidentsByJurisdictionHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<IncidentDto>> Handle(
        GetIncidentsByJurisdictionQuery request,
        CancellationToken cancellationToken)
    {
        var access = _dbContext.Access;
        var items = await _dbContext.IncidentReadModels
            .AsNoTracking()
            .WhereVisibleTo(access)
            .Where(i => i.JurisdictionId == request.JurisdictionId && !i.IsDeleted)
            .OrderByDescending(i => i.UpdatedAtUtc)
            .ToListAsync(cancellationToken);

        // Victim pseudonyms (roadmap 1.27): each description and reason as the caller may see it.
        return await ScreenPseudonyms.IncidentsAsync(_dbContext, _currentUser, items.Select(rm => rm.ToDto(access)).ToList(), cancellationToken);
    }
}
