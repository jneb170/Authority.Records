using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;

namespace Modules.Records.Application.Names.Queries.SearchNames;

public sealed class SearchNamesHandler : IRequestHandler<SearchNamesQuery, IReadOnlyList<NameDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public SearchNamesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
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

        var results = await _dbContext.NameReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(n => n.JurisdictionId == _tenantProvider.GetJurisdictionId() && n.MergedIntoNameId == null)
            .ApplySearch(criteria)
            .OrderBy(n => n.LastOrBusinessName)
            .ThenBy(n => n.FirstName)
            .ToListAsync(cancellationToken);

        return results.Select(r => r.ToDto()).ToList();
    }
}
