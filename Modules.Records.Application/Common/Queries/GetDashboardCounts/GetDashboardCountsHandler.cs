using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Citations;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Common.Queries.GetDashboardCounts;

public sealed class GetDashboardCountsHandler : IRequestHandler<GetDashboardCountsQuery, DashboardCountsDto>
{
    private static readonly string OpenStatus = RecordStatus.Open.ToString();

    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public GetDashboardCountsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<DashboardCountsDto> Handle(GetDashboardCountsQuery request, CancellationToken cancellationToken)
    {
        var access = _dbContext.Access;
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var since = request.SinceUtc;

        // EF Core DbContext is not thread-safe: run the counts sequentially.
        var incidents = _dbContext.IncidentReadModels.AsNoTracking()
            .WhereVisibleTo(access)
            .Where(r => r.JurisdictionId == jurisdictionId && !r.IsDeleted);

        // The tile reads "5 new, past 7 days, 42 open in total": "open" is every incident the reader may open
        // whose status is Open now, whenever it was created (the owner chose the agency-wide count in #196; the
        // restrictions and, since 1.3 PR 5, the read's scope narrow it as they narrow the list). Drafts, closed,
        // archived and voided incidents are left out (issue #135). Status comes from the read model, which the
        // rebuild repopulates from the aggregate.
        var newIncidentCount = await incidents.CountAsync(r => r.CreatedAtUtc >= since, cancellationToken);
        var openIncidents = await incidents.CountAsync(r => r.Status == OpenStatus, cancellationToken);

        var newArrests = await _dbContext.ArrestReadModels.AsNoTracking()
            .WhereVisibleTo(access)
            .CountAsync(r => r.JurisdictionId == jurisdictionId && r.CreatedAtUtc >= since, cancellationToken);

        var newCitations = await _dbContext.CitationReadModels.AsNoTracking()
            .WhereVisibleTo(access)
            .CountAsync(r => r.JurisdictionId == jurisdictionId && r.CreatedAtUtc >= since, cancellationToken);

        // Issued citations that print as drafts because they lack what the law requires (the Citations
        // list's "needs correction" filter). Counted whenever they were created.
        var needingCorrection = CitationIssueReadiness.IssuedNeedingCorrection(_dbContext);
        var citationsNeedingCorrection = await _dbContext.CitationReadModels.AsNoTracking()
            .WhereVisibleTo(access)
            .CountAsync(r => r.JurisdictionId == jurisdictionId && r.IsIssued && needingCorrection.Contains(r.Id), cancellationToken);

        // A type the reader cannot read is withheld, not counted as none (roadmap 1.3); its query above matched nothing.
        return new DashboardCountsDto(
            access.CanReadIncidents ? newIncidentCount : null,
            access.CanReadIncidents ? openIncidents : null,
            access.CanReadArrests ? newArrests : null,
            access.CanReadCitations ? newCitations : null,
            access.CanReadCitations ? citationsNeedingCorrection : null);
    }
}
