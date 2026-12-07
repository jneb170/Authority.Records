using Modules.Records.Domain.Common;
using Modules.Records.Application.Common;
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
        // A deleted name or location (roadmap 1.3, D30) is not found for a reader who may not see deleted ones, nor are
        // the reports it was on.
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, request.IndexType, request.IndexEntryId, cancellationToken))
            return [];

        var jurisdictionId = _tenantProvider.GetJurisdictionId();

        // A deleted report drops out of the entry's list and comes back if it is restored.
        return await InvolvementDtoMapper.ListNewestFirstAsync(_dbContext, _dbContext.InvolvementReadModels
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId
                        && x.IndexType == request.IndexType
                        && x.IndexEntryId == request.IndexEntryId)
            .WhereVisibleTo(_dbContext.Access, _dbContext), cancellationToken);
    }
}
