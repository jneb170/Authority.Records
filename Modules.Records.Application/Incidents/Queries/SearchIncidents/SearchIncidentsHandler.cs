using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Incidents.Queries.GetIncidentsPage;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Incidents.Queries.SearchIncidents;

public sealed class SearchIncidentsHandler : IRequestHandler<SearchIncidentsQuery, IncidentsPage>
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ITenantProvider _tenantProvider;
    private readonly ICurrentUserContext _currentUser;

    public SearchIncidentsHandler(IApplicationDbContext dbContext, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _dbContext = dbContext;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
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

        IOrderedQueryable<IncidentReadModel> ordered;
        if (!string.IsNullOrWhiteSpace(request.Term))
        {
            var term = request.Term.Trim();
            // Victim pseudonyms (roadmap 1.27): a description the caller is shown with a victim's details replaced is not
            // searched, or a true name typed here would find the report and tie the name to it.
            var hidingText = await ScreenPseudonyms.IncidentsHidingTextAsync(_dbContext, _currentUser, cancellationToken);
            query = hidingText is null
                ? query.Where(i =>
                    i.RecordNumber.ToString().Contains(term) ||
                    (i.IncidentNum != null && i.IncidentNum.Contains(term)) ||
                    (i.Description != null && i.Description.Contains(term)) ||
                    (i.CFSNum != null && i.CFSNum.Contains(term)) ||
                    (i.LocalNum != null && i.LocalNum.Contains(term)))
                : query.Where(i =>
                    i.RecordNumber.ToString().Contains(term) ||
                    (i.IncidentNum != null && i.IncidentNum.Contains(term)) ||
                    (i.Description != null && i.Description.Contains(term) && !hidingText.Contains(i.Id)) ||
                    (i.CFSNum != null && i.CFSNum.Contains(term)) ||
                    (i.LocalNum != null && i.LocalNum.Contains(term)));

            // 1.25 PR 15: the record a person typed the number of comes first. An exact record, incident, CFS or local
            // number, then one that starts with the term, then every other match, each newest first. Without it, an
            // older report's exact number could fall off the first page behind newer ones that merely contain it.
            ordered = query.OrderBy(i =>
                    i.RecordNumber.ToString() == term || i.IncidentNum == term || i.CFSNum == term || i.LocalNum == term ? 0
                    : i.RecordNumber.ToString().StartsWith(term)
                        || (i.IncidentNum != null && i.IncidentNum.StartsWith(term))
                        || (i.CFSNum != null && i.CFSNum.StartsWith(term))
                        || (i.LocalNum != null && i.LocalNum.StartsWith(term)) ? 1
                    : 2)
                .ThenByDescending(i => i.RecordNumber);
        }
        else
        {
            ordered = query.OrderByDescending(i => i.RecordNumber);
        }

        // Id breaks a tie in record number, so every match lands on exactly one page. The page says how many matched in
        // all (totalCount), so a picker can ask the user to narrow a search that matched more than it shows.
        var (items, totalCount, page) = await ordered
            .ThenBy(i => i.Id)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);

        var access = _dbContext.Access;
        var dtos = await ScreenPseudonyms.IncidentsAsync(_dbContext, _currentUser, items.Select(r => r.ToDto(access)).ToList(), cancellationToken);
        return new IncidentsPage(
            new PagedResult<IncidentDto>(dtos, totalCount, page, request.PageSize),
            HiddenArchivedCount: 0);
    }
}
