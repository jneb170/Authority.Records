using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Arrests.Queries.GetIncidentsByArrest;

public sealed class GetIncidentsByArrestHandler
    : IRequestHandler<GetIncidentsByArrestQuery, IReadOnlyList<IncidentArrestLinkDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetIncidentsByArrestHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<IncidentArrestLinkDto>> Handle(
        GetIncidentsByArrestQuery request,
        CancellationToken cancellationToken)
    {
        // Only for a reader who can see the arrest (another agency's, or a deleted one, roadmap 1.3 D30, is not found).
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, InvolvementOwnerTypes.Arrest, request.ArrestId, cancellationToken))
            return [];

        var results = await _dbContext.IncidentArrestLinkReadModels
            .AsNoTracking()
            .Where(l => l.ArrestId == request.ArrestId)
            .Join(
                _dbContext.IncidentReadModels.AsNoTracking().WhereVisibleTo(_dbContext.Access),
                link => link.IncidentId,
                incident => incident.Id,
                (link, incident) => new IncidentArrestLinkDto(
                    link.Id,
                    incident.Id,
                    incident.RecordNumber,
                    incident.IncidentNum,
                    link.ArrestId,
                    link.LinkedAtUtc))
            .ToListAsync(cancellationToken);

        return results;
    }
}
