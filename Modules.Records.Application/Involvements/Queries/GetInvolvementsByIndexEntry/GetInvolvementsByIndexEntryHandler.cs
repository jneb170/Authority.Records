using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Queries.GetInvolvementsByIndexEntry;

public sealed class GetInvolvementsByIndexEntryHandler
    : IRequestHandler<GetInvolvementsByIndexEntryQuery, IReadOnlyList<InvolvementDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetInvolvementsByIndexEntryHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<InvolvementDto>> Handle(
        GetInvolvementsByIndexEntryQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        var rows = await _dbContext.InvolvementReadModels
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId
                        && x.IndexType == request.IndexType
                        && x.IndexEntryId == request.IndexEntryId)
            .WhereAgencyScoped(agencyId)
            .OrderByDescending(x => x.InvolvedOn ?? x.LinkedAtUtc)
            .ThenByDescending(x => x.LinkedAtUtc)
            .ToListAsync(cancellationToken);

        // A deleted report drops out of the entry's list and comes back if it is restored.
        var dtos = await InvolvementDtoMapper.ToDtosAsync(_dbContext, rows, agencyId, cancellationToken);
        return dtos.Where(x => x.OwnerRecordNumber is not null).ToList();
    }
}
