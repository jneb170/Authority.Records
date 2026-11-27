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

        // Sorted after loading (every row is loaded anyway): InvolvedOn is a calendar date and LinkedAtUtc an instant,
        // which PostgreSQL stores as timestamp without and with time zone and refuses to coalesce in one expression
        // (roadmap 1.6D). In memory the two compare by their digits, as SQLite compared them.
        var rows = (await _dbContext.InvolvementReadModels
                .AsNoTracking()
                .Where(x => x.JurisdictionId == jurisdictionId
                            && x.IndexType == request.IndexType
                            && x.IndexEntryId == request.IndexEntryId)
                .WhereVisibleTo(_dbContext.Access)
                .ToListAsync(cancellationToken))
            .OrderByDescending(x => x.InvolvedOn ?? x.LinkedAtUtc)
            .ThenByDescending(x => x.LinkedAtUtc)
            .ToList();

        // A deleted report drops out of the entry's list and comes back if it is restored.
        var dtos = await InvolvementDtoMapper.ToDtosAsync(_dbContext, rows, cancellationToken);
        return dtos.Where(x => x.OwnerRecordNumber is not null).ToList();
    }
}
