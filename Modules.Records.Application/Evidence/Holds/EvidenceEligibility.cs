using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Evidence;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Application.Evidence.Holds;

/// <summary>
/// When an agency's evidence may be looked at for disposal (roadmap 1.11, D12 and D13), worked out on read from its rules, the law's
/// floors and what the records say, and never stored: a report reopened, a rule made stricter or a prosecution recorded again moves the
/// date at once. Read past what the caller may see, as the holds are (<see cref="EvidenceHoldFacts"/>, with the same care).
/// </summary>
/// <remarks>
/// <c>ReportClosed</c> counts from the day the last of these ended: each report that lists the item, each incident an arrest or citation
/// that lists it is linked to, each case on those incidents, and each prosecution recorded as concluded on them (rulings, 22 December
/// 2026). One of them still open, or closed before its time was kept, gives no day. A voided report counts from its release, and one that
/// does not list the item itself counts for nothing, as it holds nothing.
/// </remarks>
internal sealed class EvidenceEligibility
{
    private readonly IApplicationDbContext _db;
    private readonly IReadOnlyDictionary<string, EvidenceRetentionRule> _rules;
    private readonly IReadOnlyList<EvidenceRetentionFloor> _floors;
    private readonly ILookup<string, string> _law;
    private readonly TimeZoneInfo _zone;
    private readonly DateOnly _today;

    private EvidenceEligibility(IApplicationDbContext db, AgencySettings settings, TimeZoneInfo zone, DateOnly today)
    {
        _db = db;
        _rules = EvidenceRetentionRules.FromSetting(settings.Effective(ConfigurationKeys.EvidenceRetentionRules));
        _floors = settings.EvidenceFloors;
        _zone = zone;
        _today = today;
        // The law is cited to an agency of its own state only; one that left is told what it still does, and until when.
        _law = settings.State.EvidenceRetentionFloors.Select(f => (f.RetentionClass, f.Text))
            .Concat(settings.FormerStates.Where(s => s.Code != settings.State.Code).SelectMany(s => new StateProfile(s.Code).EvidenceRetentionFloors
                .Select(f => (f.RetentionClass, Text: $"{f.Asks}: the rule of {new StateProfile(s.Code).Name}, which the agency left, until {Day(s.UntilUtc):yyyy-MM-dd}"))))
            .ToLookup(l => l.RetentionClass, l => l.Text);
    }

    /// <summary>For the active agency, as it stands now and on its own calendar.</summary>
    public static async Task<EvidenceEligibility> ReadAsync(
        IApplicationDbContext db, IAgencyTimeZoneProvider timeZones, Guid agencyId, CancellationToken cancellationToken) => new(
        db, await AgencySettings.ReadAsync(db, agencyId, cancellationToken), timeZones.GetTimeZone(agencyId),
        EvidenceItemRules.AgencyDate(timeZones, agencyId, DateTime.UtcNow));

    /// <summary>
    /// Of <paramref name="items"/>, those in storage, not reported missing, under no hold, whose day has come (D13), but for one kept until a
    /// later day and one whose destruction waits for its witness. The whole query loses the soft-delete and
    /// visibility filters, as with <see cref="EvidenceHoldFacts.WhereOnHold"/>.
    /// </summary>
    public IQueryable<EvidenceItem> WhereEligible(IQueryable<EvidenceItem> items)
    {
        // The kinds of item with the same days go together, so the query asks about each day once, not about each kind.
        var kinds = Enum.GetValues<EvidenceCustodyReason>()
            .SelectMany(reason => EvidenceRetentionClasses.All, (reason, name) =>
                (Reason: reason, Class: name, Cutoffs: EvidenceRetention.CutoffsOn(_today, reason, name, _rules, _floors)))
            .Where(k => k.Cutoffs is not null)
            .ToList();
        if (kinds.Count == 0)
            return items.Where(_ => false);

        var ended = Ended(_db, EvidenceHoldFacts.Listed(_db));
        var concluded = Concluded(_db, EvidenceHoldFacts.Listed(_db));
        var branches = new List<Expression<Func<EvidenceItem, bool>>>();
        foreach (var sameEnd in kinds.GroupBy(k => k.Cutoffs!.EndedBy))
        {
            var taken = SearchPredicates.Any(sameEnd.GroupBy(k => (k.Reason, k.Cutoffs!.TakenInBy)).Select(same =>
            {
                var reason = same.Key.Reason;
                var classes = same.Select(k => k.Class).ToList();
                var before = AgencyTimeZone.DayStartUtc(same.Key.TakenInBy.AddDays(1), _zone);
                return (Expression<Func<EvidenceItem, bool>>)(i => i.CustodyReason == reason && classes.Contains(i.RetentionClass) && i.SubmittedAtUtc < before);
            }).ToList());
            if (sameEnd.Key is not { } endedBy)
            {
                branches.Add(taken);
                continue;
            }
            var endedBefore = AgencyTimeZone.DayStartUtc(endedBy.AddDays(1), _zone);
            branches.Add(SearchPredicates.Both(taken, i =>
                ended.Any(e => e.PropertyItemId == i.PropertyItemId)
                && !ended.Any(e => e.PropertyItemId == i.PropertyItemId && (e.AtUtc == null || e.AtUtc >= endedBefore))
                && !concluded.Any(c => c.PropertyItemId == i.PropertyItemId && c.On > endedBy)));
        }
        return EvidenceHoldFacts.WhereNotOnHold(_db, items.Where(i => i.Status == EvidenceStatus.InStorage && i.PendingMissingEventId == null
                && i.DisposedKind == null && (i.ReviewOn == null || i.ReviewOn <= _today)))
            .Where(SearchPredicates.Any(branches));
    }

    /// <summary>
    /// How long each of <paramref name="items"/> is kept, by the item's id. The day is told only to a reader who sees every report that
    /// decides it (D24): taken with the rule, it is the day a report closed or a prosecution ended. A case counts as its incident, as it
    /// does for its hold.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, EvidenceRetentionDto>> ForItemsAsync(
        IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return new Dictionary<Guid, EvidenceRetentionDto>();
        var property = items.Select(i => i.PropertyItemId).Distinct().ToList();
        var listed = EvidenceHoldFacts.Listed(_db).Where(p => property.Contains(p.PropertyItemId));
        var ended = await Ended(_db, listed).ToListAsync(cancellationToken);
        var concluded = await Concluded(_db, listed).ToListAsync(cancellationToken);
        var reports = ended.Concat<OfReport>(concluded).SelectMany(r => new[] { (r.ReportType, r.ReportId), (r.ListedOnType, r.ListedOnId) }).Distinct();
        var visible = await EvidenceItemViews.VisibleReportsAsync(_db, reports, cancellationToken);
        // Through a report they see, as a hold is named (EvidenceHoldViews): else the day would tell of a link to one out of their sight.
        bool Seen(OfReport r) => visible.Contains(r.ReportId) && visible.Contains(r.ListedOnId);

        return items.ToDictionary(i => i.Id, i =>
        {
            var ends = ended.Where(e => e.PropertyItemId == i.PropertyItemId).ToList();
            var conclusions = concluded.Where(c => c.PropertyItemId == i.PropertyItemId).ToList();
            var day = EligibleOn(i, ends, conclusions);
            return new EvidenceRetentionDto(
                EvidenceRetention.RulesFor(i.CustodyReason, i.RetentionClass, _rules, _floors).Select(r => r.ToString()).Distinct().ToList(),
                _law[i.RetentionClass].ToList(),
                EligibleOn(i, ends.Where(Seen).ToList(), conclusions.Where(Seen).ToList()) == day ? day : null);
        });
    }

    /// <summary>
    /// Where the agency's rules leave each of <paramref name="items"/>, by the item's id, for the disposition workflow to decide with
    /// (<see cref="EvidenceDispositionRules"/>): past the reader's sight, and never told but as a rule's code.
    /// </summary>
    public async Task<IReadOnlyDictionary<Guid, EvidenceRetentionStanding>> StandingsAsync(
        IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken)
    {
        var property = items.Select(i => i.PropertyItemId).Distinct().ToList();
        var listed = EvidenceHoldFacts.Listed(_db).Where(p => property.Contains(p.PropertyItemId));
        var ended = (await Ended(_db, listed).ToListAsync(cancellationToken)).ToLookup(e => e.PropertyItemId);
        var concluded = (await Concluded(_db, listed).ToListAsync(cancellationToken)).ToLookup(c => c.PropertyItemId);
        return items.ToDictionary(i => i.Id, i =>
        {
            var ends = ended[i.PropertyItemId].ToList();
            var days = ends.Where(e => e.AtUtc is not null).Select(e => Day(e.AtUtc!.Value)).Concat(concluded[i.PropertyItemId].Select(c => c.On)).ToList();
            return EvidenceRetention.StandingOf(i.CustodyReason, i.RetentionClass, Day(i.SubmittedAtUtc),
                new EvidenceEnds(ends.Count > 0 && ends.All(e => e.HasEnded), ends.Any(e => e.HasEnded && e.AtUtc is null), days.Count == 0 ? null : days.Max()),
                _rules, _floors);
        });
    }

    /// <summary>
    /// Those of <paramref name="records"/> (incidents, arrests, citations and cases that a court order is to take away) without which an item in custody
    /// could be looked at for disposal sooner: its days count from the end of one, or of its prosecution, and from nothing as late that stays
    /// (roadmap 1.20 PR 4d). Left out are an item whose day has come, and one that something else keeps when they are gone: a hold somebody placed, or
    /// another prosecution that is pending, whose end its days then count from. Past the reader's sight: only the records are told, never the item or the day.
    /// </summary>
    /// <param name="filingsOf">Arrests that stay and whose filings go, as those of a mistaken identity whose place nobody takes: an incident that an
    /// arrest was taken off since reaches the end of its prosecution through the filing alone.</param>
    public async Task<IReadOnlySet<Guid>> KeptLongerByAsync(
        IReadOnlyCollection<Guid> records, IReadOnlyCollection<Guid> filingsOf, CancellationToken cancellationToken)
    {
        var listed = EvidenceHoldFacts.Listed(_db);
        var property = await Ended(_db, listed)
            .Where(e => records.Contains(e.RecordId) || records.Contains(e.ReportId) || records.Contains(e.ListedOnId)).Select(e => e.PropertyItemId)
            .Concat(Concluded(_db, listed)
                .Where(c => records.Contains(c.RecordId) || records.Contains(c.ReportId) || records.Contains(c.ListedOnId)
                    || (c.IsThroughFiling && filingsOf.Contains(c.ReportId))).Select(c => c.PropertyItemId))
            .Distinct().ToListAsync(cancellationToken);
        var keeping = new HashSet<Guid>();
        if (property.Count == 0)
            return keeping;

        listed = listed.Where(p => property.Contains(p.PropertyItemId));
        var placed = EvidenceHoldFacts.InForce(_db);
        var keptStill = EvidenceHoldFacts.Derived(_db, listed).Where(h => h.Reason == EvidenceHoldReason.ProsecutionPending && !records.Contains(h.SourceId))
            .Select(h => h.PropertyItemId)
            .Concat(listed.Where(p => !records.Contains(p.OwnerId) && placed.Any(h => h.OwnerId == p.OwnerId && h.OwnerType == p.OwnerType)).Select(p => p.PropertyItemId));
        var agencyId = _db.Access.AgencyId;
        var items = await _db.EvidenceItems.AsNoTracking()
            .Where(i => i.AgencyId == agencyId && i.Status != EvidenceStatus.Disposed && property.Contains(i.PropertyItemId)
                && !placed.Any(h => h.EvidenceItemId == i.Id) && !keptStill.Any(id => id == i.PropertyItemId))
            .ToListAsync(cancellationToken);
        var ended = (await Ended(_db, listed).ToListAsync(cancellationToken)).ToLookup(e => e.PropertyItemId);
        var concluded = (await Concluded(_db, listed).ToListAsync(cancellationToken)).ToLookup(c => c.PropertyItemId);
        IEnumerable<Guid> Going(OfReport r) => new[] { r.RecordId, r.ReportId, r.ListedOnId }.Where(records.Contains)
            .Concat(r is ConclusionOf { IsThroughFiling: true } && filingsOf.Contains(r.ReportId) ? [r.ReportId] : []);

        foreach (var item in items)
        {
            var (ends, conclusions) = (ended[item.PropertyItemId].ToList(), concluded[item.PropertyItemId].ToList());
            var day = EligibleOn(item, ends, conclusions);
            var without = EligibleOn(item, ends.Where(e => !Going(e).Any()).ToList(), conclusions.Where(c => !Going(c).Any()).ToList());
            // No day at all is later than any: something has not ended, or nobody kept when it did.
            if (without is not null && (day is null || (day > _today && without < day)))
                keeping.UnionWith(ends.Concat<OfReport>(conclusions).SelectMany(Going));
        }
        return keeping;
    }

    /// <summary>The law's floors for the agency, those of a state it left lately included, and its date now.</summary>
    public IReadOnlyList<EvidenceRetentionFloor> Floors => _floors;
    public DateOnly Today => _today;

    /// <summary>The day the item was taken in, on the agency's calendar.</summary>
    public DateOnly TakenInOn(EvidenceItem item) => Day(item.SubmittedAtUtc);

    private DateOnly? EligibleOn(EvidenceItem item, IReadOnlyCollection<EndOf> ends, IReadOnlyCollection<ConclusionOf> conclusions)
    {
        var endedOn = ends.Count > 0 && ends.All(e => e.AtUtc is not null)
            ? ends.Select(e => Day(e.AtUtc!.Value)).Concat(conclusions.Select(c => c.On)).Max()
            : (DateOnly?)null;
        return EvidenceRetention.EligibleOn(item.CustodyReason, item.RetentionClass, Day(item.SubmittedAtUtc), endedOn, _rules, _floors);
    }

    private DateOnly Day(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone));

    /// <summary>What a report says of a property item, with the report that lists the item, through which it is on it.</summary>
    private abstract class OfReport
    {
        public Guid PropertyItemId { get; init; }
        public string ReportType { get; init; } = string.Empty;
        public Guid ReportId { get; init; }

        /// <summary>The record whose end it is, or that leads to it: the report, or a case of it.</summary>
        public Guid RecordId { get; init; }
        public string ListedOnType { get; init; } = string.Empty;
        public Guid ListedOnId { get; init; }
    }

    /// <summary>When something that keeps a property item ended: null while it has not, or when nobody kept the time.</summary>
    private sealed class EndOf : OfReport
    {
        public DateTime? AtUtc { get; init; }

        /// <summary>It ended, though nobody may have kept when: a report closed, or a case, before its time was.</summary>
        public bool HasEnded { get; init; }
    }

    private sealed class ConclusionOf : OfReport
    {
        public DateOnly On { get; init; }

        /// <summary>A filing of the incident leads to it, whether or not its arrest is still linked there.</summary>
        public bool IsThroughFiling { get; init; }
    }

    /// <summary>
    /// The property items of <paramref name="listed"/> whose days count from an end of a report of <paramref name="reportIds"/>, with that
    /// report: what a link that ends would leave out of the count (<see cref="EvidenceHoldFacts.ThroughLinksAsync"/>). An end whose time
    /// nobody kept is one too: it gives no day, so without it there would be one.
    /// </summary>
    internal static async Task<IEnumerable<(Guid PropertyItemId, string ReportType, Guid ReportId)>> CountedAsync(IApplicationDbContext db,
        IQueryable<PropertyInvolvement> listed, IReadOnlyCollection<Guid> reportIds, CancellationToken cancellationToken)
    {
        var ended = await Ended(db, listed).Where(e => reportIds.Contains(e.ReportId)).ToListAsync(cancellationToken);
        var concluded = await Concluded(db, listed).Where(c => reportIds.Contains(c.ReportId)).ToListAsync(cancellationToken);
        return ended.Concat<OfReport>(concluded).Select(r => (r.PropertyItemId, r.ReportType, r.ReportId));
    }

    /// <summary>The agency's reports that are not deleted, whoever may see them.</summary>
    private static (IQueryable<Incident> Incidents, IQueryable<Arrest> Arrests, IQueryable<Citation> Citations) Reports(IApplicationDbContext db) => (
        db.Incidents.ReadToDecide(db.Access).Where(r => !r.IsDeleted),
        db.Arrests.ReadToDecide(db.Access).Where(r => !r.IsDeleted),
        db.Citations.ReadToDecide(db.Access).Where(r => !r.IsDeleted));

    /// <summary>
    /// The end of each report on the items of <paramref name="listed"/> and of each case on their incidents. <c>ClosedAtUtc</c> counts
    /// only on a report that is Closed or Archived: an image from before the column can reopen a report and leave the time behind. One
    /// it then closed again keeps that older time, which nothing here can tell (the specification's rollback note).
    /// </summary>
    private static IQueryable<EndOf> Ended(IApplicationDbContext db, IQueryable<PropertyInvolvement> listed)
    {
        var access = db.Access;
        var released = EvidenceHoldFacts.Releases(db, EvidenceHoldReleaseKind.VoidedReport);
        var (incidentsOf, _, _) = EvidenceHoldFacts.On(db, listed);
        var (incidents, arrests, citations) = Reports(db);
        var cases = db.Cases.ReadToDecide(access).Where(c => !c.IsDeleted);

        var ofIncidents = incidentsOf.Join(incidents, p => p.ReportId, r => r.Id, (p, r) => new { p, r })
            .Where(x => x.r.Status != RecordStatus.Voided || x.p.OwnerId == x.r.Id)
            .Select(x => new EndOf
            {
                PropertyItemId = x.p.PropertyItemId, ReportType = InvolvementOwnerTypes.Incident, ReportId = x.r.Id, RecordId = x.r.Id,
                ListedOnType = x.p.OwnerType, ListedOnId = x.p.OwnerId,
                AtUtc = x.r.Status == RecordStatus.Voided ? released.Where(v => v.OwnerId == x.r.Id).Max(v => (DateTime?)v.RecordedAtUtc)
                    : x.r.Status == RecordStatus.Closed || x.r.Status == RecordStatus.Archived ? x.r.ClosedAtUtc : null,
                HasEnded = x.r.Status == RecordStatus.Voided ? released.Any(v => v.OwnerId == x.r.Id)
                    : x.r.Status == RecordStatus.Closed || x.r.Status == RecordStatus.Archived,
            });
        var ofArrests = listed.Where(p => p.OwnerType == InvolvementOwnerTypes.Arrest).Join(arrests, p => p.OwnerId, r => r.Id, (p, r) => new EndOf
        {
            PropertyItemId = p.PropertyItemId, ReportType = InvolvementOwnerTypes.Arrest, ReportId = r.Id, RecordId = r.Id,
            ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
            AtUtc = r.Status == RecordStatus.Voided ? released.Where(v => v.OwnerId == r.Id).Max(v => (DateTime?)v.RecordedAtUtc)
                : r.Status == RecordStatus.Closed || r.Status == RecordStatus.Archived ? r.ClosedAtUtc : null,
            HasEnded = r.Status == RecordStatus.Voided ? released.Any(v => v.OwnerId == r.Id)
                : r.Status == RecordStatus.Closed || r.Status == RecordStatus.Archived,
        });
        var ofCitations = listed.Where(p => p.OwnerType == InvolvementOwnerTypes.Citation).Join(citations, p => p.OwnerId, r => r.Id, (p, r) => new EndOf
        {
            PropertyItemId = p.PropertyItemId, ReportType = InvolvementOwnerTypes.Citation, ReportId = r.Id, RecordId = r.Id,
            ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
            AtUtc = r.Status == RecordStatus.Voided ? released.Where(v => v.OwnerId == r.Id).Max(v => (DateTime?)v.RecordedAtUtc)
                : r.Status == RecordStatus.Closed || r.Status == RecordStatus.Archived ? r.ClosedAtUtc : null,
            HasEnded = r.Status == RecordStatus.Voided ? released.Any(v => v.OwnerId == r.Id)
                : r.Status == RecordStatus.Closed || r.Status == RecordStatus.Archived,
        });
        var ofCases = incidentsOf.Join(cases, p => p.ReportId, c => c.IncidentId, (p, c) => new EndOf
        {
            PropertyItemId = p.PropertyItemId, ReportType = InvolvementOwnerTypes.Incident, ReportId = c.IncidentId, RecordId = c.Id,
            ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
            AtUtc = c.Status == CaseStatus.Closed ? c.ClosedAtUtc : null,
            HasEnded = c.Status == CaseStatus.Closed,
        });
        return ofIncidents.Concat(ofArrests).Concat(ofCitations).Concat(ofCases);
    }

    /// <summary>
    /// The day each prosecution the items lead to was recorded as concluded, the last record on each report counting: on an arrest or
    /// citation on the item, on an incident for its case's filings, and on an arrest one of those filings names. One nobody recorded is
    /// pending, and holds the item. A deleted report's no longer counts, as it no longer holds (who deleted it could release a hold:
    /// <see cref="EvidenceReportGuard.EndLinksAsync"/>), but for an arrest a filing still names.
    /// </summary>
    private static IQueryable<ConclusionOf> Concluded(IApplicationDbContext db, IQueryable<PropertyInvolvement> listed)
    {
        var (incidentsOf, arrestsOf, citationsOf) = EvidenceHoldFacts.On(db, listed);
        var (incidents, arrests, citations) = Reports(db);
        var filed = incidentsOf.Join(EvidenceHoldFacts.SentFilings(db).Where(f => f.ArrestId != null), p => p.ReportId, f => f.IncidentId,
            (p, f) => new { p.PropertyItemId, ReportId = f.ArrestId!.Value, RecordId = f.CaseId, p.OwnerType, p.OwnerId, IsThroughFiling = true });
        return incidentsOf.Where(p => incidents.Any(r => r.Id == p.ReportId))
            .Concat(arrestsOf.Where(p => arrests.Any(r => r.Id == p.ReportId)))
            .Concat(citationsOf.Where(p => citations.Any(r => r.Id == p.ReportId)))
            .Select(p => new { p.PropertyItemId, p.ReportId, RecordId = p.ReportId, p.OwnerType, p.OwnerId, IsThroughFiling = false })
            .Concat(filed)
            .Join(EvidenceHoldFacts.Conclusions(db), p => p.ReportId, r => r.OwnerId!.Value, (p, r) => new ConclusionOf
            {
                PropertyItemId = p.PropertyItemId, ReportType = r.OwnerType!, ReportId = p.ReportId, RecordId = p.RecordId,
                ListedOnType = p.OwnerType, ListedOnId = p.OwnerId,
                On = r.ProsecutionConcludedOn!.Value, IsThroughFiling = p.IsThroughFiling,
            });
    }
}
