using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Matching;

namespace Modules.Records.Application.Names.Queries.SearchNames;

public sealed class SearchNamesHandler : IRequestHandler<SearchNamesQuery, IReadOnlyList<NameDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly TimeProvider _time;

    /// <param name="time">The clock that dates the agency's today, which bounds a typed date or year of birth.</param>
    public SearchNamesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, TimeProvider? time = null)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _time           = time ?? TimeProvider.System;
    }

    public async Task<IReadOnlyList<NameDto>> Handle(
        SearchNamesQuery request,
        CancellationToken cancellationToken)
    {
        var criteria = new NameSearchCriteria(
            request.NameType, request.NameContains, request.SexId, request.RaceId,
            request.DateOfBirthFrom, request.DateOfBirthTo,
            request.HeightInchesMin, request.HeightInchesMax,
            request.WeightLbsMin, request.WeightLbsMax,
            request.HairColorId, request.EyeColorId,
            request.DriversLicenseNumber, request.DriversLicenseStateId);

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var match = criteria.NeedsMatcher()
            ? await NameMatchContext.ReadAsync(_dbContext, jurisdictionId, _time, cancellationToken)
            : null;
        var query = _dbContext.NameReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null)
            .ApplySearch(criteria, match);
        // With a name typed, the sounds-like matches after the others (D5).
        var soundsLikeOnly = criteria.SoundsLikeOnly(match);
        var ordered = soundsLikeOnly is null
            ? query.OrderBy(n => n.LastOrBusinessName)
            : query.OrderBy(soundsLikeOnly).ThenBy(n => n.LastOrBusinessName);
        var results = await ordered
            .ThenBy(n => n.FirstName)
            .ToListAsync(cancellationToken);

        return results.Select(r => r.ToDto()).ToList();
    }
}
