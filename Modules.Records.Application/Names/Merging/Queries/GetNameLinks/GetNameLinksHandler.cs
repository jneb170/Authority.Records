using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Names.Merging.Queries.GetNameLinks;

public sealed class GetNameLinksHandler : IRequestHandler<GetNameLinksQuery, IReadOnlyList<NameLinkDto>>
{
    private readonly IApplicationDbContext _db;
    private readonly ITenantProvider _tenantProvider;

    public GetNameLinksHandler(IApplicationDbContext db, ITenantProvider tenantProvider)
    {
        _db = db;
        _tenantProvider = tenantProvider;
    }

    public async Task<IReadOnlyList<NameLinkDto>> Handle(GetNameLinksQuery request, CancellationToken cancellationToken)
    {
        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var agencyId = _tenantProvider.GetAgencyId();
        var links = new List<NameLinkDto>();

        links.AddRange((await _db.ArrestReadModels
                .AsNoTracking()
                .WhereAgencyScoped(agencyId)
                .Where(a => a.JurisdictionId == jurisdictionId && a.NameId == request.NameId)
                .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum, a.ArrestedAt })
                .ToListAsync(cancellationToken))
            .Select(a => new NameLinkDto(NameLinkRecordTypes.Arrest, a.Id, $"Arrest {a.ArrestNum}", $"/arrests/{a.RecordNumber}", a.ArrestedAt)));

        links.AddRange((await _db.CitationReadModels
                .AsNoTracking()
                .WhereAgencyScoped(agencyId)
                .Where(c => c.JurisdictionId == jurisdictionId && c.DefendantNameId == request.NameId)
                .Select(c => new { c.Id, c.RecordNumber, c.CitationNum, c.IssueDate })
                .ToListAsync(cancellationToken))
            .Select(c => new NameLinkDto(NameLinkRecordTypes.Citation, c.Id, $"Citation {c.CitationNum}", $"/citations/{c.RecordNumber}", c.IssueDate)));

        // The agency filter limits filings to the reader's agency.
        var filings = await _db.CaseFilings
            .AsNoTracking()
            .Where(f => f.DefendantNameId == request.NameId)
            .Select(f => new { f.Id, f.IncidentId, f.Number, f.DraftedAtUtc })
            .ToListAsync(cancellationToken);
        if (filings.Count > 0)
        {
            var incidentIds = filings.Select(f => f.IncidentId).Distinct().ToList();
            var incidents = await _db.IncidentReadModels
                .AsNoTracking()
                .WhereAgencyScoped(agencyId)
                .Where(i => incidentIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => new { i.RecordNumber, i.IncidentNum }, cancellationToken);
            links.AddRange(filings
                .Where(f => incidents.ContainsKey(f.IncidentId))
                .Select(f => new NameLinkDto(
                    NameLinkRecordTypes.CaseFiling, f.Id,
                    $"Filing {f.Number} on incident {incidents[f.IncidentId].IncidentNum}",
                    $"/incidents/{incidents[f.IncidentId].RecordNumber}/case",
                    f.DraftedAtUtc)));
        }

        var involvementRows = await _db.InvolvementReadModels
            .AsNoTracking()
            .Where(i => i.JurisdictionId == jurisdictionId && i.IndexType == MasterIndexTypes.Name && i.IndexEntryId == request.NameId)
            .WhereAgencyScoped(agencyId)
            .ToListAsync(cancellationToken);
        var involvements = await InvolvementDtoMapper.ToDtosAsync(_db, involvementRows, agencyId, cancellationToken);
        links.AddRange(involvements
            .Where(i => i.OwnerRecordNumber is not null)
            .Select(i => new NameLinkDto(
                NameLinkRecordTypes.Involvement, i.Id,
                $"{i.RoleLabel ?? "Involved"} {i.SequenceNumber} on {OwnerLabel(i.OwnerType)} {i.OwnerNumber}",
                $"/{OwnerPath(i.OwnerType)}/{i.OwnerRecordNumber}",
                i.InvolvedOn ?? i.LinkedAtUtc)));

        return links.OrderByDescending(l => l.Date).ThenBy(l => l.Description).ToList();
    }

    private static string OwnerLabel(string ownerType) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => "incident",
        InvolvementOwnerTypes.Arrest => "arrest",
        InvolvementOwnerTypes.Citation => "citation",
        _ => "report"
    };

    private static string OwnerPath(string ownerType) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => "incidents",
        InvolvementOwnerTypes.Arrest => "arrests",
        InvolvementOwnerTypes.Citation => "citations",
        _ => "incidents"
    };
}
