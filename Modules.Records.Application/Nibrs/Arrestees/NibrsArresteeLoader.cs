using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Nibrs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Nibrs.Arrestees;

/// <summary>An apprehension and how it is reported.</summary>
public sealed record NibrsClassifiedApprehension(NibrsApprehension Apprehension, NibrsArrestReport Report)
{
    public bool Contains(NibrsArrestSourceKind kind, Guid id) => Apprehension.Records.Any(r => r.Kind == kind && r.Id == id);
}

/// <summary>A link between an arrest or citation and an incident, with its NIBRS flag.</summary>
public sealed record NibrsRecordLink(NibrsArrestSourceKind Kind, Guid RecordId, Guid LinkId, Guid IncidentId, bool ReportAsArrestee);

/// <summary>
/// The arrests and citations a NIBRS view reads, grouped into apprehensions and classified, with
/// the incidents they are linked to (roadmap 1.2, specification section 2).
/// </summary>
/// <param name="Incidents">Every linked incident the agency filters let the loader see.</param>
/// <param name="Links">The links of every record loaded, including links to incidents not visible.</param>
public sealed record NibrsArrestSet(
    IReadOnlyList<NibrsClassifiedApprehension> Apprehensions,
    IReadOnlyDictionary<Guid, NibrsLinkedIncident> Incidents,
    IReadOnlyList<NibrsRecordLink> Links)
{
    public static NibrsArrestSet Empty { get; } = new([], new Dictionary<Guid, NibrsLinkedIncident>(), []);

    /// <summary>The incident's Arrestee Segments, numbered DE 40.</summary>
    public IReadOnlyList<NibrsArrestee> ArresteesOn(Guid incidentId) =>
        NibrsApprehensions.ArresteesOn(incidentId, Apprehensions.Select(a => (a.Apprehension, a.Report)));

    /// <summary>
    /// Linked records not reported yet (a draft arrest, an unissued citation) that will be this
    /// incident's arrestees once they are, for RMS-004.
    /// </summary>
    public IReadOnlyList<NibrsClassifiedApprehension> WaitingOn(Guid incidentId) =>
        Apprehensions
            .Where(a => a.Report.Kind == NibrsArrestReportKind.NotReportedYet
                        && a.Report.OnceReported is { Kind: NibrsArrestReportKind.Arrestee } once
                        && once.MultipleIndicators.ContainsKey(incidentId))
            .ToList();

    public NibrsClassifiedApprehension? Containing(NibrsArrestSourceKind kind, Guid id) =>
        Apprehensions.FirstOrDefault(a => a.Contains(kind, id));
}

/// <summary>
/// Loads apprehensions for a NIBRS view. Every read goes through the agency query filters and is also
/// pinned to the agency of <see cref="AgencyNibrsSettings"/>, so background work with no signed-in
/// user (the outbox processor, whose filters are jurisdiction-wide) builds the same apprehensions as a
/// request: names are shared across the jurisdiction, and another agency's arrest of the same person on
/// the same day is never grouped in. Links are tenant-scoped but not agency-owned, so they are reached
/// only through this agency's arrests and citations, and their incidents only through this agency's
/// incidents. Only <see cref="SameDayPeersAsync"/> sets a filter aside, the soft-delete one, to read the deleted
/// record it is given, inside the agency. A soft-deleted record is invisible, so it is never reported. An arrest or citation held
/// for a court order (roadmap 1.20, D29) is left out of every report but its own, whoever asks: the state had it from none when the
/// order was carried out.
/// </summary>
public static class NibrsArresteeLoader
{
    /// <summary>The records linked to <paramref name="incidentId"/>, with or without the arrestee flag, and the rest of their apprehensions.</summary>
    public static Task<NibrsArrestSet> ForIncidentAsync(IApplicationDbContext db, Incident incident, AgencyNibrsSettings settings, CancellationToken cancellationToken) =>
        ForIncidentAsync(db, incident.Id, incident.JurisdictionId, settings, cancellationToken);

    /// <inheritdoc cref="ForIncidentAsync(IApplicationDbContext, Incident, AgencyNibrsSettings, CancellationToken)"/>
    public static async Task<NibrsArrestSet> ForIncidentAsync(
        IApplicationDbContext db, Guid incidentId, Guid jurisdictionId, AgencyNibrsSettings settings, CancellationToken cancellationToken)
    {
        var arrestIds = await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => l.IncidentId == incidentId && l.JurisdictionId == jurisdictionId)
            .Select(l => l.ArrestId)
            .ToListAsync(cancellationToken);
        var citationIds = await db.IncidentCitationLinks.AsNoTracking()
            .Where(l => l.IncidentId == incidentId && l.JurisdictionId == jurisdictionId)
            .Select(l => l.CitationId)
            .ToListAsync(cancellationToken);

        return await LoadAsync(
            db, jurisdictionId, await db.NotHeldForCourtOrderAsync(arrestIds, cancellationToken),
            await db.NotHeldForCourtOrderAsync(citationIds, cancellationToken), settings, cancellationToken);
    }

    /// <summary>One arrest or citation and the rest of its apprehension.</summary>
    public static Task<NibrsArrestSet> ForRecordAsync(
        IApplicationDbContext db, Guid jurisdictionId, NibrsArrestSourceKind kind, Guid id, AgencyNibrsSettings settings, CancellationToken cancellationToken) =>
        kind == NibrsArrestSourceKind.Arrest
            ? LoadAsync(db, jurisdictionId, [id], [], settings, cancellationToken)
            : LoadAsync(db, jurisdictionId, [], [id], settings, cancellationToken);

    /// <summary>
    /// Every reportable arrest and citation of the agency whose DE 42 (its own local date) falls from <paramref name="from"/>
    /// to <paramref name="to"/>, with the rest of their apprehensions, grouped and classified (roadmap 1.15, D3 (b) and D19:
    /// a month's preparation finds its new Group B reports here, and the due counts count them). Classification only: the
    /// number checks a report's own check reads (<see cref="WithNumberChecksAsync"/>, two queries per apprehension) are left
    /// out, so build and check a Group B report through <see cref="ForRecordAsync"/>, as the tracker does. The window is read
    /// a day wider on the wall clock, then each record's own local date decides.
    /// </summary>
    public static async Task<NibrsArrestSet> ForWindowAsync(
        IApplicationDbContext db, Guid jurisdictionId, DateOnly from, DateOnly to, AgencyNibrsSettings settings, CancellationToken cancellationToken)
    {
        if (to < from)
            return NibrsArrestSet.Empty;

        var agencyId = settings.AgencyId;
        var fromWall = from.ToDateTime(TimeOnly.MinValue).AddDays(-1);
        var toWall = to.ToDateTime(TimeOnly.MinValue).AddDays(2);
        var arrests = await db.Arrests.AsNoTracking()
            .Where(a => a.JurisdictionId == jurisdictionId && a.AgencyId == agencyId
                        && (a.Status == RecordStatus.Open || a.Status == RecordStatus.Closed || a.Status == RecordStatus.Archived)
                        && a.ArrestedAt >= fromWall && a.ArrestedAt < toWall)
            .WhereNoCourtOrderHolds(db, a => a.Id)
            .ToListAsync(cancellationToken);
        var citations = await db.Citations.AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.IsIssued
                        && c.IssueDate >= fromWall && c.IssueDate < toWall)
            .WhereNoCourtOrderHolds(db, c => c.Id)
            .ToListAsync(cancellationToken);

        bool InWindow(DateOnly date) => date >= from && date <= to;
        arrests = arrests.Where(a => InWindow(Times(a, settings).Date)).ToList();
        citations = citations.Where(c => InWindow(Times(c, settings).Date)).ToList();
        if (arrests.Count == 0 && citations.Count == 0)
            return NibrsArrestSet.Empty;

        return await ClassifyAsync(db, jurisdictionId, arrests, citations, settings, numberChecks: false, cancellationToken);
    }

    private static async Task<NibrsArrestSet> LoadAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        IReadOnlyCollection<Guid> seedArrestIds,
        IReadOnlyCollection<Guid> seedCitationIds,
        AgencyNibrsSettings settings,
        CancellationToken cancellationToken)
    {
        if (seedArrestIds.Count == 0 && seedCitationIds.Count == 0)
            return NibrsArrestSet.Empty;

        var agencyId = settings.AgencyId;
        var arrests = await db.Arrests.AsNoTracking()
            .Where(a => seedArrestIds.Contains(a.Id) && a.JurisdictionId == jurisdictionId && a.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var citations = await db.Citations.AsNoTracking()
            .Where(c => seedCitationIds.Contains(c.Id) && c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId)
            .ToListAsync(cancellationToken);

        return await ClassifyAsync(db, jurisdictionId, arrests, citations, settings, numberChecks: true, cancellationToken);
    }

    /// <summary>
    /// <paramref name="arrests"/> and <paramref name="citations"/>, read inside the agency, with the rest of their
    /// apprehensions, grouped and classified; with <paramref name="numberChecks"/>, each apprehension's transaction number
    /// checked against the agency's other numbers as its report's check needs.
    /// </summary>
    private static async Task<NibrsArrestSet> ClassifyAsync(
        IApplicationDbContext db,
        Guid jurisdictionId,
        List<Arrest> arrests,
        List<Citation> citations,
        AgencyNibrsSettings settings,
        bool numberChecks,
        CancellationToken cancellationToken)
    {
        var agencyId = settings.AgencyId;

        // The other records of each reportable seed's apprehension: the same person, the same
        // agency-local day. Read a day either side in UTC, then compare local dates.
        var seeds = arrests.Select(a => Times(a, settings)).Concat(citations.Select(c => Times(c, settings)))
            .Where(t => t.Reportable && t.PersonId is not null)
            .ToList();
        if (seeds.Count > 0)
        {
            var people = seeds.Select(s => s.PersonId!.Value).Distinct().ToList();
            var days = seeds.Select(s => (s.PersonId!.Value, s.Date)).ToHashSet();
            var from = seeds.Min(s => s.Utc).AddDays(-2);
            var to = seeds.Max(s => s.Utc).AddDays(2);

            var moreArrests = await db.Arrests.AsNoTracking()
                .Where(a => a.JurisdictionId == jurisdictionId && a.AgencyId == agencyId && a.NameId != null && people.Contains(a.NameId.Value)
                            && a.ArrestedAt >= from && a.ArrestedAt <= to)
                .WhereNoCourtOrderHolds(db, a => a.Id)
                .ToListAsync(cancellationToken);
            var moreCitations = await db.Citations.AsNoTracking()
                .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.DefendantNameId != null && people.Contains(c.DefendantNameId.Value)
                            && c.IssueDate >= from && c.IssueDate <= to)
                .WhereNoCourtOrderHolds(db, c => c.Id)
                .ToListAsync(cancellationToken);

            arrests = arrests.Concat(moreArrests.Where(a => Times(a, settings) is { Reportable: true } t && days.Contains((t.PersonId!.Value, t.Date))))
                .DistinctBy(a => a.Id).ToList();
            citations = citations.Concat(moreCitations.Where(c => Times(c, settings) is { Reportable: true } t && days.Contains((t.PersonId!.Value, t.Date))))
                .DistinctBy(c => c.Id).ToList();
        }

        var arrestIds = arrests.Select(a => a.Id).ToList();
        var citationIds = citations.Select(c => c.Id).ToList();

        var links = (await db.IncidentArrestLinks.AsNoTracking()
                .Where(l => arrestIds.Contains(l.ArrestId) && l.JurisdictionId == jurisdictionId)
                .Select(l => new NibrsRecordLink(NibrsArrestSourceKind.Arrest, l.ArrestId, l.Id, l.IncidentId, l.ReportAsArrestee))
                .ToListAsync(cancellationToken))
            .Concat(await db.IncidentCitationLinks.AsNoTracking()
                .Where(l => citationIds.Contains(l.CitationId) && l.JurisdictionId == jurisdictionId)
                .Select(l => new NibrsRecordLink(NibrsArrestSourceKind.Citation, l.CitationId, l.Id, l.IncidentId, l.ReportAsArrestee))
                .ToListAsync(cancellationToken))
            .ToList();

        var incidentIds = links.Select(l => l.IncidentId).Distinct().ToList();
        var incidentRows = await db.Incidents.AsNoTracking()
            .Where(i => incidentIds.Contains(i.Id) && i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var incidents = new Dictionary<Guid, NibrsLinkedIncident>();
        foreach (var incident in incidentRows)
        {
            // DE 3 as the incident's report gives it: the occurrence date, else the date it was reported (post-MVP item 2).
            var occurred = await IncidentNibrsSupport.IncidentLocalDateAsync(db, incident, cancellationToken)
                           ?? IncidentNibrsSupport.ReportDate(incident, settings.TimeZone);
            var groupA = incident.Status != RecordStatus.Voided && incident.Offenses.Any(o => o.Offense?.Group == NibrsOffenseGroup.GroupA);
            incidents[incident.Id] = new NibrsLinkedIncident(incident.Id, incident.RecordNumber, incident.IncidentNum, groupA, DateOnly.FromDateTime(occurred));
        }

        var chargeCodes = await ChargeCodesAsync(db, jurisdictionId, arrestIds, citationIds, cancellationToken);

        IReadOnlyList<Guid> ArresteeIncidents(NibrsArrestSourceKind kind, Guid id) =>
            links.Where(l => l.Kind == kind && l.RecordId == id && l.ReportAsArrestee && incidents.ContainsKey(l.IncidentId))
                .Select(l => l.IncidentId).Distinct().ToList();

        var records = arrests.Select(a =>
            {
                var t = Times(a, settings);
                var charges = chargeCodes.GetValueOrDefault((NibrsArrestSourceKind.Arrest, a.Id), ChargeSummary.None);
                return new NibrsArrestRecord(NibrsArrestSourceKind.Arrest, a.Id, a.RecordNumber, a.ArrestNum, a.NameId, t.Utc, t.Date, t.Reportable,
                    a.NibrsArrestee, charges.Codes, ArresteeIncidents(NibrsArrestSourceKind.Arrest, a.Id), a.PrimaryIncidentId,
                    charges.NotReportable, charges.Undecided);
            })
            .Concat(citations.Select(c =>
            {
                var t = Times(c, settings);
                var charges = chargeCodes.GetValueOrDefault((NibrsArrestSourceKind.Citation, c.Id), ChargeSummary.None);
                return new NibrsArrestRecord(NibrsArrestSourceKind.Citation, c.Id, c.RecordNumber, c.CitationNum, c.DefendantNameId, t.Utc, t.Date, t.Reportable,
                    c.NibrsArrestee, charges.Codes, ArresteeIncidents(NibrsArrestSourceKind.Citation, c.Id), null,
                    charges.NotReportable, charges.Undecided);
            }))
            .ToList();

        var classified = new List<NibrsClassifiedApprehension>();
        foreach (var apprehension in NibrsApprehensions.Group(records))
        {
            var report = NibrsApprehensions.Classify(apprehension, incidents);
            var flagged = numberChecks
                ? await WithNumberChecksAsync(db, jurisdictionId, agencyId, apprehension, report, cancellationToken)
                : apprehension;
            classified.Add(new NibrsClassifiedApprehension(flagged, report));
        }

        return new NibrsArrestSet(classified, incidents, links);
    }

    /// <summary>
    /// The agency's reportable arrests and citations of the same person on the same agency-local day as the given
    /// records, which may be deleted: when a record leaves its apprehension (deleted), the records it was grouped with
    /// form an apprehension of their own, and the NIBRS tracker re-checks their reports. The given records are read
    /// ignoring only the soft-delete filter, inside the agency of <paramref name="settings"/>; the peers through every
    /// filter. A record with no person has no peers.
    /// </summary>
    public static async Task<(IReadOnlyList<Guid> Arrests, IReadOnlyList<Guid> Citations)> SameDayPeersAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> arrestIds, IReadOnlyCollection<Guid> citationIds,
        AgencyNibrsSettings settings, CancellationToken cancellationToken)
    {
        var agencyId = settings.AgencyId;
        var arrests = arrestIds.Count == 0 ? [] : await db.Arrests.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(a => arrestIds.Contains(a.Id) && a.JurisdictionId == jurisdictionId && a.AgencyId == agencyId)
            .ToListAsync(cancellationToken);
        var citations = citationIds.Count == 0 ? [] : await db.Citations.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
            .Where(c => citationIds.Contains(c.Id) && c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId)
            .ToListAsync(cancellationToken);

        var seeds = arrests.Select(a => Times(a, settings)).Concat(citations.Select(c => Times(c, settings)))
            .Where(t => t.PersonId is not null)
            .ToList();
        if (seeds.Count == 0)
            return ([], []);

        var people = seeds.Select(s => s.PersonId!.Value).Distinct().ToList();
        var days = seeds.Select(s => (s.PersonId!.Value, s.Date)).ToHashSet();
        var from = seeds.Min(s => s.Utc).AddDays(-2);
        var to = seeds.Max(s => s.Utc).AddDays(2);
        var peerArrests = await db.Arrests.AsNoTracking()
            .Where(a => a.JurisdictionId == jurisdictionId && a.AgencyId == agencyId && a.NameId != null && people.Contains(a.NameId.Value)
                        && a.ArrestedAt >= from && a.ArrestedAt <= to)
            .ToListAsync(cancellationToken);
        var peerCitations = await db.Citations.AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && c.DefendantNameId != null && people.Contains(c.DefendantNameId.Value)
                        && c.IssueDate >= from && c.IssueDate <= to)
            .ToListAsync(cancellationToken);

        return (
            peerArrests.Where(a => Times(a, settings) is { Reportable: true } t && days.Contains((t.PersonId!.Value, t.Date))).Select(a => a.Id).ToList(),
            peerCitations.Where(c => Times(c, settings) is { Reportable: true } t && days.Contains((t.PersonId!.Value, t.Date))).Select(c => c.Id).ToList());
    }

    /// <summary>When a record was made, as the report reads it, and whether it is reportable yet.</summary>
    private sealed record RecordTimes(Guid? PersonId, DateTime Utc, DateOnly Date, bool Reportable);

    /// <summary>DE 42 for an arrest: its date in its own zone.</summary>
    public static DateOnly LocalDate(Arrest arrest, AgencyNibrsSettings settings) => Times(arrest, settings).Date;

    /// <summary>DE 42 for a citation: its issue date in its own zone.</summary>
    public static DateOnly LocalDate(Citation citation, AgencyNibrsSettings settings) => Times(citation, settings).Date;

    private static RecordTimes Times(Arrest arrest, AgencyNibrsSettings settings)
    {
        var (utc, date) = Instant(arrest.ArrestedAt, arrest.ArrestedAtUtc, arrest.ArrestedAtOffsetMinutes, arrest.TimeZoneId, settings);
        return new RecordTimes(arrest.NameId, utc, date, arrest.Status is RecordStatus.Open or RecordStatus.Closed or RecordStatus.Archived && !arrest.IsDeleted);
    }

    private static RecordTimes Times(Citation citation, AgencyNibrsSettings settings)
    {
        var (utc, date) = Instant(citation.IssueDate, citation.IssuedAtUtc, citation.IssuedAtOffsetMinutes, citation.TimeZoneId, settings);
        return new RecordTimes(citation.DefendantNameId, utc, date, citation.IsIssued && !citation.IsDeleted);
    }

    /// <summary>
    /// The UTC instant and the record's own local date (DE 42): the stored UTC time with its offset
    /// (#134), or, for a record the backfill has not reached, the wall-clock time read in the
    /// agency's zone.
    /// </summary>
    private static (DateTime Utc, DateOnly Date) Instant(DateTime wallClock, DateTime? utc, short? offset, string? zoneId, AgencyNibrsSettings settings)
    {
        if (AgencyLocalTime.FromStored(utc, offset, zoneId) is { } stored)
            return (stored.Utc, DateOnly.FromDateTime(stored.Local));

        var local = DateTime.SpecifyKind(wallClock, DateTimeKind.Unspecified);
        DateTime instant;
        try
        {
            instant = TimeZoneInfo.ConvertTimeToUtc(local, settings.TimeZone);
        }
        catch (ArgumentException)
        {
            instant = DateTime.SpecifyKind(local, DateTimeKind.Utc);
        }

        return (instant, DateOnly.FromDateTime(local));
    }

    /// <summary>
    /// The NIBRS codes each record's charges map to: a reportable mapping's codes (or a legacy
    /// charge's UCR code), current and not federal-only. A not-reportable or local-decision mapping
    /// gives none.
    /// </summary>
    /// <summary>A record's charges as NIBRS reads them: the codes, and how many are not reported or left to the agency.</summary>
    private sealed record ChargeSummary(IReadOnlyList<string> Codes, int NotReportable, int Undecided)
    {
        public static ChargeSummary None { get; } = new([], 0, 0);
    }

    private static async Task<Dictionary<(NibrsArrestSourceKind, Guid), ChargeSummary>> ChargeCodesAsync(
        IApplicationDbContext db, Guid jurisdictionId, IReadOnlyCollection<Guid> arrestIds, IReadOnlyCollection<Guid> citationIds, CancellationToken cancellationToken)
    {
        var arrestRows = await (
                from link in db.ArrestChargeLinks.AsNoTracking()
                where arrestIds.Contains(link.ArrestId) && link.JurisdictionId == jurisdictionId
                join charge in db.Charges.AsNoTracking() on link.ChargeId equals charge.Id
                select new { RecordId = link.ArrestId, charge.NibrsMappingKind, charge.NibrsCandidateCodes, charge.UcrCode })
            .ToListAsync(cancellationToken);
        var citationRows = await (
                from link in db.CitationChargeLinks.AsNoTracking()
                where citationIds.Contains(link.CitationId) && link.JurisdictionId == jurisdictionId
                join charge in db.Charges.AsNoTracking() on link.ChargeId equals charge.Id
                select new { RecordId = link.CitationId, charge.NibrsMappingKind, charge.NibrsCandidateCodes, charge.UcrCode })
            .ToListAsync(cancellationToken);

        static ChargeSummary Summarize(IEnumerable<(NibrsMappingKind? Kind, string? Candidates, string? Ucr)> charges)
        {
            var list = charges.ToList();
            var codes = ReportableCodes(list.SelectMany(c => MappedCodes(c.Kind, c.Candidates, c.Ucr)));
            var notReportable = list.Count(c => c.Kind == NibrsMappingKind.NotReportable);
            var undecided = list.Count(c => c.Kind != NibrsMappingKind.NotReportable && !ReportableCodes(MappedCodes(c.Kind, c.Candidates, c.Ucr)).Any());
            return new ChargeSummary(codes, notReportable, undecided);
        }

        var result = new Dictionary<(NibrsArrestSourceKind, Guid), ChargeSummary>();
        foreach (var group in arrestRows.GroupBy(r => r.RecordId))
            result[(NibrsArrestSourceKind.Arrest, group.Key)] = Summarize(group.Select(r => (r.NibrsMappingKind, r.NibrsCandidateCodes, r.UcrCode)));
        foreach (var group in citationRows.GroupBy(r => r.RecordId))
            result[(NibrsArrestSourceKind.Citation, group.Key)] = Summarize(group.Select(r => (r.NibrsMappingKind, r.NibrsCandidateCodes, r.UcrCode)));
        return result;
    }

    /// <summary>The codes a charge's mapping names: a reportable mapping's, or a legacy charge's UCR code. Other mappings name none.</summary>
    public static IEnumerable<string> MappedCodes(NibrsMappingKind? kind, string? candidates, string? ucrCode) => kind switch
    {
        null => string.IsNullOrEmpty(ucrCode) ? [] : [ucrCode],
        NibrsMappingKind.Reportable => string.IsNullOrEmpty(candidates) ? [] : candidates.Split(','),
        _ => [],
    };

    /// <summary>Current NIBRS codes that can be an arrest offense (DE 45): not federal-only (650, 750), not 09C (670).</summary>
    public static IReadOnlyList<string> ReportableCodes(IEnumerable<string> codes) => codes
        .Select(c => NibrsOffenses.Find(c.Trim()))
        .OfType<NibrsOffense>()
        .Where(o => !o.FederalOnly && o.Code != "09C")
        .Select(o => o.Code)
        .Distinct()
        .ToList();

    /// <summary>
    /// Flags RMS-007 (another of the agency's arrests or citations, outside this apprehension, gives
    /// the same DE 41) and, for a Group B report, error 088 (DE 41 equals one of the agency's incident
    /// numbers). Candidates are narrowed in the database by the number without hyphens, then compared
    /// as DE 41 is derived.
    /// </summary>
    private static async Task<NibrsApprehension> WithNumberChecksAsync(
        IApplicationDbContext db, Guid jurisdictionId, Guid agencyId, NibrsApprehension apprehension, NibrsArrestReport report, CancellationToken cancellationToken)
    {
        if (report.EffectiveKind == NibrsArrestReportKind.NotReportable)
            return apprehension;

        var value = apprehension.TransactionNumber.Value;
        var key = NibrsTransactionNumber.Key(apprehension.Primary.Number);
        if (key.Length == 0)
            return apprehension;

        var own = apprehension.Records.Select(r => r.Id).ToList();
        var arrestNumbers = await db.Arrests.AsNoTracking()
            .Where(a => a.JurisdictionId == jurisdictionId && a.AgencyId == agencyId && !own.Contains(a.Id) && a.ArrestNum.ToUpper().Replace("-", "") == key)
            .Select(a => a.ArrestNum)
            .ToListAsync(cancellationToken);
        var citationNumbers = await db.Citations.AsNoTracking()
            .Where(c => c.JurisdictionId == jurisdictionId && c.AgencyId == agencyId && !own.Contains(c.Id) && c.CitationNum.ToUpper().Replace("-", "") == key)
            .Select(c => c.CitationNum)
            .ToListAsync(cancellationToken);
        var usedElsewhere = arrestNumbers.Concat(citationNumbers).Any(n => NibrsTransactionNumber.From(n).Value == value);

        var isIncidentNumber = false;
        if (report.EffectiveKind == NibrsArrestReportKind.GroupB)
        {
            var incidentNumbers = await db.Incidents.AsNoTracking()
                .Where(i => i.JurisdictionId == jurisdictionId && i.AgencyId == agencyId && i.IncidentNum.ToUpper().Replace("-", "") == key)
                .Select(i => i.IncidentNum)
                .ToListAsync(cancellationToken);
            isIncidentNumber = incidentNumbers.Any(n => n.Trim().ToUpperInvariant() == value);
        }

        return apprehension with { TransactionNumberUsedElsewhere = usedElsewhere, TransactionNumberIsAnIncidentNumber = isIncidentNumber };
    }
}
