using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Evidence.Holds;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Retention;

namespace Modules.Records.Application.Retention;

/// <summary>
/// The facts of one report family (roadmap 1.20R, D1, D4 and D9), read in one place: every incident, arrest and citation linked to one
/// another, with the cases on the incidents, and what each says of its end, its offenses and its prosecution. Read whatever the caller may
/// see, since the schedule must not weaken because they see less; <see cref="ToldToReader"/> is the family without what is hidden from them.
/// </summary>
internal sealed class RetentionFacts
{
    private readonly AgencyRetention _schedule;
    private readonly RetentionClockRecord _startType;
    private readonly Guid _startId;
    private readonly IReadOnlyList<Member> _members;
    private readonly IReadOnlyList<Link> _links;
    private readonly IReadOnlyList<CaseEnd> _cases;
    private readonly IReadOnlyList<Conclusion> _conclusions;
    private readonly bool _prosecutionPending;
    private readonly bool _hasEvidence;
    private readonly HashSet<Guid> _seen;

    /// <summary>One report of the family. A link that leads to a record nobody can read here gives one whose end nobody knows.</summary>
    private sealed record Member(
        RetentionClockRecord Type, Guid Id, RetentionClock? Clock, RetentionBand Band, bool HasGroupAOffense, bool IsClearedExceptionally, bool ClearsIncidents);

    private sealed record Link(Guid IncidentId, RetentionClockRecord Type, Guid OtherId, bool IsArrestee);

    private sealed record CaseEnd(Guid IncidentId, RetentionClock? Clock, bool Seen);

    /// <summary>The end of a prosecution, by the member it ends one for (<paramref name="OwnerId"/>), wherever it is recorded.</summary>
    private sealed record Conclusion(Guid OwnerId, RetentionClock? Clock, bool Seen);

    private RetentionFacts(AgencyRetention schedule, RetentionClockRecord startType, Guid startId, IReadOnlyList<Member> members, IReadOnlyList<Link> links,
        IReadOnlyList<CaseEnd> cases, IReadOnlyList<Conclusion> conclusions, bool prosecutionPending, bool hasEvidence, HashSet<Guid> seen)
    {
        (_schedule, _startType, _startId, _members, _links) = (schedule, startType, startId, members, links);
        (_cases, _conclusions, _prosecutionPending, _hasEvidence, _seen) = (cases, conclusions, prosecutionPending, hasEvidence, seen);
    }

    /// <summary>Where the schedule leaves the family, from everything in it: for a decision, never for a reader.</summary>
    public RetentionOutcome Outcome() => OutcomeOf(_ => true, everyCaseAndConclusion: true);

    /// <summary>
    /// What the caller is told (<see cref="RetentionOutcome.ToldAs"/>): the outcome where the records they may see come to the same by
    /// themselves, and otherwise the plain "kept" of any other record.
    /// </summary>
    public RetentionOutcome ToldToReader() =>
        Outcome() is { Standing: not RetentionStanding.Kept } outcome
            ? outcome.ToldAs(OutcomeOf(_seen.Contains, everyCaseAndConclusion: false))
            : RetentionOutcome.Kept;

    private RetentionOutcome OutcomeOf(Func<Guid, bool> counts, bool everyCaseAndConclusion)
    {
        // The family as far as links lead through records that count: one reached only through a hidden record is not in it.
        var family = Reach(counts);
        var links = _links.Where(l => family.Contains(l.IncidentId) && family.Contains(l.OtherId)).ToList();
        var members = _members.Where(m => family.Contains(m.Id)).ToList();
        var clearing = members.Where(m => m.ClearsIncidents).Select(m => m.Id).ToHashSet();
        var series = members.Any(m => m.Type == RetentionClockRecord.Incident) ? RetentionSeries.IncidentFamily : SeriesOf(_startType);
        var band = RetentionBands.Gravest(members.Select(m => m.Band));
        // An incident with no offense or charge of its own counts by itself too: it may be a missing person's, whatever an arrest, a citation or
        // another report beside it is for. An arrest or a citation with no charge that was voided or deleted is no report of anybody's offense,
        // and goes with the rest.
        var reports = members.Where(m => m.Type == RetentionClockRecord.Incident || m.Band != RetentionBand.N)
            .Select(m => new RetentionRuleSlot(SeriesOf(m.Type), m.Band)).Distinct();
        var unit = new RetentionUnit(series, band,
            [
                .. members.Select(m => m.Clock),
                .. _cases.Where(c => family.Contains(c.IncidentId) && (everyCaseAndConclusion || c.Seen)).Select(c => c.Clock),
                .. _conclusions.Where(c => family.Contains(c.OwnerId) && (everyCaseAndConclusion || c.Seen)).Select(c => c.Clock),
            ],
            _prosecutionPending,
            HasUnclearedOffense: members.Any(m => MayBeUncleared(m)
                && !links.Any(l => l.IncidentId == m.Id && l.IsArrestee && clearing.Contains(l.OtherId))),
            _hasEvidence);
        return RetentionEligibility.Of(unit, _schedule.Rule(series, band, reports), _schedule.Today);
    }

    /// <summary>Whether an incident has an offense that only an arrest or a citation would clear.</summary>
    private bool MayBeUncleared(Member member) => _schedule.CountsEveryUnclearedReport
        ? member.Type == RetentionClockRecord.Incident && member.Band != RetentionBand.N
        : member.HasGroupAOffense && !member.IsClearedExceptionally;

    /// <summary>The series a report of the type is of by itself.</summary>
    private static string SeriesOf(RetentionClockRecord type) => type switch
    {
        RetentionClockRecord.Incident => RetentionSeries.IncidentFamily,
        RetentionClockRecord.Arrest => RetentionSeries.ArrestAlone,
        _ => RetentionSeries.CitationAlone,
    };

    private HashSet<Guid> Reach(Func<Guid, bool> counts)
    {
        var reached = new HashSet<Guid> { _startId };
        var next = new Queue<Guid>(reached);
        while (next.TryDequeue(out var id))
        {
            foreach (var other in _links.Where(l => l.IncidentId == id).Select(l => l.OtherId).Concat(_links.Where(l => l.OtherId == id).Select(l => l.IncidentId)))
            {
                if (counts(other) && reached.Add(other))
                    next.Enqueue(other);
            }
        }
        return reached;
    }

    /// <summary>The family of a report of the active agency.</summary>
    /// <param name="mayReadConclusions">
    /// Whether the caller holds <c>evidence.hold</c>: the conclusion of a prosecution is recorded with it, and told to nobody else
    /// (<see cref="EvidenceReportHoldsDto"/>).
    /// </param>
    public static async Task<RetentionFacts> ReadAsync(
        IApplicationDbContext db, AgencyRetention schedule, RetentionClockRecord type, Guid id, bool mayReadConclusions, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var (incidentIds, arrestIds, citationIds, links) = await FamilyAsync(db, type, id, cancellationToken);

        var incidents = await db.Incidents.ReadToDecide(access).AsNoTracking().Where(i => incidentIds.Contains(i.Id))
            .Select(i => new
            {
                i.Id, i.Status, i.IsDeleted, i.ClosedAtUtc, i.VoidedAtUtc, i.ModifiedAt,
                IsClearedExceptionally = i.ExceptionalClearance != null,
                Offenses = i.Offenses.Select(o => o.OffenseCode).ToList(),
            })
            .ToListAsync(cancellationToken);
        var arrests = await db.Arrests.ReadToDecide(access).AsNoTracking().Where(a => arrestIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Status, a.IsDeleted, a.ClosedAtUtc, a.ModifiedAt })
            .ToListAsync(cancellationToken);
        var citations = await db.Citations.ReadToDecide(access).AsNoTracking().Where(c => citationIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Status, c.IsDeleted, c.ClosedAtUtc, c.ModifiedAt, c.IsIssued })
            .ToListAsync(cancellationToken);
        var bands = await BandsOfChargesAsync(db, schedule, incidentIds, arrestIds, citationIds, cancellationToken);

        var found = new Dictionary<Guid, Member>();
        foreach (var i in incidents)
            found[i.Id] = new Member(RetentionClockRecord.Incident, i.Id,
                RetentionClock.OfReport(RetentionClockRecord.Incident, i.Status, i.IsDeleted, i.ClosedAtUtc, i.VoidedAtUtc, i.ModifiedAt, schedule.Zone),
                RetentionBands.Gravest([.. i.Offenses.Select(schedule.BandOfOffense), .. bands[i.Id]]),
                HasGroupAOffense: i.Offenses.Any(o => NibrsOffenses.Find(o) is not { Group: NibrsOffenseGroup.GroupB }),
                i.IsClearedExceptionally, ClearsIncidents: false);
        // Neither an arrest nor a citation keeps the time it was voided: the change that voided it says when, or a later one.
        foreach (var a in arrests)
            found[a.Id] = new Member(RetentionClockRecord.Arrest, a.Id,
                RetentionClock.OfReport(RetentionClockRecord.Arrest, a.Status, a.IsDeleted, a.ClosedAtUtc, null, a.ModifiedAt, schedule.Zone),
                BandOfOne(bands[a.Id], isInUse: !a.IsDeleted && a.Status != RecordStatus.Voided),
                HasGroupAOffense: false, IsClearedExceptionally: false,
                ClearsIncidents: !a.IsDeleted && a.Status is not (RecordStatus.Draft or RecordStatus.Voided));
        foreach (var c in citations)
            found[c.Id] = new Member(RetentionClockRecord.Citation, c.Id,
                RetentionClock.OfReport(RetentionClockRecord.Citation, c.Status, c.IsDeleted, c.ClosedAtUtc, null, c.ModifiedAt, schedule.Zone),
                BandOfOne(bands[c.Id], isInUse: !c.IsDeleted && c.Status != RecordStatus.Voided),
                HasGroupAOffense: false, IsClearedExceptionally: false,
                ClearsIncidents: !c.IsDeleted && c.IsIssued && c.Status != RecordStatus.Voided);
        Member MemberOf(RetentionClockRecord of, Guid member) =>
            found.GetValueOrDefault(member) ?? new Member(of, member, null, RetentionBand.A, HasGroupAOffense: false, IsClearedExceptionally: false, ClearsIncidents: false);
        List<Member> members =
        [
            .. incidentIds.Select(i => MemberOf(RetentionClockRecord.Incident, i)),
            .. arrestIds.Select(a => MemberOf(RetentionClockRecord.Arrest, a)),
            .. citationIds.Select(c => MemberOf(RetentionClockRecord.Citation, c)),
        ];

        // Each through its own type's read, so a record hidden from the caller, or of a type they don't read, is not among them.
        var seen = (await db.Incidents.WhereVisibleTo(access).Where(i => incidentIds.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken)).ToHashSet();
        seen.UnionWith(await db.Arrests.WhereVisibleTo(access).Where(a => arrestIds.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken));
        seen.UnionWith(await db.Citations.WhereVisibleTo(access).Where(c => citationIds.Contains(c.Id)).Select(c => c.Id).ToListAsync(cancellationToken));

        var ofCases = await db.Cases.ReadToDecide(access).AsNoTracking().Where(c => incidentIds.Contains(c.IncidentId))
            .Select(c => new { c.Id, c.IncidentId, c.Status, c.IsDeleted, c.ClosedAtUtc, c.ModifiedAt })
            .ToListAsync(cancellationToken);
        // The case's own filter covers its incident's restrictions and the caller's scope.
        var seenCases = !access.CanReadCases
            ? []
            : (await db.Cases.AsNoTracking().Where(c => incidentIds.Contains(c.IncidentId)).Select(c => c.Id).ToListAsync(cancellationToken)).ToHashSet();
        var cases = ofCases.Select(c => new CaseEnd(c.IncidentId,
            RetentionClock.OfCase(c.Status, c.IsDeleted, c.ClosedAtUtc, c.ModifiedAt, schedule.Zone), seenCases.Contains(c.Id))).ToList();

        // An incident's conclusion may be of a filing the caller may not see: one of a case hidden from them, or for an arrest hidden from them,
        // linked to the incident still or not. It would tell of the filing.
        var filed = await EvidenceHoldFacts.SentFilings(db).Where(f => f.ArrestId != null && incidentIds.Contains(f.IncidentId))
            .Select(f => new { f.IncidentId, ArrestId = f.ArrestId!.Value }).Distinct().ToListAsync(cancellationToken);
        var filedArrests = filed.Select(f => f.ArrestId).Distinct().ToList();
        var openArrests = filedArrests.Count == 0
            ? []
            : (await db.Arrests.WhereVisibleTo(access).Where(a => filedArrests.Contains(a.Id)).Select(a => a.Id).ToListAsync(cancellationToken)).ToHashSet();
        var filingsHidden = filed.Where(f => !openArrests.Contains(f.ArrestId)).Select(f => f.IncidentId)
            .Concat(ofCases.Where(c => !seenCases.Contains(c.Id)).Select(c => c.IncidentId))
            .ToHashSet();
        var ids = new List<Guid>([.. incidentIds, .. arrestIds, .. citationIds]);
        // A filing's prosecution may be recorded as over on the arrest it names, which ends it for the incident also once that arrest is off the
        // report (EvidenceHoldFacts.PendingFilings): the day counts for the incident too.
        var ofFilings = filed.Where(f => !arrestIds.Contains(f.ArrestId)).ToLookup(f => f.ArrestId, f => f.IncidentId);
        var concludedOn = ids.Concat(ofFilings.Select(f => f.Key)).ToList();
        var conclusions = (await EvidenceHoldFacts.Conclusions(db).AsNoTracking().Where(r => r.OwnerId != null && concludedOn.Contains(r.OwnerId.Value))
                .Select(r => new { RecordId = r.OwnerId!.Value, r.ProsecutionConcludedOn }).ToListAsync(cancellationToken))
            .SelectMany(r =>
            {
                var member = members.Find(m => m.Id == r.RecordId);
                var clock = r.ProsecutionConcludedOn is { } on
                    ? new RetentionClock(on, member?.Type ?? RetentionClockRecord.Arrest, RetentionClockEvent.ProsecutionConcluded)
                    : null;
                return (member is null ? ofFilings[r.RecordId] : [r.RecordId])
                    .Select(owner => new Conclusion(owner, clock, mayReadConclusions && !filingsHidden.Contains(owner)));
            })
            .ToList();

        var pending = await EvidenceHoldFacts.AnyProsecutionPendingAsync(db, incidentIds, arrestIds, citationIds, cancellationToken);
        var evidence = await HasEvidenceAsync(db, ids, cancellationToken);
        return new RetentionFacts(schedule, type, id, members, links, cases, conclusions, pending, evidence, seen);
    }

    /// <summary>An arrest or a citation in use names a charge: with none, what it is for is not known, and it counts as the gravest.</summary>
    private static RetentionBand BandOfOne(IEnumerable<RetentionBand> charges, bool isInUse) =>
        charges.ToList() is { Count: > 0 } bands ? RetentionBands.Gravest(bands) : isInUse ? RetentionBand.A : RetentionBand.N;

    /// <summary>
    /// The family's records and the links between them, followed until they lead nowhere new. The incident an arrest names as its own counts as
    /// a link, though it is no arrestee of it by that alone.
    /// </summary>
    private static async Task<(HashSet<Guid> Incidents, HashSet<Guid> Arrests, HashSet<Guid> Citations, IReadOnlyList<Link> Links)> FamilyAsync(
        IApplicationDbContext db, RetentionClockRecord type, Guid id, CancellationToken cancellationToken)
    {
        var access = db.Access;
        HashSet<Guid> incidents = [], arrests = [], citations = [];
        (type switch { RetentionClockRecord.Incident => incidents, RetentionClockRecord.Arrest => arrests, _ => citations }).Add(id);
        var links = new HashSet<Link>();
        List<Guid> nextIncidents = [.. incidents], nextArrests = [.. arrests], nextCitations = [.. citations];
        while (nextIncidents.Count + nextArrests.Count + nextCitations.Count > 0)
        {
            var ofArrests = await db.IncidentArrestLinks.AsNoTracking()
                .Where(l => !l.IsDeleted && (nextIncidents.Contains(l.IncidentId) || nextArrests.Contains(l.ArrestId)))
                .Select(l => new { l.IncidentId, OtherId = l.ArrestId, l.ReportAsArrestee })
                .ToListAsync(cancellationToken);
            var ofCitations = await db.IncidentCitationLinks.AsNoTracking()
                .Where(l => !l.IsDeleted && (nextIncidents.Contains(l.IncidentId) || nextCitations.Contains(l.CitationId)))
                .Select(l => new { l.IncidentId, OtherId = l.CitationId, l.ReportAsArrestee })
                .ToListAsync(cancellationToken);
            var named = await db.Arrests.ReadToDecide(access).AsNoTracking()
                .Where(a => a.PrimaryIncidentId != null && (nextIncidents.Contains(a.PrimaryIncidentId.Value) || nextArrests.Contains(a.Id)))
                .Select(a => new { IncidentId = a.PrimaryIncidentId!.Value, OtherId = a.Id })
                .ToListAsync(cancellationToken);
            links.UnionWith(ofArrests.Select(l => new Link(l.IncidentId, RetentionClockRecord.Arrest, l.OtherId, l.ReportAsArrestee)));
            links.UnionWith(ofCitations.Select(l => new Link(l.IncidentId, RetentionClockRecord.Citation, l.OtherId, l.ReportAsArrestee)));
            links.UnionWith(named.Select(l => new Link(l.IncidentId, RetentionClockRecord.Arrest, l.OtherId, IsArrestee: false)));

            nextIncidents = links.Select(l => l.IncidentId).Where(incidents.Add).ToList();
            nextArrests = links.Where(l => l.Type == RetentionClockRecord.Arrest).Select(l => l.OtherId).Where(arrests.Add).ToList();
            nextCitations = links.Where(l => l.Type == RetentionClockRecord.Citation).Select(l => l.OtherId).Where(citations.Add).ToList();
        }
        return (incidents, arrests, citations, [.. links]);
    }

    /// <summary>The bands of the charges on each record; a charge retired from the catalog keeps its level.</summary>
    private static async Task<ILookup<Guid, RetentionBand>> BandsOfChargesAsync(IApplicationDbContext db, AgencyRetention schedule,
        IReadOnlyCollection<Guid> incidentIds, IReadOnlyCollection<Guid> arrestIds, IReadOnlyCollection<Guid> citationIds, CancellationToken cancellationToken)
    {
        var charged = await db.IncidentChargeLinks.AsNoTracking().Where(l => !l.IsDeleted && incidentIds.Contains(l.IncidentId)).Select(l => new { RecordId = l.IncidentId, l.ChargeId })
            .Concat(db.ArrestChargeLinks.AsNoTracking().Where(l => !l.IsDeleted && arrestIds.Contains(l.ArrestId)).Select(l => new { RecordId = l.ArrestId, l.ChargeId }))
            .Concat(db.CitationChargeLinks.AsNoTracking().Where(l => !l.IsDeleted && citationIds.Contains(l.CitationId)).Select(l => new { RecordId = l.CitationId, l.ChargeId }))
            .ToListAsync(cancellationToken);
        var chargeIds = charged.Select(c => c.ChargeId).Distinct().ToList();
        var levels = await db.Charges.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(c => chargeIds.Contains(c.Id))
            .Select(c => new { c.Id, c.OffenseLevel }).ToDictionaryAsync(c => c.Id, c => c.OffenseLevel, cancellationToken);
        return charged.ToLookup(c => c.RecordId, c => schedule.BandOfCharge(levels.GetValueOrDefault(c.ChargeId)));
    }

    /// <summary>
    /// Whether the property room ever took in anything of these reports, disposed of or not: how its custody record ends with the report is
    /// not settled (D31), so such a report is kept.
    /// </summary>
    private static async Task<bool> HasEvidenceAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> reportIds, CancellationToken cancellationToken)
    {
        var items = db.EvidenceItems.AsNoTracking().Where(e => e.AgencyId == db.Access.AgencyId);
        var listed = EvidenceHoldFacts.Listed(db).Where(p => reportIds.Contains(p.OwnerId)).Select(p => p.PropertyItemId);
        return await items.AnyAsync(e => reportIds.Contains(e.OwnerId) || listed.Contains(e.PropertyItemId), cancellationToken);
    }
}
