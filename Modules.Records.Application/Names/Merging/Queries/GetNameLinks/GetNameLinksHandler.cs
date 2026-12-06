using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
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
    private readonly ICurrentUserContext _currentUser;

    public GetNameLinksHandler(IApplicationDbContext db, ITenantProvider tenantProvider, ICurrentUserContext currentUser)
    {
        _db = db;
        _tenantProvider = tenantProvider;
        _currentUser = currentUser;
    }

    public async Task<IReadOnlyList<NameLinkDto>> Handle(GetNameLinksQuery request, CancellationToken cancellationToken)
    {
        // A deleted name (roadmap 1.3, D30) is not found for a reader who may not see deleted names, nor are the records
        // that point at it, as for its list of reports (GetInvolvementsByIndexEntryQuery).
        if (!await AgencyRecordAccess.CanAccessOwnerAsync(_db, MasterIndexTypes.Name, request.NameId, cancellationToken))
            return [];

        var jurisdictionId = _tenantProvider.GetJurisdictionId();
        var access = _db.Access;
        var links = new List<NameLinkDto>();

        links.AddRange((await _db.ArrestReadModels
                .AsNoTracking()
                .WhereVisibleTo(access)
                .Where(a => a.JurisdictionId == jurisdictionId && a.NameId == request.NameId)
                .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum, a.ArrestedAt })
                .ToListAsync(cancellationToken))
            .Select(a => new NameLinkDto(NameLinkRecordTypes.Arrest, a.Id, $"Arrest {a.ArrestNum}", $"/arrests/{a.RecordNumber}", a.ArrestedAt)));

        links.AddRange((await _db.CitationReadModels
                .AsNoTracking()
                .WhereVisibleTo(access)
                .Where(c => c.JurisdictionId == jurisdictionId && c.DefendantNameId == request.NameId)
                .Select(c => new { c.Id, c.RecordNumber, c.CitationNum, c.IssueDate })
                .ToListAsync(cancellationToken))
            .Select(c => new NameLinkDto(NameLinkRecordTypes.Citation, c.Id, $"Citation {c.CitationNum}", $"/citations/{c.RecordNumber}", c.IssueDate)));

        // The agency filter limits filings to the reader's agency; a filing is part of a case (roadmap 1.3), and only of one
        // within the reader's case read scope (PR 5).
        var visibleCases = _db.CaseReadModels.WhereVisibleTo(access);
        var filings = !access.CanReadCases ? [] : await _db.CaseFilings
            .AsNoTracking()
            .Where(f => f.DefendantNameId == request.NameId && visibleCases.Any(c => c.Id == f.CaseId))
            .Select(f => new { f.Id, f.IncidentId, f.Number, f.DraftedAtUtc })
            .ToListAsync(cancellationToken);
        if (filings.Count > 0)
        {
            var incidentIds = filings.Select(f => f.IncidentId).Distinct().ToList();
            var incidents = await _db.IncidentReadModels
                .AsNoTracking()
                .WhereVisibleTo(access)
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

        // Protection order parties (roadmap 1.18): the reader's agency's orders, for a reader who can read orders. A
        // two-argument SelectMany keeps the query free of APPLY, which SQLite can't run.
        var orderParties = await _db.ProtectionOrders
            .AsNoTracking()
            .WhereVisibleTo(access)
            .SelectMany(o => o.Parties, (o, p) => new { p.Id, p.NameId, p.Role, o.RecordNumber, o.IssuedOn })
            .Where(x => x.NameId == request.NameId)
            .ToListAsync(cancellationToken);
        links.AddRange(orderParties.Select(p => new NameLinkDto(
            NameLinkRecordTypes.ProtectionOrderParty, p.Id,
            $"{(p.Role == Domain.ProtectionOrders.ProtectionOrderPartyRole.Restrained ? "Restrained" : "Protected")} person on protection order {p.RecordNumber}",
            $"/app/protection-orders/{p.RecordNumber}",
            p.IssuedOn.ToDateTime(TimeOnly.MinValue))));

        // Warrant subjects (roadmap 1.16): the reader's agency's warrants they can see (sealed ones only with the
        // sealed-warrant permission, D21).
        var warrantSubjects = await _db.Warrants
            .AsNoTracking()
            .WhereVisibleTo(access)
            .Where(w => w.SubjectNameId == request.NameId)
            .Select(w => new { w.Id, w.RecordNumber, w.WarrantNumber, w.IssuedOn })
            .ToListAsync(cancellationToken);
        links.AddRange(warrantSubjects.Select(w => new NameLinkDto(
            NameLinkRecordTypes.WarrantSubject, w.Id,
            $"Wanted person on warrant {w.RecordNumber} ({w.WarrantNumber})",
            $"/app/warrants/{w.RecordNumber}",
            w.IssuedOn.ToDateTime(TimeOnly.MinValue))));

        // NIBRS victims and offenders. The agency filter limits them to the reader's agency, and they are part of an
        // incident (roadmap 1.3). A two-argument SelectMany keeps the query free of APPLY, which SQLite can't run.
        var victims = await _db.Incidents
            .AsNoTracking()
            .WhereVisibleTo(access)
            .SelectMany(i => i.Victims, (i, v) => new { v.Id, v.NameId, v.SequenceNumber, i.RecordNumber, i.IncidentNum, i.OccurredOn })
            .Where(x => x.NameId == request.NameId)
            .ToListAsync(cancellationToken);
        links.AddRange(victims.Select(v => new NameLinkDto(
            NameLinkRecordTypes.IncidentVictim, v.Id,
            $"NIBRS victim {v.SequenceNumber:000} on incident {v.IncidentNum}",
            $"/incidents/{v.RecordNumber}",
            v.OccurredOn)));

        var offenders = await _db.Incidents
            .AsNoTracking()
            .WhereVisibleTo(access)
            .SelectMany(i => i.Offenders, (i, o) => new { o.Id, o.NameId, o.SequenceNumber, i.RecordNumber, i.IncidentNum, i.OccurredOn })
            .Where(x => x.NameId == request.NameId)
            .ToListAsync(cancellationToken);
        links.AddRange(offenders.Select(o => new NameLinkDto(
            NameLinkRecordTypes.IncidentOffender, o.Id,
            $"NIBRS offender {o.SequenceNumber:00} on incident {o.IncidentNum}",
            $"/incidents/{o.RecordNumber}",
            o.OccurredOn)));

        var involvementRows = await _db.InvolvementReadModels
            .AsNoTracking()
            .Where(i => i.JurisdictionId == jurisdictionId && i.IndexType == MasterIndexTypes.Name && i.IndexEntryId == request.NameId)
            .WhereVisibleTo(access, _db)
            .ToListAsync(cancellationToken);
        var involvements = await InvolvementDtoMapper.ToDtosAsync(_db, involvementRows, cancellationToken);
        links.AddRange(involvements
            .Where(i => i.OwnerRecordNumber is not null)
            .Select(i => new NameLinkDto(
                NameLinkRecordTypes.Involvement, i.Id,
                $"{i.RoleLabel ?? "Involved"} {i.SequenceNumber} on {OwnerLabel(i.OwnerType)} {i.OwnerNumber}",
                $"/{OwnerPath(i.OwnerType)}/{i.OwnerRecordNumber}",
                i.InvolvedOn ?? i.LinkedAtUtc)));

        // Owners recorded on property involvements (D11). The agency filter limits them to the
        // reader's agency; the involvement read model, filtered by what the reader may see, gives the
        // report's number and path, so an owner on a report type the reader cannot read is left out.
        // Not listed without property read: a record type the user cannot read is left out, never shown empty.
        var ownedIds = _currentUser.HasPermission(Permissions.PropertyRead)
            ? await _db.PropertyInvolvements
                .AsNoTracking()
                .Where(p => p.OwnerNameId == request.NameId)
                .Select(p => p.Id)
                .ToListAsync(cancellationToken)
            : new List<Guid>();
        if (ownedIds.Count > 0)
        {
            var ownedRows = await _db.InvolvementReadModels
                .AsNoTracking()
                .Where(i => ownedIds.Contains(i.Id))
                .WhereVisibleTo(access, _db)
                .ToListAsync(cancellationToken);
            var owned = await InvolvementDtoMapper.ToDtosAsync(_db, ownedRows, cancellationToken);
            links.AddRange(owned
                .Where(i => i.OwnerRecordNumber is not null)
                .Select(i => new NameLinkDto(
                    NameLinkRecordTypes.PropertyOwner, i.Id,
                    $"Owner of property ({i.RoleLabel ?? "involved"}) on {OwnerLabel(i.OwnerType)} {i.OwnerNumber}",
                    $"/{OwnerPath(i.OwnerType)}/{i.OwnerRecordNumber}",
                    i.InvolvedOn ?? i.LinkedAtUtc)));
        }

        // The driver and owner a report records for a vehicle on it (roadmap 1.9, D12), as the property owners: the agency
        // filter limits them to the reader's agency, the read model filtered by what the reader may see gives the report.
        // Not listed without the vehicle read.
        var vehicleLinks = _currentUser.HasPermission(Permissions.VehicleRead)
            ? await _db.VehicleInvolvements
                .AsNoTracking()
                .Where(v => v.DriverNameId == request.NameId || v.OwnerNameId == request.NameId)
                .Select(v => new { v.Id, Driver = v.DriverNameId == request.NameId, Owner = v.OwnerNameId == request.NameId })
                .ToListAsync(cancellationToken)
            : [];
        if (vehicleLinks.Count > 0)
        {
            var linkedIds = vehicleLinks.Select(v => v.Id).ToList();
            var vehicleRows = await _db.InvolvementReadModels
                .AsNoTracking()
                .Where(i => linkedIds.Contains(i.Id))
                .WhereVisibleTo(access, _db)
                .ToListAsync(cancellationToken);
            var onReports = await InvolvementDtoMapper.ToDtosAsync(_db, vehicleRows, cancellationToken);
            foreach (var i in onReports.Where(i => i.OwnerRecordNumber is not null))
            {
                var link = vehicleLinks.First(v => v.Id == i.Id);
                var where = $"({i.RoleLabel ?? "involved"}) on {OwnerLabel(i.OwnerType)} {i.OwnerNumber}";
                var path = $"/{OwnerPath(i.OwnerType)}/{i.OwnerRecordNumber}";
                if (link.Driver)
                    links.Add(new NameLinkDto(NameLinkRecordTypes.VehicleDriver, i.Id, $"Driver of a vehicle {where}", path, i.InvolvedOn ?? i.LinkedAtUtc));
                if (link.Owner)
                    links.Add(new NameLinkDto(NameLinkRecordTypes.VehicleOwner, i.Id, $"Owner of a vehicle {where}", path, i.InvolvedOn ?? i.LinkedAtUtc));
            }
        }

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
