using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;

public sealed class GetNarrativesByOwnerHandler
    : IRequestHandler<GetNarrativesByOwnerQuery, IReadOnlyList<NarrativeDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IUserLookupService _users;

    public GetNarrativesByOwnerHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IUserLookupService users)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
        _users          = users;
    }

    public async Task<IReadOnlyList<NarrativeDto>> Handle(
        GetNarrativesByOwnerQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken))
            return [];

        var query =
            from link in _dbContext.NarrativeLinkReadModels.AsNoTracking()
            where link.JurisdictionId == jurisdictionId
               && link.OwnerType == request.OwnerType
               && link.OwnerId == request.OwnerId
            join narrative in _dbContext.NarrativeReadModels.AsNoTracking()
                on link.NarrativeId equals narrative.Id
            orderby link.DisplayOrder
            select new { narrative, link.IsSupplement };

        var results = await query.ToListAsync(cancellationToken);

        // The statement of an affidavit is listed with the affidavits, never among the narratives (post-MVP item 12, PR 2).
        if (request.OwnerType == NarrativeOwnerTypes.Arrest && results.Count > 0)
        {
            var listed = results.Select(r => r.narrative.Id).ToList();
            var statements = (await _dbContext.ArrestAffidavits.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(a => a.ArrestId == request.OwnerId && listed.Contains(a.NarrativeId)).Select(a => a.NarrativeId).ToListAsync(cancellationToken)).ToHashSet();
            results = [.. results.Where(r => statements.Contains(r.narrative.Id) == request.Affidavits)];
        }
        else if (request.Affidavits)
        {
            results = [];
        }

        // A supplement's review state, from its link (1.1 PR 6): the aggregate, so a screen never offers a change the
        // save-time freeze would refuse.
        var supplementIds = results.Where(r => r.IsSupplement).Select(r => r.narrative.Id).ToList();
        var reviewStates = supplementIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _dbContext.NarrativeLinks.AsNoTracking()
                .Where(l => l.OwnerType == request.OwnerType && l.OwnerId == request.OwnerId && l.IsSupplement && supplementIds.Contains(l.NarrativeId))
                .Select(l => new { l.NarrativeId, l.ReviewStatus })
                .ToDictionaryAsync(l => l.NarrativeId, l => l.ReviewStatus, cancellationToken);

        // Victim pseudonyms (roadmap 1.27): the text as the caller may see it, each narrative by every record it is on, as
        // its save decides.
        var incidentsOf = results.Count == 0 || request.AsRecorded
            ? new Dictionary<Guid, IReadOnlyList<Guid?>>()
            : await ScreenPseudonyms.IncidentsOfNarrativesAsync(_dbContext, results.Select(r => r.narrative.Id).ToList(), cancellationToken);
        var screens = await ScreenPseudonyms.LoadAsync(_dbContext, _currentUser, incidentsOf.Values.SelectMany(x => x), cancellationToken);

        var narratives = results.Select(r => (r.narrative.ToDto() with
        {
            IsSupplement = r.IsSupplement,
            SupplementReviewStatus = r.IsSupplement ? reviewStates.GetValueOrDefault(r.narrative.Id) : null,
        }).Screened(screens.For(incidentsOf.GetValueOrDefault(r.narrative.Id, [])))).ToList();

        // What each kind is called, and who wrote and last changed each (post-MVP item 12): staff names, by the owner's agency's
        // badges. A print names the writers itself.
        var agencyId = narratives.Count == 0 || request.AsRecorded
            ? null
            : await NarrativeKindChoice.AgencyOfOwnerAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken);
        return await NarrativeDescriptions.DescribeAsync(
            _dbContext, _users, jurisdictionId, agencyId, narratives, withWriters: !request.AsRecorded, cancellationToken);
    }
}
