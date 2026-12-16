using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Names.Queries.GetNamesByJurisdiction;

/// <summary>
/// Every name of the jurisdiction the caller may see, under the pseudonym rule of every name lookup (roadmap 1.14, A1:
/// <see cref="NameSearchScreen"/>). No page or endpoint sends it today; it is covered so a later caller cannot forget.
/// </summary>
public sealed class GetNamesByJurisdictionHandler
    : IRequestHandler<GetNamesByJurisdictionQuery, IReadOnlyList<NameDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetNamesByJurisdictionHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
    }

    public async Task<IReadOnlyList<NameDto>> Handle(
        GetNamesByJurisdictionQuery request,
        CancellationToken cancellationToken)
    {
        var screen = await ScreenPseudonyms.ForNameSearchAsync(_dbContext, _currentUser, cancellationToken);
        if (screen.ListsNoName)
            return [];
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var results = await screen.Findable(_dbContext.NameReadModels
                .AsNoTracking()
                .WhereVisibleTo(_dbContext.Access)
                .Where(n => n.JurisdictionId == jurisdictionId && n.MergedIntoNameId == null))
            .OrderBy(n => n.LastOrBusinessName)
            .ThenBy(n => n.FirstName)
            .ToListAsync(cancellationToken);

        await screen.ShownAsync(results.Select(r => r.Id).ToList(), cancellationToken);
        return results.Select(r => r.ToDto()).ToList();
    }
}
