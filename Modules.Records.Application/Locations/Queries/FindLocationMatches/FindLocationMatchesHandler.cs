using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Locations.Queries.FindLocationMatches;

public sealed class FindLocationMatchesHandler(
    IApplicationDbContext dbContext,
    ITenantProvider tenantProvider,
    ICurrentUserContext currentUser) : IRequestHandler<FindLocationMatchesQuery, IReadOnlyList<LocationMatchDto>>
{
    public async Task<IReadOnlyList<LocationMatchDto>> Handle(FindLocationMatchesQuery request, CancellationToken cancellationToken)
    {
        var finder = new LocationMatchFinder(dbContext, currentUser, tenantProvider.GetJurisdictionId());
        return await finder.ToDtosAsync(
            await finder.FindAsync(request.ToContent(), request.ExcludeLocationId, cancellationToken), cancellationToken);
    }
}
