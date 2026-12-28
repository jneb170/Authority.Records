using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Narratives.Queries.GetNarrativeById;

public sealed class GetNarrativeByIdHandler : IRequestHandler<GetNarrativeByIdQuery, NarrativeDto?>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;
    private readonly IUserLookupService _users;

    public GetNarrativeByIdHandler(
        IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser, IUserLookupService users)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
        _users          = users;
    }

    public async Task<NarrativeDto?> Handle(GetNarrativeByIdQuery request, CancellationToken cancellationToken)
    {
        var rm = await _dbContext.NarrativeReadModels
            .AsNoTracking()
            .FirstOrDefaultAsync(n =>
                n.Id == request.Id &&
                n.JurisdictionId == _tenantProvider.GetJurisdictionId(),
                cancellationToken);

        if (rm is null || !await AgencyRecordAccess.CanAccessNarrativeAsync(_dbContext, rm.Id, cancellationToken))
            return null;

        // Victim pseudonyms (roadmap 1.27): the text as the caller may see it, on every record the narrative is on.
        var incidents = await ScreenPseudonyms.IncidentsOfNarrativeAsync(_dbContext, rm.Id, cancellationToken);
        var screen = (await ScreenPseudonyms.LoadAsync(_dbContext, _currentUser, incidents, cancellationToken)).For(incidents);
        // Its kind by name and its writers (post-MVP item 12), by the badges of the agency whose record it is on.
        var agencies = await NarrativeKindChoice.AgenciesOfNarrativeAsync(_dbContext, rm.Id, cancellationToken);
        return (await NarrativeDescriptions.DescribeAsync(
            _dbContext, _users, rm.JurisdictionId, agencies.Count > 0 ? agencies[0] : null, [rm.ToDto().Screened(screen)], withWriters: true,
            cancellationToken))[0];
    }
}
