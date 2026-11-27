using Modules.Records.Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.SearchIncidents;

public sealed class SearchIncidentsHandler : IRequestHandler<SearchIncidentsQuery, IncidentsPage>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;

    public SearchIncidentsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
    }

    public async Task<IncidentsPage> Handle(
        SearchIncidentsQuery request,
        CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var query = _dbContext.IncidentReadModels
            .AsNoTracking()
            .WhereVisibleTo(_dbContext.Access)
            .Where(i => i.JurisdictionId == jurisdictionId && !i.IsDeleted);

        if (request.ExcludeVoidedAndArchived)
        {
            const string voided = nameof(RecordStatus.Voided);
            const string archived = nameof(RecordStatus.Archived);
            query = query.Where(i => i.Status != voided && i.Status != archived);
        }

        if (!string.IsNullOrWhiteSpace(request.Term))
        {
            var term = request.Term.Trim();
            query = query.Where(i =>
                i.RecordNumber.ToString().Contains(term) ||
                (i.IncidentNum != null && i.IncidentNum.Contains(term)) ||
                (i.Description != null && i.Description.Contains(term)) ||
                (i.CFSNum != null && i.CFSNum.Contains(term)) ||
                (i.LocalNum != null && i.LocalNum.Contains(term)));
        }

        // Id breaks a tie in record number, so every match lands on exactly one page.
        var (items, totalCount, page) = await query
            .OrderByDescending(i => i.RecordNumber)
            .ThenBy(i => i.Id)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        var access = _dbContext.Access;
        var dtos = items.Select(r => r.ToDto(access)).ToList();
        return new IncidentsPage(
            new PagedResult<IncidentDto>(dtos, totalCount, page, request.PageSize),
            HiddenArchivedCount: 0);
    }
}
