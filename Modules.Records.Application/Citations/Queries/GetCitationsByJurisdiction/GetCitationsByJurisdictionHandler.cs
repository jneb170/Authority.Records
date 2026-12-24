using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationsByJurisdiction;

public sealed class GetCitationsByJurisdictionHandler
    : IRequestHandler<GetCitationsByJurisdictionQuery, IReadOnlyList<CitationDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IAgencyTimeZoneProvider? _timeZones;

    public GetCitationsByJurisdictionHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IAgencyTimeZoneProvider? timeZones = null)
    {
        _timeZones = timeZones;
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<CitationDto>> Handle(
        GetCitationsByJurisdictionQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var results = await _dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(c => c.JurisdictionId == jurisdictionId)
            .ToListAsync(cancellationToken);

        // #134: newest first by instant; a row the startup backfill has not reached is read in the agency's zone.
        var zone = FallbackZone(_tenantProvider.GetAgencyId());
        results = results.OrderByDescending(c => RecordTimes.Instant(c.IssuedAtUtc, c.IssueDate, zone)).ToList();

        return await CitationDtoMapper.ToDtosAsync(results, _dbContext, _currentUser, cancellationToken);
    }

    // #134: the zone a row the startup backfill has not reached yet is read in, as the backfill itself reads it.
    private TimeZoneInfo FallbackZone(Guid agencyId)
        => _timeZones?.GetTimeZone(agencyId) ?? AgencyTimeZone.FromConfigValue(null);
}
