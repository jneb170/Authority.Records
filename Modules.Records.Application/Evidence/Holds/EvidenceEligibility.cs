using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Evidence.Items;
using Modules.Records.Application.Nibrs.Submissions;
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
    private readonly TimeZoneInfo _zone;
    private readonly DateOnly _today;

    private EvidenceEligibility(IApplicationDbContext db, AgencySettings settings, TimeZoneInfo zone, DateOnly today)
    {
        _db = db;
        _rules = EvidenceRetentionRules.FromSetting(settings.Effective(ConfigurationKeys.EvidenceRetentionRules));
        _floors = settings.EvidenceFloors;
        _zone = zone;
        _today = today;
    }

    /// <summary>For the active agency, as it stands now and on its own calendar.</summary>
    public static async Task<EvidenceEligibility> ReadAsync(
        IApplicationDbContext db, IAgencyTimeZoneProvider timeZones, Guid agencyId, CancellationToken cancellationToken) => new(
        db, await AgencySettings.ReadAsync(db, agencyId, cancellationToken), timeZones.GetTimeZone(agencyId),
        EvidenceItemRules.AgencyDate(timeZones, agencyId, DateTime.UtcNow));

    /// <summary>
    /// Of <paramref name="items"/>, those in storage, under no hold, whose day has come (D13). The whole query loses the soft-delete and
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
                var before = NibrsDueReports.DayStartUtc(same.Key.TakenInBy.AddDays(1), _zone);
                return (Expression<Func<EvidenceItem, bool>>)(i => i.CustodyReason == reason && classes.Contains(i.RetentionClass) && i.SubmittedAtUtc < before);
            }).ToList());
            if (sameEnd.Key is not { } endedBy)
            {
                branches.Add(taken);
                continue;
            }
            var endedBefore = NibrsDueReports.DayStartUtc(endedBy.AddDays(1), _zone);
            branches.Add(SearchPredicates.Both(taken, i =>
                ended.Any(e => e.PropertyItemId == i.PropertyItemId)
                && !ended.Any(e => e.PropertyItemId == i.PropertyItemId && (e.AtUtc == null || e.AtUtc >= endedBefore))
                && !concluded.Any(c => c.PropertyItemId == i.PropertyItemId && c.On > endedBy)));
        }
        return EvidenceHoldFacts.WhereNotOnHold(_db, items.Where(i => i.Status == EvidenceStatus.InStorage)).Where(SearchPredicates.Any(branches));
    }

    /// <summary>How long each of <paramref name="items"/> is kept, by the item's id.</summary>
    public async Task<IReadOnlyDictionary<Guid, EvidenceRetentionDto>> ForItemsAsync(
        IReadOnlyCollection<EvidenceItem> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
            return new Dictionary<Guid, EvidenceRetentionDto>();
        var property = items.Select(i => i.PropertyItemId).Distinct().ToList();
        var listed = EvidenceHoldFacts.Listed(_db).Where(p => property.Contains(p.PropertyItemId));
        var ended = (await Ended(_db, listed).ToListAsync(cancellationToken)).ToLookup(e => e.PropertyItemId, e => e.AtUtc);
        var concluded = (await Concluded(_db, listed).ToListAsync(cancellationToken)).ToLookup(c => c.PropertyItemId, c => c.On);
        return items.ToDictionary(i => i.Id, i =>
        {
            var endedOn = ended[i.PropertyItemId].Any() && ended[i.PropertyItemId].All(at => at is not null)
                ? ended[i.PropertyItemId].Select(at => Day(at!.Value)).Concat(concluded[i.PropertyItemId]).Max()
                : (DateOnly?)null;
            return new EvidenceRetentionDto(
                EvidenceRetention.RulesFor(i.CustodyReason, i.RetentionClass, _rules, _floors).Select(r => r.ToString()).Distinct().ToList(),
                _floors.Where(f => f.RetentionClass == i.RetentionClass).Select(f => f.Text).ToList(),
                EvidenceRetention.EligibleOn(i.CustodyReason, i.RetentionClass, Day(i.SubmittedAtUtc), endedOn, _rules, _floors));
        });
    }

    private DateOnly Day(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), _zone));

    /// <summary>When something that keeps a property item ended: null while it has not, or when nobody kept the time.</summary>
    private sealed class EndOf
    {
        public Guid PropertyItemId { get; init; }
        public DateTime? AtUtc { get; init; }
    }

    private sealed class ConclusionOf
    {
        public Guid PropertyItemId { get; init; }
        public DateOnly On { get; init; }
    }

    /// <summary>
    /// The end of each report on the items of <paramref name="listed"/> and of each case on their incidents. <c>ClosedAtUtc</c> counts
    /// only on a report that is Closed or Archived: an image from before the column can reopen a report and leave the time behind.
    /// </summary>
    private static IQueryable<EndOf> Ended(IApplicationDbContext db, IQueryable<PropertyInvolvement> listed)
    {
        var access = db.Access;
        var released = EvidenceHoldFacts.Releases(db, EvidenceHoldReleaseKind.VoidedReport);
        var (incidentsOf, _, _) = EvidenceHoldFacts.On(db, listed);
        var incidents = db.Incidents.ReadToDecide(access).Where(r => !r.IsDeleted);
        var arrests = db.Arrests.ReadToDecide(access).Where(r => !r.IsDeleted);
        var citations = db.Citations.ReadToDecide(access).Where(r => !r.IsDeleted);
        var cases = db.Cases.ReadToDecide(access).Where(c => !c.IsDeleted);

        var ofIncidents = incidentsOf.Join(incidents, p => p.ReportId, r => r.Id, (p, r) => new { p, r })
            .Where(x => x.r.Status != RecordStatus.Voided || x.p.OwnerId == x.r.Id)
            .Select(x => new EndOf
            {
                PropertyItemId = x.p.PropertyItemId,
                AtUtc = x.r.Status == RecordStatus.Voided ? released.Where(v => v.OwnerId == x.r.Id).Max(v => (DateTime?)v.RecordedAtUtc)
                    : x.r.Status == RecordStatus.Closed || x.r.Status == RecordStatus.Archived ? x.r.ClosedAtUtc : null,
            });
        var ofArrests = listed.Where(p => p.OwnerType == InvolvementOwnerTypes.Arrest).Join(arrests, p => p.OwnerId, r => r.Id, (p, r) => new EndOf
        {
            PropertyItemId = p.PropertyItemId,
            AtUtc = r.Status == RecordStatus.Voided ? released.Where(v => v.OwnerId == r.Id).Max(v => (DateTime?)v.RecordedAtUtc)
                : r.Status == RecordStatus.Closed || r.Status == RecordStatus.Archived ? r.ClosedAtUtc : null,
        });
        var ofCitations = listed.Where(p => p.OwnerType == InvolvementOwnerTypes.Citation).Join(citations, p => p.OwnerId, r => r.Id, (p, r) => new EndOf
        {
            PropertyItemId = p.PropertyItemId,
            AtUtc = r.Status == RecordStatus.Voided ? released.Where(v => v.OwnerId == r.Id).Max(v => (DateTime?)v.RecordedAtUtc)
                : r.Status == RecordStatus.Closed || r.Status == RecordStatus.Archived ? r.ClosedAtUtc : null,
        });
        var ofCases = incidentsOf.Join(cases, p => p.ReportId, c => c.IncidentId, (p, c) => new EndOf
        {
            PropertyItemId = p.PropertyItemId,
            AtUtc = c.Status == CaseStatus.Closed ? c.ClosedAtUtc : null,
        });
        return ofIncidents.Concat(ofArrests).Concat(ofCitations).Concat(ofCases);
    }

    /// <summary>
    /// The day each prosecution the items lead to was recorded as concluded, the last record on each report counting: on an arrest or
    /// citation on the item, on an incident for its case's filings, and on an arrest one of those filings names. One nobody recorded is
    /// pending, and holds the item.
    /// </summary>
    private static IQueryable<ConclusionOf> Concluded(IApplicationDbContext db, IQueryable<PropertyInvolvement> listed)
    {
        var (incidentsOf, arrestsOf, citationsOf) = EvidenceHoldFacts.On(db, listed);
        var filed = incidentsOf.Join(EvidenceHoldFacts.SentFilings(db).Where(f => f.ArrestId != null), p => p.ReportId, f => f.IncidentId,
            (p, f) => new { p.PropertyItemId, ReportId = f.ArrestId!.Value });
        return incidentsOf.Concat(arrestsOf).Concat(citationsOf).Select(p => new { p.PropertyItemId, p.ReportId }).Concat(filed)
            .Join(EvidenceHoldFacts.Conclusions(db), p => p.ReportId, r => r.OwnerId!.Value,
                (p, r) => new ConclusionOf { PropertyItemId = p.PropertyItemId, On = r.ProsecutionConcludedOn!.Value });
    }
}
