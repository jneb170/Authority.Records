using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;

namespace Modules.Records.Application.Charges.Queries.GetChargesByArrest;

public sealed class GetChargesByArrestHandler : IRequestHandler<GetChargesByArrestQuery, IReadOnlyList<RecordChargeDto>>
{
    private readonly IApplicationDbContext _dbContext;

    public GetChargesByArrestHandler(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<IReadOnlyList<RecordChargeDto>> Handle(GetChargesByArrestQuery request, CancellationToken cancellationToken)
    {
        // A charge link is part of its arrest: the user must be able to read that arrest (roadmap 1.3), which
        // also keeps another agency's out.
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, NarrativeOwnerTypes.Arrest, request.ArrestId, cancellationToken))
            return [];

        return await (
            from link in _dbContext.ArrestChargeLinks.AsNoTracking()
            join charge in _dbContext.Charges.AsNoTracking() on link.ChargeId equals charge.Id
            where link.ArrestId == request.ArrestId
            // The arrest's own order (post-MVP item 5); a line from before charges had one comes after, by name.
            orderby link.Sequence == null, link.Sequence, charge.OffenseName, charge.UcrCode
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
                charge.NibrsCandidateCodes)
            {
                ArrestLine = new ArrestChargeLineDto(link.Id, link.Sequence, link.Counts, link.OffenseDate, link.FamilyViolence),
            })
            .ToListAsync(cancellationToken);
    }
}
