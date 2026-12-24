using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Locations.Queries.GetLocationById;

public sealed class GetLocationByIdHandler : IRequestHandler<GetLocationByIdQuery, LocationDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetLocationByIdHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
    }

    public async Task<LocationDto?> Handle(GetLocationByIdQuery request, CancellationToken cancellationToken)
    {
        var rm = await _dbContext.LocationReadModels
            .AsNoTracking()
            .FirstOrDefaultAsync(l =>
                l.Id == request.Id &&
                l.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken);

        if (rm is null)
            return null;
        return (request.AsRecorded
            ? await LocationAddressFormatter.AsRecordedAsync(_dbContext, rm.JurisdictionId, [rm], cancellationToken)
            : await LocationAddressFormatter.ToDtosAsync(_dbContext, _currentUser, rm.JurisdictionId, [rm], cancellationToken))[0];
    }
}
