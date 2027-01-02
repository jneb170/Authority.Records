using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetArrestsByIncident;

public sealed class GetArrestsByIncidentHandler
    : IRequestHandler<GetArrestsByIncidentQuery, IReadOnlyList<ArrestDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetArrestsByIncidentHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<ArrestDto>> Handle(
        GetArrestsByIncidentQuery request,
        CancellationToken cancellationToken)
    {
        // The incident's related records only for a reader who can see the incident: another agency's, a deleted one
        // (roadmap 1.3, D30) or one the reader cannot read is not found, and nothing hangs off it.
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, InvolvementOwnerTypes.Incident, request.IncidentId, cancellationToken))
            return [];

        var arrestIds = await _dbContext.IncidentArrestLinkReadModels
            .AsNoTracking()
            .Where(l => l.IncidentId == request.IncidentId)
            .Select(l => l.ArrestId)
            .ToListAsync(cancellationToken);

        var results = await _dbContext.ArrestReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(a => arrestIds.Contains(a.Id))
            .ToListAsync(cancellationToken);

        var arrests = await ArrestDtoMapper.ToDtosAsync(results, _dbContext, _currentUser, cancellationToken, request.AsRecorded);
        if (request.AsRecorded || arrests.Count == 0)
            return arrests;

        // Victim pseudonyms (roadmap 1.27): an arrested victim (a dual arrest) is shown on the incident by the pseudonym.
        var screen = (await ScreenPseudonyms.LoadAsync(_dbContext, _currentUser, [request.IncidentId], cancellationToken)).For(request.IncidentId);
        return arrests.Select(a =>
        {
            var copy = a.AtTimeOfName;
            if (screen.Person(a.NameId, copy is null ? null : ScreenSubstitution.PrintedName(copy.FirstName, copy.MiddleName, copy.LastOrBusinessName),
                    copy?.DateOfBirth) is not { } shown)
                return a;
            return shown.Hide
                ? a with
                {
                    NameId = null, SuspectName = shown.NameCell, NameRecordNumber = null, AtTimeOfName = null, PrimaryMugshotUrl = null,
                    Pseudonym = shown.PseudonymShown, NameWithheld = true,
                }
                : a with { Pseudonym = shown.PseudonymShown };
        }).ToList();
    }
}
