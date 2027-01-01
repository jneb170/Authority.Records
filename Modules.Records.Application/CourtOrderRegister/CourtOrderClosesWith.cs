using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Cases;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// What closes with each report an order seals, or an order to destroy lets the agency keep closed (D16), for a custodian of records to look at before they
/// confirm its scope (roadmap 1.20; 3.3, amendments B5 (4) and B15 (g)): a seal closes the whole report, with whoever and whatever else is on it. Null for an
/// order the caller may not see. An order that seals nothing has nothing in it.
/// </summary>
/// <remarks>
/// It shows what the caller could open anyway, record by record, and counts the rest. Audited as a view of the order: the register's rows never name a record
/// an order may reach (D21). That a restricted report was opened, and whose name behind a pseudonym was shown, is on rows of the report's own
/// (<see cref="CourtOrderRecordTrail"/>).
/// </remarks>
[RequiresPermission(Permissions.RestrictedSealed)]
[Audited(AuditKind.View, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record GetCourtOrderClosesWithQuery(Guid Id) : IRequest<CourtOrderClosesWithDto?>;

/// <param name="Reports">One for each incident the order seals, its case with it: a case is never sealed without its report.</param>
/// <param name="ReportsNotShown">Incidents the order seals that the caller cannot open.</param>
/// <param name="FilingsThatStay">
/// Filings to the prosecutor against the order's subject that name no arrest, on a case the order leaves open: nothing on the order closes them, so they stay
/// to be read. One that goes with a record the order removes is not among them.
/// </param>
/// <param name="FilingsThatStayNotShown">How many more there are that the caller cannot open.</param>
public sealed record CourtOrderClosesWithDto(
    Guid OrderId,
    IReadOnlyList<CourtOrderClosingReportDto> Reports,
    int ReportsNotShown,
    IReadOnlyList<CourtOrderClosingFilingDto> FilingsThatStay,
    int FilingsThatStayNotShown);

/// <summary>What one sealed incident takes with it.</summary>
/// <param name="OtherPeople">
/// The people on the report who are not the order's subject, whoever drove or owned a vehicle on it or owned an item among them; null when the caller cannot read name records, or when a victim on the report has a pseudonym and
/// the caller may not see the name.
/// </param>
/// <param name="OtherPeopleNotShown">How many more there are, or how many there are in all when <paramref name="OtherPeople"/> is null.</param>
/// <param name="LoseTheirReport">Arrests and citations linked to the report that the order neither seals nor removes: they stay open, and no longer show it.</param>
/// <param name="Case">
/// The case on the report, which is not read without it, with its filings but those that go with an arrest or a citation the order removes; null when there is none
/// the caller can open.
/// </param>
/// <param name="Evidence">Items of evidence taken in from the report, by their tag.</param>
/// <param name="Warrants">Warrants entered from the report or its case. A warrant itself is not sealed.</param>
/// <param name="NotShown">How many more arrests, citations, cases, items, warrants, vehicles and pieces of property there are that the caller cannot open.</param>
/// <param name="Vehicles">
/// Vehicles whose latest status in this agency the report gave (owner, 24 December 2026): once it is sealed the status is closed with it, and everybody
/// else reads the one before, so a car this report says was recovered reads as stolen again. The custodian can enter the status again, with no source, before
/// or after; the seal does not wait for it.
/// </param>
/// <param name="StolenProperty">
/// Property the report says was stolen or recovered: where the agency tells the others of the jurisdiction that it reports a piece stolen, that notice goes
/// quiet once the report is sealed.
/// </param>
public sealed record CourtOrderClosingReportDto(
    Guid IncidentId,
    long? RecordNumber,
    IReadOnlyList<CourtOrderCandidatePersonDto>? OtherPeople,
    int OtherPeopleNotShown,
    IReadOnlyList<CourtOrderClosingRecordDto> LoseTheirReport,
    CourtOrderClosingCaseDto? Case,
    IReadOnlyList<CourtOrderClosingEvidenceDto> Evidence,
    IReadOnlyList<CourtOrderClosingWarrantDto> Warrants,
    int NotShown,
    IReadOnlyList<CourtOrderClosingVehicleDto> Vehicles,
    IReadOnlyList<CourtOrderClosingPropertyDto> StolenProperty);

/// <param name="Status">The status the report gave, in the agency's words.</param>
/// <param name="EffectiveDate">The day it took effect.</param>
public sealed record CourtOrderClosingVehicleDto(Guid VehicleId, long RecordNumber, string? Status, DateTime EffectiveDate);

/// <param name="Role">Stolen or recovered, in the agency's words.</param>
public sealed record CourtOrderClosingPropertyDto(Guid PropertyItemId, long RecordNumber, string? Role);

/// <param name="RecordType"><c>Arrest</c> or <c>Citation</c>.</param>
/// <param name="IsSubjects">Whether it is of the order's subject; null when that cannot be told (<see cref="CourtOrderClosingReportDto.OtherPeople"/> is not shown, or
/// the name index matches nobody to the subject).</param>
public sealed record CourtOrderClosingRecordDto(string RecordType, Guid RecordId, long RecordNumber, bool? IsSubjects);

/// <param name="IsOpen">Neither suspended nor closed.</param>
/// <param name="AssignedToName">Who works it; null when nobody is assigned.</param>
/// <param name="AssignedUnit">The unit it is assigned to, where it is to one.</param>
public sealed record CourtOrderClosingCaseDto(
    Guid CaseId, string Status, bool IsOpen, Guid? AssignedToUserId, string? AssignedToName, string? AssignedUnit,
    IReadOnlyList<CourtOrderClosingFilingDto> Filings);

/// <param name="IsSubjects">Whether its defendant is the order's subject; null when that cannot be told.</param>
/// <param name="Disclosures">How many times records were disclosed to the prosecutor on it.</param>
public sealed record CourtOrderClosingFilingDto(
    Guid CaseId, Guid FilingId, int Number, string Status, DateTime? FiledAtUtc, bool? IsSubjects, int Disclosures);

/// <param name="IsInCustody">False once the item was released, destroyed or otherwise disposed of.</param>
public sealed record CourtOrderClosingEvidenceDto(Guid EvidenceItemId, string TagNumber, bool IsInCustody);

public sealed record CourtOrderClosingWarrantDto(Guid WarrantId, long RecordNumber, string Status);

public sealed class GetCourtOrderClosesWithValidator : AbstractValidator<GetCourtOrderClosesWithQuery>
{
    public GetCourtOrderClosesWithValidator() => RuleFor(q => q.Id).NotEmpty();
}

public sealed class GetCourtOrderClosesWithHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IUserLookupService users, CourtOrderRecordTrail trail)
    : IRequestHandler<GetCourtOrderClosesWithQuery, CourtOrderClosesWithDto?>
{
    public async Task<CourtOrderClosesWithDto?> Handle(GetCourtOrderClosesWithQuery request, CancellationToken cancellationToken)
    {
        CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access).FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken);
        if (order is null)
            return null;

        if (!order.ScopeLines.Any(l => l.Seals))
            return new CourtOrderClosesWithDto(order.Id, [], 0, [], 0);
        // What does not stay open as it is: the records it seals, and those an order to destroy removes whole or takes the person out of.
        var closing = order.ScopeLines.Where(l => l.Seals || CourtOrders.TakesAway(l.Disposition)).ToList();

        var person = await CourtOrderCandidateSearch.PersonAsync(db, access, tenant.GetJurisdictionId(), order, cancellationToken);
        var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
        var reports = closing.Where(l => l.Seals && l.RecordType == CourtOrders.IncidentRecord).ToList();
        var shown = reports.Where(l => readable.Contains(l.Id)).ToList();
        var incidentIds = shown.Select(l => l.RecordId).ToList();
        // Who is on a report with a victim whose name is kept from the caller, and whether something on it is the subject's, is not theirs to know.
        var withheld = await CourtOrderInvolvements.WithheldAsync(
            db, currentUser, access, incidentIds.Select(id => (CourtOrders.IncidentRecord, id)), withArrests: false, cancellationToken);

        var people = await PeopleAsync(incidentIds, person, cancellationToken);
        var linked = await LinkedAsync(incidentIds, closing, cancellationToken);
        var cases = await CasesAsync(incidentIds, cancellationToken);
        var evidence = await EvidenceAsync(incidentIds, cancellationToken);
        var warrants = await WarrantsAsync(incidentIds, cases.IncidentOf, cancellationToken);
        var vehicles = await VehiclesAsync(incidentIds, cancellationToken);
        var property = await StolenPropertyAsync(incidentIds, cancellationToken);

        bool? IsSubjects(Guid incidentId, Guid? nameId) =>
            !access.CanReadNames || person.Count == 0 || withheld.Contains(incidentId) ? null : nameId is { } id && person.Contains(id);

        var filingRows = await WithoutThoseRemovedAsync(await db.CaseFilings.AsNoTracking().Include(f => f.Disclosures)
            .Where(f => f.DiscardedAtUtc == null && (incidentIds.Contains(f.IncidentId) || (f.ArrestId == null && person.Contains(f.DefendantNameId))))
            .ToListAsync(cancellationToken), order, cancellationToken);
        CourtOrderClosingFilingDto Filing(CaseFiling f) =>
            new(f.CaseId, f.Id, f.Number, f.Status, f.FiledAtUtc, IsSubjects(f.IncidentId, f.DefendantNameId), f.Disclosures.Count);

        var userNames = await users.GetDisplayNamesAsync(cases.Seen.Values.Select(c => c.PrimaryInvestigatorUserId).OfType<Guid>().Distinct(), cancellationToken);
        var units = await CaseListMapper.UnitLabelsAsync(db, cases.Seen.Values.Select(c => c.AssignedUnitId), cancellationToken);

        var items = shown.Select(line =>
        {
            var id = line.RecordId;
            var others = people[id].ToList();
            var tellsPeople = access.CanReadNames && !withheld.Contains(id);
            var seenPeople = tellsPeople ? others.Select(o => o.Seen).OfType<CourtOrderCandidatePersonDto>().ToList() : null;
            var closing = cases.Seen.GetValueOrDefault(id);
            var arrestsAndCitations = linked[id].ToList();
            var itemsOnIt = evidence[id].ToList();
            var warrantsOnIt = warrants[id].ToList();
            var vehiclesOnIt = vehicles[id].ToList();
            var propertyOnIt = property[id].ToList();
            return new CourtOrderClosingReportDto(
                id, line.RecordNumber,
                seenPeople?.OrderBy(p => p.LastOrBusinessName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.FirstName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p.RecordNumber).ToList(),
                others.Count - (seenPeople?.Count ?? 0),
                arrestsAndCitations.Where(r => r.RecordNumber is not null)
                    .Select(r => new CourtOrderClosingRecordDto(r.RecordType, r.RecordId, r.RecordNumber!.Value, IsSubjects(id, r.NameId)))
                    .OrderBy(r => r.RecordType, StringComparer.Ordinal).ThenBy(r => r.RecordNumber).ToList(),
                closing is null ? null : new CourtOrderClosingCaseDto(
                    closing.Id, closing.Status, Enum.TryParse<CaseStatus>(closing.Status, out var status) && CaseStatuses.IsOpen(status),
                    closing.PrimaryInvestigatorUserId, closing.PrimaryInvestigatorUserId is { } who ? userNames.GetValueOrDefault(who) : null,
                    closing.AssignedUnitId is { } unit ? units.GetValueOrDefault(unit) : null,
                    filingRows.Where(f => f.CaseId == closing.Id).OrderBy(f => f.Number).Select(Filing).ToList()),
                itemsOnIt.Select(e => e.Seen).OfType<CourtOrderClosingEvidenceDto>().OrderBy(e => e.TagNumber, StringComparer.Ordinal).ToList(),
                warrantsOnIt.Select(w => w.Seen).OfType<CourtOrderClosingWarrantDto>().OrderBy(w => w.RecordNumber).ToList(),
                arrestsAndCitations.Count(r => r.RecordNumber is null)
                    + (closing is null && cases.IncidentOf.Values.Contains(id) ? 1 : 0)
                    + itemsOnIt.Count(e => e.Seen is null)
                    + warrantsOnIt.Count(w => w.Seen is null)
                    + vehiclesOnIt.Count(v => v.Seen is null)
                    + propertyOnIt.Count(p => p.Seen is null),
                vehiclesOnIt.Select(v => v.Seen).OfType<CourtOrderClosingVehicleDto>().OrderBy(v => v.RecordNumber).ToList(),
                propertyOnIt.Select(p => p.Seen).OfType<CourtOrderClosingPropertyDto>().OrderBy(p => p.RecordNumber).ThenBy(p => p.Role, StringComparer.Ordinal).ToList());
        }).OrderBy(r => r.RecordNumber).ThenBy(r => r.IncidentId).ToList();

        var (staying, notShown) = await StayingAsync(filingRows, order, closing, person, cancellationToken);
        await RecordShownAsync(items, cancellationToken);
        return new CourtOrderClosesWithDto(order.Id, items, reports.Count - shown.Count,
            staying.OrderBy(f => f.CaseId).ThenBy(f => f.Number).Select(Filing).ToList(), notShown);
    }

    /// <summary>
    /// Who is on each report was shown, and what was taken in from it: as when the report itself is opened, that a restricted one was, and each victim shown by
    /// their true name, is in the trail on rows of the report's own.
    /// </summary>
    private async Task RecordShownAsync(IReadOnlyList<CourtOrderClosingReportDto> reports, CancellationToken cancellationToken)
    {
        var screens = await ScreenPseudonyms.LoadAsync(db, currentUser, reports.Select(r => (Guid?)r.IncidentId), cancellationToken,
            asking: reports.SelectMany(r => r.OtherPeople ?? []).Select(p => (Guid?)p.NameId));
        foreach (var report in reports)
        {
            var scope = trail.OpenScope();
            using (AuditScope.Enter(scope))
                foreach (var shown in report.OtherPeople ?? [])
                    screens.For(report.IncidentId).Person(shown.NameId);
            await trail.RecordOpenAsync(
                AuditSubject.ById(AuditSubjects.Incident, report.IncidentId), (nameof(GetIncidentByIdQuery), AuditKind.View), scope, cancellationToken);
        }
    }

    /// <summary>
    /// The people on each report but the subject, each once, with the name record of those the caller may see. An offender or a victim of its crime data counts, linked
    /// to the report as a person or not, and so does who drove or owned a vehicle on it, or owned an item: shown to whoever may read what names them. A merge
    /// leaves a line on the retired name where the report already lists the survivor: that is one person too.
    /// </summary>
    private async Task<ILookup<Guid, (Guid NameId, CourtOrderCandidatePersonDto? Seen)>> PeopleAsync(
        IReadOnlyList<Guid> incidentIds, IReadOnlySet<Guid> person, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var on = (await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && incidentIds.Contains(x.OwnerId) && x.UnlinkedAtUtc == null && !x.IsDeleted)
                .Select(x => new { x.OwnerId, x.NameId }).ToListAsync(cancellationToken))
            .Concat(await db.Incidents.AsNoTracking().ReadToDecide(access).Where(i => incidentIds.Contains(i.Id))
                .SelectMany(i => i.Offenders, (i, o) => new { OwnerId = i.Id, o.NameId }).Where(o => o.NameId != null)
                .Select(o => new { o.OwnerId, NameId = o.NameId!.Value }).ToListAsync(cancellationToken))
            .Concat(await db.Incidents.AsNoTracking().ReadToDecide(access).Where(i => incidentIds.Contains(i.Id))
                .SelectMany(i => i.Victims, (i, v) => new { OwnerId = i.Id, v.NameId }).Where(v => v.NameId != null)
                .Select(v => new { v.OwnerId, NameId = v.NameId!.Value }).ToListAsync(cancellationToken))
            .Select(x => (x.OwnerId, x.NameId, MayBeTold: true))
            .Concat((await CourtOrderDriversAndOwners.OnAsync(db, access, InvolvementOwnerTypes.Incident, incidentIds, cancellationToken))
                .Select(x => (OwnerId: x.RecordId, x.NameId, MayBeTold: access.MayBeTold(x.ByVehicle))))
            .Where(x => !person.Contains(x.NameId)).ToList();
        var survivorOf = await CourtOrderInvolvements.SurvivorsAsync(db, access, on.Select(x => x.NameId).ToList(), cancellationToken);
        var people = on.GroupBy(x => (x.OwnerId, NameId: survivorOf[x.NameId])).Select(g => (g.Key.OwnerId, g.Key.NameId, MayBeTold: g.Any(x => x.MayBeTold))).ToList();
        var nameIds = people.Select(x => x.NameId).Distinct().ToList();
        var seen = await db.NameReadModels.AsNoTracking().WhereVisibleTo(access).Where(n => nameIds.Contains(n.Id))
            .Select(n => new CourtOrderCandidatePersonDto(n.Id, n.RecordNumber, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth))
            .ToDictionaryAsync(n => n.NameId, cancellationToken);
        return people.ToLookup(x => x.OwnerId, x => (x.NameId, x.MayBeTold ? seen.GetValueOrDefault(x.NameId) : null));
    }

    /// <summary>
    /// The arrests and citations on each report that the order neither seals nor removes, with the number of those the caller may open. A deleted one shows nobody its
    /// report today, so it loses nothing.
    /// </summary>
    private async Task<ILookup<Guid, (string RecordType, Guid RecordId, Guid? NameId, long? RecordNumber)>> LinkedAsync(
        IReadOnlyList<Guid> incidentIds, IReadOnlyList<CourtOrderScopeLine> closing, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var staying = (await CourtOrderSealing.LinkedAsync(db, access, incidentIds, cancellationToken))
            .Where(l => !closing.Any(c => c.RecordType == l.RecordType && c.RecordId == l.RecordId)).ToList();
        var arrestIds = staying.Where(l => l.RecordType == CourtOrders.ArrestRecord).Select(l => l.RecordId).Distinct().ToList();
        var citationIds = staying.Where(l => l.RecordType == CourtOrders.CitationRecord).Select(l => l.RecordId).Distinct().ToList();
        var numbers = await db.Arrests.AsNoTracking().WhereVisibleTo(access).Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.RecordNumber }).ToDictionaryAsync(a => a.Id, a => a.RecordNumber, cancellationToken);
        foreach (var citation in await db.Citations.AsNoTracking().WhereVisibleTo(access).Where(c => citationIds.Contains(c.Id))
                     .Select(c => new { c.Id, c.RecordNumber }).ToListAsync(cancellationToken))
            numbers[citation.Id] = citation.RecordNumber;
        var deleted = (await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => a.IsDeleted && arrestIds.Contains(a.Id)).Select(a => a.Id)
                .ToListAsync(cancellationToken))
            .Concat(await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => c.IsDeleted && citationIds.Contains(c.Id)).Select(c => c.Id)
                .ToListAsync(cancellationToken))
            .ToHashSet();
        return staying.Where(l => !deleted.Contains(l.RecordId)).ToLookup(l => l.IncidentId,
            l => (l.RecordType, l.RecordId, l.NameId, numbers.TryGetValue(l.RecordId, out var number) ? number : (long?)null));
    }

    /// <summary>The case of each report the caller may open, by its report, and the report of every case there is on them.</summary>
    private async Task<(IReadOnlyDictionary<Guid, ReadModels.CaseReadModel> Seen, IReadOnlyDictionary<Guid, Guid> IncidentOf)> CasesAsync(
        IReadOnlyList<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var all = await db.Cases.AsNoTracking().ReadToDecide(access).Where(c => incidentIds.Contains(c.IncidentId))
            .ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        var seen = await db.CaseReadModels.AsNoTracking().WhereVisibleTo(access).Where(c => incidentIds.Contains(c.IncidentId)).ToListAsync(cancellationToken);
        return (seen.ToDictionary(c => c.IncidentId), all);
    }

    private async Task<ILookup<Guid, (Guid Id, CourtOrderClosingEvidenceDto? Seen)>> EvidenceAsync(
        IReadOnlyList<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var on = db.EvidenceItems.AsNoTracking()
            .Where(e => e.AgencyId == access.AgencyId && e.OwnerType == InvolvementOwnerTypes.Incident && incidentIds.Contains(e.OwnerId));
        var seen = await on.WhereVisibleTo(access).Select(e => new { e.Id, e.TagNumber, e.Status }).ToDictionaryAsync(e => e.Id, cancellationToken);
        return (await on.Select(e => new { e.Id, e.OwnerId }).ToListAsync(cancellationToken)).ToLookup(e => e.OwnerId, e => (e.Id,
            seen.TryGetValue(e.Id, out var item) ? new CourtOrderClosingEvidenceDto(item.Id, item.TagNumber, item.Status != EvidenceStatus.Disposed) : null));
    }

    /// <summary>
    /// The vehicles whose latest status in the agency came from one of the reports: what everybody else reads of them changes with the seal. Asked of every
    /// entry that everybody reads, whoever may open the vehicle; one the caller may not open is counted. An entry that another seal keeps to the custodian is no
    /// latest status to anybody else: what they read is the one before it (PR 10d).
    /// </summary>
    private async Task<ILookup<Guid, (Guid Id, CourtOrderClosingVehicleDto? Seen)>> VehiclesAsync(IReadOnlyList<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var sealedRecords = SealedRecords.Ids(db);
        var standing = db.VehicleStatusEntries.AsNoTracking().Where(e => e.AgencyId == access.AgencyId && e.RemovedAtUtc == null && !e.IsFromSealedReport
            && (e.SourceOwnerId == null || incidentIds.Contains(e.SourceOwnerId.Value) || !sealedRecords.Contains(e.SourceOwnerId.Value)));
        var touched = standing.Where(e => e.SourceOwnerId != null && incidentIds.Contains(e.SourceOwnerId.Value)).Select(e => e.VehicleId);
        var latest = (await standing.Where(e => touched.Contains(e.VehicleId))
                .Select(e => new { e.VehicleId, e.StatusId, e.EffectiveDate, e.RecordedAtUtc, e.SourceOwnerId }).ToListAsync(cancellationToken))
            .GroupBy(e => e.VehicleId).Select(g => g.OrderBy(e => e.EffectiveDate).ThenBy(e => e.RecordedAtUtc).Last())
            .Where(e => e.SourceOwnerId is { } source && incidentIds.Contains(source)).ToList();
        var ids = latest.Select(e => e.VehicleId).ToList();
        var seen = !access.CanReadVehicles || ids.Count == 0
            ? []
            : await db.Vehicles.AsNoTracking().Where(v => ids.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.RecordNumber, cancellationToken);
        var statusIds = latest.Select(e => e.StatusId).Distinct().ToList();
        var labels = await db.PicklistItems.AsNoTracking().Where(p => statusIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
        return latest.ToLookup(e => e.SourceOwnerId!.Value, e => (e.VehicleId,
            seen.TryGetValue(e.VehicleId, out var number)
                ? new CourtOrderClosingVehicleDto(e.VehicleId, number, labels.GetValueOrDefault(e.StatusId), e.EffectiveDate)
                : null));
    }

    /// <summary>The property each report says was stolen or recovered; a piece the caller may not open is counted.</summary>
    private async Task<ILookup<Guid, (Guid Id, CourtOrderClosingPropertyDto? Seen)>> StolenPropertyAsync(IReadOnlyList<Guid> incidentIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var roles = await db.PicklistItems.AsNoTracking()
            .Where(p => p.AgencyId == access.AgencyId && p.PicklistType == PicklistTypes.PropertyInvolvementRole
                        && (p.Value == NibrsCodes.LossStolen || p.Value == NibrsCodes.LossRecovered))
            .ToDictionaryAsync(p => p.Id, p => p.Label, cancellationToken);
        var roleIds = roles.Keys.ToList();
        var on = await db.PropertyInvolvements.AsNoTracking()
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && incidentIds.Contains(x.OwnerId) && roleIds.Contains(x.RoleId))
            .Select(x => new { x.OwnerId, x.PropertyItemId, x.RoleId }).Distinct().ToListAsync(cancellationToken);
        var ids = on.Select(x => x.PropertyItemId).Distinct().ToList();
        var seen = !access.CanReadProperty || ids.Count == 0
            ? []
            : await db.PropertyItems.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.RecordNumber, cancellationToken);
        return on.ToLookup(x => x.OwnerId, x => (x.PropertyItemId,
            seen.TryGetValue(x.PropertyItemId, out var number) ? new CourtOrderClosingPropertyDto(x.PropertyItemId, number, roles.GetValueOrDefault(x.RoleId)) : null));
    }

    private async Task<ILookup<Guid, (Guid Id, CourtOrderClosingWarrantDto? Seen)>> WarrantsAsync(
        IReadOnlyList<Guid> incidentIds, IReadOnlyDictionary<Guid, Guid> incidentOfCase, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var caseIds = incidentOfCase.Keys.ToList();
        var on = (await db.Warrants.AsNoTracking().ReadToDecide(access)
                .Where(w => !w.IsDeleted && ((w.IncidentId != null && incidentIds.Contains(w.IncidentId.Value)) || (w.CaseId != null && caseIds.Contains(w.CaseId.Value))))
                .Select(w => new { w.Id, w.IncidentId, w.CaseId }).ToListAsync(cancellationToken));
        var ids = on.Select(w => w.Id).ToList();
        var seen = await db.Warrants.AsNoTracking().WhereVisibleTo(access).Where(w => ids.Contains(w.Id))
            .Select(w => new { w.Id, w.RecordNumber, w.WarrantStatus }).ToDictionaryAsync(w => w.Id, cancellationToken);
        return on.SelectMany(w => new[] { w.IncidentId, w.CaseId is { } c && incidentOfCase.TryGetValue(c, out var report) ? report : null }
                .OfType<Guid>().Where(incidentIds.Contains).Distinct().Select(incidentId => (IncidentId: incidentId, w.Id)))
            .ToLookup(w => w.IncidentId, w => (w.Id,
                seen.TryGetValue(w.Id, out var item) ? new CourtOrderClosingWarrantDto(item.Id, item.RecordNumber, item.WarrantStatus.ToString()) : null));
    }

    /// <summary>
    /// Of <paramref name="filings"/>, the subject's with no arrest whose case neither the order nor another seal closes: those the caller may open and tell
    /// the defendant of, and how many more.
    /// </summary>
    /// <param name="closing">The lines of <paramref name="order"/> that seal their record, remove it or take the person out of it.</param>
    private async Task<(IReadOnlyList<CaseFiling> Shown, int NotShown)> StayingAsync(
        IReadOnlyList<CaseFiling> filings, CourtOrder order, IReadOnlyList<CourtOrderScopeLine> closing, IReadOnlySet<Guid> person,
        CancellationToken cancellationToken)
    {
        var access = db.Access;
        var ids = closing.Select(l => l.RecordId).ToHashSet();
        // The person is taken out of a report with its case, unless the order keeps the case: its filings are left then, by somebody's decision.
        var takenOutOf = closing.Where(l => CourtOrders.TakesPersonOut(l.Disposition)).Select(l => l.RecordId).ToHashSet();
        var kept = order.ScopeLines.Where(l => l.RecordType == CourtOrders.CaseRecord && !closing.Contains(l)).Select(l => l.RecordId).ToHashSet();
        var staying = filings.Where(f => f.ArrestId is null && person.Contains(f.DefendantNameId) && !ids.Contains(f.CaseId)
            && (!ids.Contains(f.IncidentId) || (takenOutOf.Contains(f.IncidentId) && kept.Contains(f.CaseId)))).ToList();
        if (staying.Count == 0)
            return ([], 0);
        var recordIds = staying.SelectMany(f => new[] { f.IncidentId, f.CaseId }).Distinct().ToList();
        var sealedAlready = await SealedRecords.Ids(db).Where(id => recordIds.Contains(id)).ToListAsync(cancellationToken);
        staying.RemoveAll(f => sealedAlready.Contains(f.IncidentId) || sealedAlready.Contains(f.CaseId));
        var caseIds = staying.Select(f => f.CaseId).Distinct().ToList();
        var seen = await db.CaseReadModels.AsNoTracking().WhereVisibleTo(access).Where(c => caseIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(cancellationToken);
        var withheld = await CourtOrderInvolvements.WithheldAsync(
            db, currentUser, access, staying.Select(f => (CourtOrders.CaseRecord, f.CaseId)), withArrests: false, cancellationToken);
        // That the order's subject is the defendant is what the list says, so whoever reads no name records is given the count alone.
        var shown = access.CanReadNames ? staying.Where(f => seen.Contains(f.CaseId) && !withheld.Contains(f.CaseId)).ToList() : [];
        return (shown, staying.Count - shown.Count);
    }

    /// <summary>
    /// Of <paramref name="filings"/>, those that go with no arrest or citation the order removes: one that names the arrest goes with it. One that names none, against
    /// the person of such a record and on a report that record is on, is taken to be for it when the order is carried out: it goes too, or the order waits until
    /// somebody says on the filing which record it is for. It never just stays.
    /// </summary>
    private async Task<List<CaseFiling>> WithoutThoseRemovedAsync(List<CaseFiling> filings, CourtOrder order, CancellationToken cancellationToken)
    {
        var removed = order.ScopeLines
            .Where(l => l.Disposition == CourtOrders.Remove && l.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord).ToList();
        if (filings.Count == 0 || removed.Count == 0)
            return filings;
        // Whom each record is of, as the carry-out asks it.
        var personOf = await CourtOrderRepeat.PersonNamesAsync(db, db.Access, CourtOrderRemovedRecord.Of(removed), cancellationToken);
        var on = await CourtOrderSealing.LinkedAsync(db, db.Access, filings.Select(f => f.IncidentId).Distinct().ToList(), cancellationToken);
        var gone = removed.SelectMany(line => on.Where(r => r.RecordType == line.RecordType && r.RecordId == line.RecordId)
            .SelectMany(r => personOf[line.Id].Select(name => (r.IncidentId, name)))).ToHashSet();
        return filings.Where(f => f.ArrestId is { } arrest ? !removed.Any(l => l.RecordId == arrest) : !gone.Contains((f.IncidentId, f.DefendantNameId))).ToList();
    }
}
