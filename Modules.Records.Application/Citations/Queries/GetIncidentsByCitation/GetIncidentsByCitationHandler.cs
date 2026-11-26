using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Citations.Queries.GetIncidentsByCitation;

public sealed class GetIncidentsByCitationHandler
    : IRequestHandler<GetIncidentsByCitationQuery, IReadOnlyList<IncidentCitationLinkDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetIncidentsByCitationHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<IncidentCitationLinkDto>> Handle(
        GetIncidentsByCitationQuery request,
        CancellationToken cancellationToken)
    {
        // Only for a reader who can see the citation (another agency's, or a deleted one, roadmap 1.3 D30, is not found).
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, InvolvementOwnerTypes.Citation, request.CitationId, cancellationToken))
            return [];

        var results = await _dbContext.IncidentCitationLinkReadModels
            .AsNoTracking()
            .Where(l => l.CitationId == request.CitationId)
            .Join(
                _dbContext.IncidentReadModels.AsNoTracking().WhereVisibleTo(_dbContext.Access),
                link => link.IncidentId,
                incident => incident.Id,
                (link, incident) => new IncidentCitationLinkDto(
                    link.Id,
                    incident.Id,
                    incident.RecordNumber,
                    incident.IncidentNum,
                    link.CitationId,
                    link.LinkedAtUtc))
            .ToListAsync(cancellationToken);

        return results;
    }
}
