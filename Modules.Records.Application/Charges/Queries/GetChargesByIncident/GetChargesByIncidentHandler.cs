using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Charges.Queries.GetChargesByIncident;

public sealed class GetChargesByIncidentHandler : IRequestHandler<GetChargesByIncidentQuery, IReadOnlyList<RecordChargeDto>>
{
    private readonly IApplicationDbContext _dbContext;

    public GetChargesByIncidentHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<RecordChargeDto>> Handle(GetChargesByIncidentQuery request, CancellationToken cancellationToken)
    {
        // A charge link is part of its incident: the user must be able to read that incident (roadmap 1.3), which
        // also keeps another agency's out.
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, NarrativeOwnerTypes.Incident, request.IncidentId, cancellationToken))
            return [];

        return await (
            from link in _dbContext.IncidentChargeLinks.AsNoTracking()
            join charge in _dbContext.Charges.AsNoTracking() on link.ChargeId equals charge.Id
            where link.IncidentId == request.IncidentId
            orderby charge.OffenseName, charge.UcrCode
            select new RecordChargeDto(
                charge.Id,
                charge.OffenseName,
                charge.UcrCode,
                charge.ChargeLevel,
                charge.StateClass,
                charge.IsCitationEligible,
                charge.IsActive,
                link.LinkedAtUtc,
                charge.OffenseLevel,
                charge.StatuteCode,
                charge.StatuteCitation,
                charge.DpsOffenseCode,
                charge.NibrsMappingKind,
                charge.NibrsCandidateCodes))
            .ToListAsync(cancellationToken);
    }
}
