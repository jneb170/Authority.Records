using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetCitationsByIncident;

public sealed class GetCitationsByIncidentHandler
    : IRequestHandler<GetCitationsByIncidentQuery, IReadOnlyList<CitationDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public GetCitationsByIncidentHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<CitationDto>> Handle(
        GetCitationsByIncidentQuery request,
        CancellationToken cancellationToken)
    {
        // The incident's related records only for a reader who can see the incident: another agency's, a deleted one
        // (roadmap 1.3, D30) or one the reader cannot read is not found, and nothing hangs off it.
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, InvolvementOwnerTypes.Incident, request.IncidentId, cancellationToken))
            return [];

        var citationIds = await _dbContext.IncidentCitationLinkReadModels
            .AsNoTracking()
            .Where(l => l.IncidentId == request.IncidentId)
            .Select(l => l.CitationId)
            .ToListAsync(cancellationToken);

        var results = await _dbContext.CitationReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(c => citationIds.Contains(c.Id))
            .ToListAsync(cancellationToken);

        var citations = await CitationDtoMapper.ToDtosAsync(results, _dbContext, _currentUser, cancellationToken, request.AsRecorded);
        if (request.AsRecorded || citations.Count == 0)
            return citations;

        // Victim pseudonyms (roadmap 1.27): a cited victim is shown on the incident by the pseudonym. The citation's own
        // screens and form keep the true name (the owner's ruling of 6 December 2026).
        var screen = (await ScreenPseudonyms.LoadAsync(_dbContext, _currentUser, [request.IncidentId], cancellationToken)).For(request.IncidentId);
        return citations.Select(c =>
        {
            var copy = c.AtTimeOfName;
            var screened = c with { Description = screen.Text(c.Description) ?? c.Description };
            if (screen.Person(c.DefendantNameId, copy is null ? null : ScreenSubstitution.PrintedName(copy.FirstName, copy.MiddleName, copy.LastOrBusinessName),
                    copy?.DateOfBirth) is not { } shown)
                return screened;
            // A cited victim the caller may not see: nothing on the row names them, the signature typed for them and
            // their vehicle included.
            return shown.Hide
                ? screened with
                {
                    DefendantNameId = null, DefendantName = shown.NameCell, DefendantNameRecordNumber = null, AtTimeOfName = null,
                    Vehicle = null, OffenseDetails = c.OffenseDetails is null ? null : c.OffenseDetails with { DefendantSignatureText = null },
                    Pseudonym = shown.PseudonymShown, NameWithheld = true,
                }
                : screened with { Pseudonym = shown.PseudonymShown };
        }).ToList();
    }
}
