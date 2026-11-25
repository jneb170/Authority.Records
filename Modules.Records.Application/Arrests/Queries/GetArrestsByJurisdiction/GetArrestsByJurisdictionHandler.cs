using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsByJurisdiction;

public sealed class GetArrestsByJurisdictionHandler
    : IRequestHandler<GetArrestsByJurisdictionQuery, IReadOnlyList<ArrestDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly IAgencyTimeZoneProvider? _timeZones;

    public GetArrestsByJurisdictionHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, IAgencyTimeZoneProvider? timeZones = null)
    {
        _timeZones = timeZones;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<ArrestDto>> Handle(
        GetArrestsByJurisdictionQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var results = await _dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereAgencyScoped(_tenantProvider.GetAgencyId())
            .Where(a => a.JurisdictionId == jurisdictionId)
            .ToListAsync(cancellationToken);

        // #134: newest first by instant; a row the startup backfill has not reached is read in the agency's zone.
        var zone = FallbackZone(_tenantProvider.GetAgencyId());
        results = results.OrderByDescending(a => RecordTimes.Instant(a.ArrestedAtUtc, a.ArrestedAt, zone)).ToList();

        return await ArrestDtoMapper.ToDtosAsync(results, _dbContext, cancellationToken);
    }

    // #134: the zone a row the startup backfill has not reached yet is read in, as the backfill itself reads it.
    private TimeZoneInfo FallbackZone(Guid agencyId)
        => _timeZones?.GetTimeZone(agencyId) ?? AgencyTimeZone.FromConfigValue(null);
}
