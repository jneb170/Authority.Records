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

    public GetNarrativeByIdHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext      = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser    = currentUser;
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
        return rm.ToDto().Screened(screen);
    }
}
