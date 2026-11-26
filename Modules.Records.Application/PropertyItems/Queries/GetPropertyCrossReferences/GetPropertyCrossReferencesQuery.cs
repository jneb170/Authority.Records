using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.PropertyItems.Queries.GetPropertyCrossReferences;

/// <summary>
/// The items in the jurisdiction that may be the same item as this one, worked out now from the
/// index (roadmap 1.10, D8): nothing is stored, so a correction to either item shows at once. Null
/// when the item is not visible to the caller.
/// </summary>
[RequiresPermission(Permissions.PropertyRead)]
public sealed record GetPropertyCrossReferencesQuery(Guid PropertyItemId) : IRequest<IReadOnlyList<PropertyMatchCandidateDto>?>;

public sealed class GetPropertyCrossReferencesHandler
    : IRequestHandler<GetPropertyCrossReferencesQuery, IReadOnlyList<PropertyMatchCandidateDto>?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICaseAssigneeDirectory _directory;

    public GetPropertyCrossReferencesHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICaseAssigneeDirectory directory)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _directory = directory;
    }

    public async Task<IReadOnlyList<PropertyMatchCandidateDto>?> Handle(
        GetPropertyCrossReferencesQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var item = await _dbContext.PropertyItems
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == request.PropertyItemId && p.JurisdictionId == jurisdictionId, cancellationToken);
        if (item is null)
            return null;

        var scored = await new PropertyMatchFinder(_dbContext).FindAsync(
            jurisdictionId, PropertyMatchFinder.ProfileOf(item), item.Id, cancellationToken);
        var candidates = scored.Take(PropertyMatchFinder.MaxCandidatesReturned).Select(PropertyMatchFinder.ToDto).ToList();
        var notices = await PropertyStolenNotices.ForItemsAsync(
            _dbContext, _directory, candidates.Select(c => c.PropertyItemId).ToList(), _tenantProvider.GetAgencyId(), cancellationToken);
        return candidates.Select(c => c with { ReportedStolenBy = notices.GetValueOrDefault(c.PropertyItemId) ?? [] }).ToList();
    }
}
