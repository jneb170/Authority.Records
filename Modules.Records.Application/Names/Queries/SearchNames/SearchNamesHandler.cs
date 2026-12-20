using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Names.Queries.SearchNames;

/// <summary>
/// The Names search: the name index's names the caller may see, matched as the search box matches them, with a victim who
/// has a pseudonym in force left out for a caller who may not see the true name, and a holder's view of one recorded
/// (roadmap 1.14, D12, D13, A1: <see cref="NameSearchScreen"/>).
/// </summary>
public sealed class SearchNamesHandler : IRequestHandler<SearchNamesQuery, IReadOnlyList<NameDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly TimeProvider _time;

    /// <param name="time">The clock that dates the agency's today, which bounds a typed date or year of birth.</param>
    public SearchNamesHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser, TimeProvider? time = null)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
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
            request.DriversLicenseNumber, request.DriversLicenseStateId,
            request.OrganizationType, request.OrganizationTypeNotRecorded, request.IdentifierValue);

        var screen = await ScreenPseudonyms.ForNameSearchAsync(_dbContext, _currentUser, cancellationToken);
        if (screen.ListsNoName)
            return [];
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var match = criteria.NeedsMatcher()
            ? await NameMatchContext.ReadAsync(_dbContext, jurisdictionId, _time, cancellationToken)
            : null;
        var identifierNameIds = await criteria.IdentifierNameIdsAsync(_dbContext, jurisdictionId, cancellationToken);
        var query = screen.Findable(_dbContext.NameReadModels
                .AsNoTracking()
                .WhereVisibleTo(_dbContext.Access)
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null))
            .ApplySearch(criteria, match, identifierNameIds);
        // With a name typed, the sounds-like matches after the others (D5).
        var soundsLikeOnly = criteria.SoundsLikeOnly(match);
        var ordered = soundsLikeOnly is null
            ? query.OrderBy(n => n.LastOrBusinessName)
            : query.OrderBy(soundsLikeOnly).ThenBy(n => n.LastOrBusinessName);
        var results = await ordered
            .ThenBy(n => n.FirstName)
            .ToListAsync(cancellationToken);

        await screen.ShownAsync(results.Select(r => r.Id).ToList(), cancellationToken);
        return results.Select(r => r.ToDto()).ToList();
    }
}
