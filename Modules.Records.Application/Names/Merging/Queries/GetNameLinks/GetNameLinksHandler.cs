using Modules.Records.Application.Evidence.Dispositions;
using Modules.Records.Application.Release.Pseudonyms;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Involvements;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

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
        // The records a link ties the name to, where it is part of a report (roadmap 1.27): their types and ids, by link id.
        var onReport = new Dictionary<Guid, IReadOnlyList<(string OwnerType, Guid OwnerId)>>();
        // The person as a filing or a contact shows them, which it matches with the victim by its own copy.
        var copies = new Dictionary<Guid, IReadOnlyList<(string? Name, DateTime? Born)>>();

        links.AddRange((await _db.ArrestReadModels
                .AsNoTracking()
                .WhereVisibleTo(access)
                .Where(a => a.JurisdictionId == jurisdictionId && a.NameId == request.NameId)
                .Select(a => new { a.Id, a.RecordNumber, a.ArrestNum, a.ArrestedAt })
                .ToListAsync(cancellationToken))
            .Select(a => new NameLinkDto(NameLinkRecordTypes.Arrest, a.Id, $"Arrest {a.ArrestNum}", $"{ArrestPath}/{a.RecordNumber}", a.ArrestedAt)));

        links.AddRange((await _db.CitationReadModels
                .AsNoTracking()
                .WhereVisibleTo(access)
                .Where(c => c.JurisdictionId == jurisdictionId && c.DefendantNameId == request.NameId)
                .Select(c => new { c.Id, c.RecordNumber, c.CitationNum, c.IssueDate })
                .ToListAsync(cancellationToken))
            .Select(c => new NameLinkDto(NameLinkRecordTypes.Citation, c.Id, $"Citation {c.CitationNum}", $"{CitationPath}/{c.RecordNumber}", c.IssueDate)));

        // The agency filter limits filings to the reader's agency; a filing is part of a case (roadmap 1.3), and only of one
        // within the reader's case read scope (PR 5).
        var visibleCases = _db.CaseReadModels.WhereVisibleTo(access);
        var filings = !access.CanReadCases ? [] : await _db.CaseFilings
            .AsNoTracking().WhereArrestOpenTo(access)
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
            // A filing against a victim who was arrested too says which incident they are on: withheld as the filing itself
            // names them by the pseudonym (CaseFilingPseudonyms).
            var defendant = await _db.Names.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(n => n.Id == request.NameId)
                .Select(n => new { n.FirstName, n.MiddleName, n.LastOrBusinessName, n.DateOfBirth })
                .FirstOrDefaultAsync(cancellationToken);
            var recorded = (await CaseFilingPseudonyms.CopiesAsync(_db, incidentIds, cancellationToken))
                .Where(c => c.NameId == request.NameId).ToLookup(c => c.IncidentId, c => (c.Name, c.Born));
            foreach (var f in filings)
            {
                onReport[f.Id] = [(InvolvementOwnerTypes.Incident, f.IncidentId)];
                copies[f.Id] = [.. recorded[f.IncidentId], (defendant is null ? null
                    : ScreenSubstitution.PrintedName(defendant.FirstName, defendant.MiddleName, defendant.LastOrBusinessName), defendant?.DateOfBirth)];
            }
            links.AddRange(filings
                .Where(f => incidents.ContainsKey(f.IncidentId))
                .Select(f => new NameLinkDto(
                    NameLinkRecordTypes.CaseFiling, f.Id,
                    $"Filing {f.Number} on incident {incidents[f.IncidentId].IncidentNum}",
                    $"/app/cases/by-incident/{incidents[f.IncidentId].RecordNumber}",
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

        // Field contacts (roadmap 1.17, D22): those of the reader's agency they can see, each line by what this person was to it and
        // nobody else on it (D9). A contact linked to an incident on which
        // the person has a pseudonym, or to an arrest or a citation on one, is withheld as a report is, since its own view shows them by it.
        var onContacts = await _db.FieldContacts
            .AsNoTracking()
            .WhereVisibleTo(access)
            .SelectMany(c => c.Persons, (c, p) => new
            {
                p.Id, p.NameId, p.Role, ContactId = c.Id, c.RecordNumber, c.ContactedAtUtc, c.ContactedAtOffsetMinutes,
                First = p.Snapshot != null ? p.Snapshot.FirstName : null, Middle = p.Snapshot != null ? p.Snapshot.MiddleName : null,
                Last = p.Snapshot != null ? p.Snapshot.LastOrBusinessName : null, Born = p.Snapshot != null ? p.Snapshot.DateOfBirth : null,
            })
            .Where(x => x.NameId == request.NameId)
            .ToListAsync(cancellationToken);
        // By the copy the contact keeps of them too, as the contact's view asks: a duplicate of the victim's record is hidden there.
        foreach (var c in onContacts)
        {
            onReport[c.Id] = [(FieldContact.RecordType, c.ContactId)];
            copies[c.Id] = [(ScreenSubstitution.PrintedName(c.First, c.Middle, c.Last), c.Born)];
        }
        links.AddRange(onContacts.Select(c => new NameLinkDto(
            NameLinkRecordTypes.FieldContactPerson, c.Id,
            $"{c.Role} on field contact {c.RecordNumber}",
            $"/app/field-contacts/by-number/{c.RecordNumber}",
            DateTime.SpecifyKind(c.ContactedAtUtc.AddMinutes(c.ContactedAtOffsetMinutes), DateTimeKind.Unspecified))));

        // Whom evidence goes back to (roadmap 1.11, D17): the reader's agency's disposition requests with an item they can see, for someone who
        // works on them. It ties the name to every report the items were taken in from.
        if (EvidenceRecipients.RequestsTo(_db, _currentUser, request.NameId) is { } evidenceRequests)
        {
            var returns = await evidenceRequests
                .Select(r => new
                {
                    r.Id, r.RecordNumber, r.RequestedAtUtc, ItemIds = r.Items.Select(i => i.EvidenceItemId).ToList(),
                    // As the request itself refuses a relink (EvidenceDispositionRequest.RequireChangeable).
                    IsFixed = r.Status == EvidenceDispositionStatus.Denied || r.Status == EvidenceDispositionStatus.Cancelled || r.Status == EvidenceDispositionStatus.Completed
                        || r.Items.Any(i => i.State == EvidenceDispositionItemState.CarriedOut),
                })
                .ToListAsync(cancellationToken);
            var evidenceIds = returns.SelectMany(r => r.ItemIds).Distinct().ToList();
            var takenInFrom = evidenceIds.Count == 0 ? [] : await _db.EvidenceItems.AsNoTracking()
                .Where(i => i.AgencyId == access.AgencyId && evidenceIds.Contains(i.Id))
                .Select(i => new { i.Id, i.OwnerType, i.OwnerId })
                .ToDictionaryAsync(i => i.Id, i => (i.OwnerType, i.OwnerId), cancellationToken);
            foreach (var r in returns)
                onReport[r.Id] = r.ItemIds.Where(takenInFrom.ContainsKey).Select(id => takenInFrom[id]).Distinct().ToList();
            // Withheld as well from a reader whom the request itself does not tell who it is to, on whichever incident they have the pseudonym.
            var unseen = returns.Count > 0
                && await EvidenceRecipients.IsUnseenAsync(_db, _currentUser, jurisdictionId, request.NameId, cancellationToken);
            links.AddRange(returns.Select(r => unseen ? new NameLinkDto(WithheldType, Guid.Empty, WithheldLink, string.Empty, null) : new NameLinkDto(
                NameLinkRecordTypes.EvidenceRecipient, r.Id, $"Recipient on evidence disposition request {r.RecordNumber}", $"{EvidenceDispositionPath}/{r.Id}", r.RequestedAtUtc, r.IsFixed)));
        }

        // NIBRS victims and offenders. The agency filter limits them to the reader's agency, and they are part of an
        // incident (roadmap 1.3). A two-argument SelectMany keeps the query free of APPLY, which SQLite can't run.
        var victims = await _db.Incidents
            .AsNoTracking()
            .WhereVisibleTo(access)
            .SelectMany(i => i.Victims, (i, v) => new { v.Id, v.NameId, v.SequenceNumber, IncidentId = i.Id, i.RecordNumber, i.IncidentNum, i.OccurredOn })
            .Where(x => x.NameId == request.NameId)
            .ToListAsync(cancellationToken);
        foreach (var v in victims)
            onReport[v.Id] = [(InvolvementOwnerTypes.Incident, v.IncidentId)];
        links.AddRange(victims.Select(v => new NameLinkDto(
            NameLinkRecordTypes.IncidentVictim, v.Id,
            $"NIBRS victim {v.SequenceNumber:000} on incident {v.IncidentNum}",
            $"{IncidentPath}/{v.RecordNumber}",
            v.OccurredOn)));

        var offenders = await _db.Incidents
            .AsNoTracking()
            .WhereVisibleTo(access)
            .SelectMany(i => i.Offenders, (i, o) => new { o.Id, o.NameId, o.SequenceNumber, IncidentId = i.Id, i.RecordNumber, i.IncidentNum, i.OccurredOn })
            .Where(x => x.NameId == request.NameId)
            .ToListAsync(cancellationToken);
        foreach (var o in offenders)
            onReport[o.Id] = [(InvolvementOwnerTypes.Incident, o.IncidentId)];
        links.AddRange(offenders.Select(o => new NameLinkDto(
            NameLinkRecordTypes.IncidentOffender, o.Id,
            $"NIBRS offender {o.SequenceNumber:00} on incident {o.IncidentNum}",
            $"{IncidentPath}/{o.RecordNumber}",
            o.OccurredOn)));

        var involvementRows = await _db.InvolvementReadModels
            .AsNoTracking()
            .Where(i => i.JurisdictionId == jurisdictionId && i.IndexType == MasterIndexTypes.Name && i.IndexEntryId == request.NameId)
            .WhereVisibleTo(access, _db)
            .ToListAsync(cancellationToken);
        var involvements = await InvolvementDtoMapper.ToDtosAsync(_db, involvementRows, cancellationToken);
        foreach (var i in involvements)
            onReport[i.Id] = [(i.OwnerType, i.OwnerId)];
        links.AddRange(involvements
            .Where(i => i.OwnerRecordNumber is not null)
            .Select(i => new NameLinkDto(
                NameLinkRecordTypes.Involvement, i.Id,
                $"{i.RoleLabel ?? "Involved"} {i.SequenceNumber} on {OwnerLabel(i.OwnerType)} {i.OwnerNumber}",
                $"{OwnerPath(i.OwnerType)}/{i.OwnerRecordNumber}",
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
            foreach (var i in owned)
                onReport[i.Id] = [(i.OwnerType, i.OwnerId)];
            links.AddRange(owned
                .Where(i => i.OwnerRecordNumber is not null)
                .Select(i => new NameLinkDto(
                    NameLinkRecordTypes.PropertyOwner, i.Id,
                    $"Owner of property ({i.RoleLabel ?? "involved"}) on {OwnerLabel(i.OwnerType)} {i.OwnerNumber}",
                    $"{OwnerPath(i.OwnerType)}/{i.OwnerRecordNumber}",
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
            foreach (var i in onReports)
                onReport[i.Id] = [(i.OwnerType, i.OwnerId)];
            foreach (var i in onReports.Where(i => i.OwnerRecordNumber is not null))
            {
                var link = vehicleLinks.First(v => v.Id == i.Id);
                var where = $"({i.RoleLabel ?? "involved"}) on {OwnerLabel(i.OwnerType)} {i.OwnerNumber}";
                var path = $"{OwnerPath(i.OwnerType)}/{i.OwnerRecordNumber}";
                if (link.Driver)
                    links.Add(new NameLinkDto(NameLinkRecordTypes.VehicleDriver, i.Id, $"Driver of a vehicle {where}", path, i.InvolvedOn ?? i.LinkedAtUtc));
                if (link.Owner)
                    links.Add(new NameLinkDto(NameLinkRecordTypes.VehicleOwner, i.Id, $"Owner of a vehicle {where}", path, i.InvolvedOn ?? i.LinkedAtUtc));
            }
        }

        return (await ScreenAsync(request.NameId, links, onReport, copies, cancellationToken))
            .OrderByDescending(l => l.Date).ThenBy(l => l.Description).ToList();
    }

    /// <summary>
    /// What a link to a report says when the name is a victim with a pseudonym on it and the reader may not see it: neither
    /// the record, the role nor why, so it tells no more than that something is withheld.
    /// </summary>
    public const string WithheldLink = "Withheld: a record you may not see this person on";

    /// <summary>The record type a withheld link carries in place of its own.</summary>
    public const string WithheldType = "Withheld";

    /// <summary>
    /// Victim pseudonyms (roadmap 1.27): a link from this name to a report on which the person is a victim with a
    /// pseudonym in force, in any role, is shown as withheld, never left out, to a reader who may not see the true name:
    /// it names no record, role or date, and cannot be moved. For one who may, the view is audited.
    /// </summary>
    private async Task<IReadOnlyList<NameLinkDto>> ScreenAsync(
        Guid nameId, List<NameLinkDto> links, Dictionary<Guid, IReadOnlyList<(string OwnerType, Guid OwnerId)>> onReport,
        Dictionary<Guid, IReadOnlyList<(string? Name, DateTime? Born)>> copies, CancellationToken cancellationToken)
    {
        if (onReport.Count == 0)
            return links;
        var incidentsOf = new Dictionary<(string, Guid), IReadOnlyList<Guid?>>();
        foreach (var owner in onReport.Values.SelectMany(o => o).Distinct())
            incidentsOf[owner] = await ScreenPseudonyms.IncidentsOfAsync(_db, owner.OwnerType, owner.OwnerId, cancellationToken);
        var screen = await ScreenPseudonyms.LoadAsync(_db, _currentUser, incidentsOf.Values.SelectMany(x => x), cancellationToken, asking: [nameId]);
        if (screen.IsEmpty)
            return links;
        // An entry among a report's people shows whoever it copied, which is the victim too where it was moved from their record to this one.
        return links.Select(link =>
            onReport.TryGetValue(link.RecordId, out var owners)
            && (copies.GetValueOrDefault(link.RecordId) ?? []).Append((null, null)) is var made
            && owners.Any(owner => screen.For(incidentsOf[owner]) is var shows
                && (link.RecordType == NameLinkRecordTypes.Involvement
                    ? shows.Listed(nameId) is { Hide: true }
                    : made.Any(copy => shows.Person(nameId, copy.Name, copy.Born) is { Hide: true })))
                ? new NameLinkDto(WithheldType, Guid.Empty, WithheldLink, string.Empty, null)
                : link).ToList();
    }

    private static string OwnerLabel(string ownerType) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => "incident",
        InvolvementOwnerTypes.Arrest => "arrest",
        InvolvementOwnerTypes.Citation => "citation",
        _ => "report"
    };

    /// <summary>An incident's address by its number: the React screen (classic retirement B4).</summary>
    private const string IncidentPath = "/app/incidents/by-number";

    /// <summary>An arrest's address by its number: the React screen (classic retirement B11).</summary>
    private const string ArrestPath = "/app/arrests/by-number";

    /// <summary>A citation's address by its number: the React screen (classic retirement B6).</summary>
    private const string CitationPath = "/app/citations/by-number";
    private const string EvidenceDispositionPath = "/app/evidence/dispositions";

    private static string OwnerPath(string ownerType) => ownerType switch
    {
        InvolvementOwnerTypes.Incident => IncidentPath,
        InvolvementOwnerTypes.Arrest => ArrestPath,
        InvolvementOwnerTypes.Citation => CitationPath,
        _ => IncidentPath
    };
}
