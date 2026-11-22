using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Involvements.Queries.GetInvolvementsByOwner;

public sealed class GetInvolvementsByOwnerHandler
    : IRequestHandler<GetInvolvementsByOwnerQuery, IReadOnlyList<InvolvementDto>>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetInvolvementsByOwnerHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<InvolvementDto>> Handle(
        GetInvolvementsByOwnerQuery request,
        CancellationToken cancellationToken)
    {
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_dbContext, request.OwnerType, request.OwnerId, cancellationToken))
            return [];

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();

        var query = _dbContext.InvolvementReadModels
            .AsNoTracking()
            .Where(x => x.JurisdictionId == jurisdictionId
                        && x.OwnerType == request.OwnerType
                        && x.OwnerId == request.OwnerId)
            .WhereAgencyScoped(agencyId);

        if (!string.IsNullOrWhiteSpace(request.IndexType))
            query = query.Where(x => x.IndexType == request.IndexType);

        var rows = await query.ToListAsync(cancellationToken);
        var dtos = await InvolvementDtoMapper.ToDtosAsync(_dbContext, rows, agencyId, cancellationToken);

        return dtos
            .OrderBy(x => x.IndexType, StringComparer.Ordinal)
            .ThenBy(x => x.RoleLabel ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.SequenceNumber)
            .ToList();
    }
}
