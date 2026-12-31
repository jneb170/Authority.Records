using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Names.Matching;
using Modules.Records.Application.Names.Nicknames;
using Modules.Records.Application.Names.Profile;
using Modules.Records.Application.Printing.Export;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>One record the candidate search proposes for an order, and why (decision D8).</summary>
internal sealed class CourtOrderCandidate(string recordType, Guid recordId)
{
    public string RecordType { get; } = recordType;
    public Guid RecordId { get; } = recordId;

    /// <summary>The record's number; null for a case, which is shown by its incident's.</summary>
    public long? RecordNumber { get; set; }

    /// <summary>The record's date on the agency's calendar, for the order of the list; null where none is recorded.</summary>
    public DateOnly? On { get; set; }

    /// <summary>Some of <see cref="CourtOrders.MatchReasons"/>.</summary>
    public SortedSet<string> Reasons { get; } = new(StringComparer.Ordinal);

    /// <summary>The matched persons (name records, merged ones resolved to their survivor) on the record.</summary>
    public HashSet<Guid> PersonNameIds { get; } = [];

    /// <summary>
    /// For one of the person's other records, how it names a matched person: <c>Subject</c> on a warrant, <c>Restrained</c>
    /// or <c>Protected</c> on a protection order. Empty for a candidate.
    /// </summary>
    public SortedSet<string> Roles { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Under a seal of an earlier order. Only a custodian of records is shown one (D25); on an order that already decides on it, it is a candidate that
    /// somebody else cannot open (B10).
    /// </summary>
    public bool IsSealed { get; set; }
}

/// <summary>What the search found, read to decide: nothing here has been checked against what the caller may open.</summary>
/// <param name="Candidates">
/// Every record the search proposes, the person's other records (warrants, protection orders and field contacts,
/// <see cref="CourtOrders.IsOtherRecord"/>) among them: each is decided before the scope is declared, the
/// other records by a set-aside alone. Sealed records are left out for whoever is no custodian of records (D25), but for those the order decides on.
/// </param>
/// <param name="PersonNameIds">The name records the name index matches to the order's subject, survivors only.</param>
/// <param name="PersonAndMergedNameIds">The same with every name record merged into one of them, which stands for the same person.</param>
internal sealed record CourtOrderCandidateSet(
    IReadOnlyList<CourtOrderCandidate> Candidates,
    IReadOnlyList<Guid> PersonNameIds,
    IReadOnlySet<Guid> PersonAndMergedNameIds)
{
    /// <summary>The candidates neither on one of <paramref name="order"/>'s scope lines nor set aside on it (D8), nor sealed all the same (<see cref="IsSealedApart"/>).</summary>
    public IReadOnlyList<CourtOrderCandidate> Undecided(CourtOrder order) =>
        Candidates.Where(c => !CourtOrderCandidateSearch.IsDecided(order, c.RecordType, c.RecordId) && !IsSealedApart(order, c)).ToList();

    /// <summary>
    /// The candidates of a sealing order that was carried out which no decision on it names and which are sealed all the same: by a further order logged from
    /// the same paper or by any other, or by this order's own seal, as a case is that was opened since on a report it sealed. What the order asks for is done with
    /// them (B15 (f)).
    /// </summary>
    public IReadOnlyList<CourtOrderCandidate> SealedApart(CourtOrder order) =>
        Candidates.Where(c => !CourtOrderCandidateSearch.IsDecided(order, c.RecordType, c.RecordId) && IsSealedApart(order, c)).ToList();

    /// <summary>Whether a candidate nobody decided on <paramref name="order"/> is answered by the seal it is under, whichever order's. Before the order is carried out it is decided as any other.</summary>
    public static bool IsSealedApart(CourtOrder order, CourtOrderCandidate candidate) =>
        candidate.IsSealed && order is { Effect: CourtOrders.Seal, CarriedOutAtUtc: not null };
}

/// <summary>
/// The candidate search of decision D8. From the order's subject (the name as the order states it, and the date of birth)
/// and its matters' dates it proposes, in the caller's agency:
/// <list type="bullet">
/// <item>arrests and citations whose person is a name record the name index matches to the subject (its matching keys and
/// scoring, <see cref="NameMatchFinder"/>, with every name merged into a match), or has the subject's date of birth;</item>
/// <item>arrests and citations whose person as recorded at the time (the name snapshot) matches the subject's name or date
/// of birth;</item>
/// <item>arrests and citations dated on a day a matter lists;</item>
/// <item>the incidents linked to any of those, and the cases on every incident proposed;</item>
/// <item>as the person's other records, every incident, arrest and citation a matched name record is on in any role, and every incident whose
/// crime data names one as an offender or a victim, where the report's own list of people may not have them;</item>
/// <item>every one of those records on which a vehicle names one as its driver or its owner, or an item as its owner, where that list may not have them either;</item>
/// <item>and, as other records no scope line can carry (PR 3b), every warrant whose subject is a matched name record, every
/// protection order that names one as a party, and every field contact (roadmap 1.17, D27) with a matched name record on it,
/// or a person whose name as recorded at the time matches the subject's, or linked to a proposed arrest or citation.</item>
/// </list>
/// Deleted records are proposed too: an order reaches them (D8). Every read here is a read to decide (<c>ReadToDecide</c>),
/// past the caller's permissions and record restrictions, because a record the clerk cannot open is the likeliest to be
/// missed: the caller's reach is applied afterwards, and what they cannot open is counted, never shown. A record under a seal
/// (<see cref="RecordRestrictions.Sealed"/>) is neither listed nor counted, nor anything found only through it, or by a name it alone holds or
/// an alias or date of birth it gave the index, for whoever is no custodian of records (D25), whose own list is complete. Once a custodian has put it on the order or set it aside, it is one more record that the others cannot open
/// (B10). The search writes nothing.
/// </summary>
internal static class CourtOrderCandidateSearch
{
    /// <summary>How many merges a name is followed through, as the release protections follow them.</summary>
    private const int MaxMerges = 10;

    /// <summary>How a warrant names the person: as its subject.</summary>
    public const string WarrantSubjectRole = "Subject";

    /// <summary>The ways of reading a full name the order states: "LAST, FIRST MIDDLE" or "FIRST MIDDLE LAST".</summary>
    private const int MaxReadings = 3;

    public static bool IsDecided(CourtOrder order, string recordType, Guid recordId) =>
        order.ScopeLines.Any(l => l.RecordType == recordType && l.RecordId == recordId)
        || order.SetAsides.Any(a => a.RecordType == recordType && a.RecordId == recordId);

    /// <summary>
    /// Runs the search for <paramref name="order"/>. <paramref name="access"/> gives the agency, and whether what a court sealed is left out; nothing else is
    /// limited by its permissions.
    /// </summary>
    public static async Task<CourtOrderCandidateSet> RunAsync(
        IApplicationDbContext db, RecordAccess access, Guid jurisdictionId, CourtOrder order, TimeZoneInfo zone,
        CancellationToken cancellationToken)
    {
        // The register no longer knows whom a reduced order was about (D28), nor one whose person a later order took out of its records (PR 10c).
        if (order.IsReduced || order.IsPersonForgotten)
            return new CourtOrderCandidateSet([], [], new HashSet<Guid>());
        var found = await RunAsync(db, access, jurisdictionId, order, zone, withSealed: !access.SealedRecordsHidden, cancellationToken);
        if (!access.SealedRecordsHidden)
            return found;
        // B10: what a custodian decided on the order counts as any record closed to the reader does. Which those are takes the search that leaves nothing
        // out; what else it finds is not told. A record the reader may open that a custodian decided and only that search reaches is listed too, as linked
        // to one they cannot open: the order shows the decision, and would otherwise show it on a record the search does not know. That is so only where a
        // person the search matched is on one of those sealed records as well: listing any other would tell of a sealed record nobody has decided on.
        var decided = order.ScopeLines.Select(l => (l.RecordType, l.RecordId)).Concat(order.SetAsides.Select(a => (a.RecordType, a.RecordId))).ToList();
        if ((await SealedAsync(db, access, decided, cancellationToken)).Count == 0)
            return found;
        var whole = await RunAsync(db, access, jurisdictionId, order, zone, withSealed: true, cancellationToken);
        var listed = found.Candidates.Select(c => (c.RecordType, c.RecordId)).ToHashSet();
        var onDecided = whole.Candidates.Where(c => c.IsSealed && IsDecided(order, c.RecordType, c.RecordId)).SelectMany(c => c.PersonNameIds).ToHashSet();
        var added = whole.Candidates
            .Where(c => !listed.Contains((c.RecordType, c.RecordId)) && IsDecided(order, c.RecordType, c.RecordId)
                        && (c.IsSealed || c.PersonNameIds.Overlaps(onDecided)))
            .ToList();
        foreach (var c in added.Where(c => !c.IsSealed))
        {
            // Why the whole search has it may be what the sealed record says of the person.
            c.Reasons.Clear();
            c.Reasons.Add(CourtOrders.MatchedLinked);
            c.Roles.Clear();
            c.PersonNameIds.Clear();
        }
        return found with { Candidates = InOrder([.. found.Candidates, .. added]) };
    }

    private static List<CourtOrderCandidate> InOrder(IEnumerable<CourtOrderCandidate> candidates) =>
        candidates
            .OrderBy(c => Array.IndexOf(TypeOrder, c.RecordType))
            .ThenByDescending(c => c.On)
            .ThenByDescending(c => c.RecordNumber)
            .ThenBy(c => c.RecordId)
            .ToList();

    private static async Task<CourtOrderCandidateSet> RunAsync(
        IApplicationDbContext db, RecordAccess access, Guid jurisdictionId, CourtOrder order, TimeZoneInfo zone, bool withSealed,
        CancellationToken cancellationToken)
    {
        var dob = order.SubjectDateOfBirth?.ToDateTime(TimeOnly.MinValue);
        var readings = Readings(order.SubjectName);
        var probes = readings.Select(r => new NameMatchProfile
        {
            NameType = NameTypes.Person, LastOrBusinessName = r.Last, FirstName = r.First, DateOfBirth = dob,
        }).ToList();

        // ---- The person: name records the index matches (deleted ones too), and every name merged into one of them ----
        var matched = await MatchedNamesAsync(db, access, jurisdictionId, probes, withSealed, cancellationToken);
        var personAndMerged = await WithMergedAsync(db, access, matched, cancellationToken);

        // Names with the subject's date of birth, as indexed (the primary date and any other the person gave).
        var dobNames = new HashSet<Guid>();
        if (dob is { } birth)
        {
            var born = await db.NameMatchKeyReadModels.AsNoTracking()
                .Where(k => k.JurisdictionId == jurisdictionId && k.NameType == NameTypes.Person && k.DateOfBirth == birth)
                .Select(k => new { k.NameId, k.SourceItemId }).Distinct().ToListAsync(cancellationToken);
            var closed = await ClosedNameDetails.IdsAsync(
                db, jurisdictionId, born.Select(k => k.NameId).Distinct().ToList(), cancellationToken, bySealAlone: true, asCustodian: withSealed);
            dobNames.UnionWith(born.Where(k => !closed.Contains(k.SourceItemId)).Select(k => k.NameId));
        }

        var candidates = new Dictionary<(string, Guid), CourtOrderCandidate>();
        CourtOrderCandidate At(string type, Guid id)
        {
            if (!candidates.TryGetValue((type, id), out var c))
                candidates[(type, id)] = c = new CourtOrderCandidate(type, id);
            return c;
        }
        void Person(CourtOrderCandidate c, Guid? nameId)
        {
            if (nameId is { } id && personAndMerged.Contains(id))
                c.PersonNameIds.Add(SurvivorOf(id));
        }
        Guid SurvivorOf(Guid id) => personAndMerged.SurvivorOf.GetValueOrDefault(id, id);

        // ---- Arrests and citations by their person, as indexed ----
        var byName = personAndMerged.Concat(dobNames).Distinct().ToList();
        if (byName.Count > 0)
        {
            foreach (var a in await db.Arrests.AsNoTracking().ReadToDecide(access)
                         .Where(a => a.NameId != null && byName.Contains(a.NameId.Value))
                         .Select(a => new { a.Id, a.NameId }).ToListAsync(cancellationToken))
            {
                var c = At(CourtOrders.ArrestRecord, a.Id);
                if (personAndMerged.Contains(a.NameId!.Value)) c.Reasons.Add(CourtOrders.MatchedName);
                if (dobNames.Contains(a.NameId.Value)) c.Reasons.Add(CourtOrders.MatchedDateOfBirth);
                Person(c, a.NameId);
            }
            foreach (var x in await db.Citations.AsNoTracking().ReadToDecide(access)
                         .Where(x => x.DefendantNameId != null && byName.Contains(x.DefendantNameId.Value))
                         .Select(x => new { x.Id, x.DefendantNameId }).ToListAsync(cancellationToken))
            {
                var c = At(CourtOrders.CitationRecord, x.Id);
                if (personAndMerged.Contains(x.DefendantNameId!.Value)) c.Reasons.Add(CourtOrders.MatchedName);
                if (dobNames.Contains(x.DefendantNameId.Value)) c.Reasons.Add(CourtOrders.MatchedDateOfBirth);
                Person(c, x.DefendantNameId);
            }
        }

        // ---- Arrests and citations by the person as recorded at the time ----
        // The surname's words and the first name's: a name recorded with first and last swapped reaches the matcher too.
        var words = readings.SelectMany(r => MatchWords(r.Last).Concat(MatchWords(r.First))).Distinct().ToList();
        var nicknames = await NicknameLookup.LoadForAsync(db, jurisdictionId, readings.Select(r => r.First), cancellationToken);
        foreach (var s in await SnapshotsAsync(db, access, words, dob, cancellationToken))
            AddRecorded(At, s, probes, dob, nicknames);

        // ---- Field contacts by a person as recorded at the time: a stop recorded from a citation keeps the driver's copy with
        // no name record (roadmap 1.17). By the name only: a contact has many people, and another person's birthday is not a
        // reason to list it. ----
        foreach (var (s, role) in await ContactSnapshotsAsync(db, access, words, cancellationToken))
            if (probes.Any(p => NameMatcher.Compare(p, Profile(s), nicknames).IsCandidate))
            {
                var c = At(CourtOrders.FieldContactRecord, s.RecordId);
                c.Reasons.Add(CourtOrders.MatchedRecordedName);
                c.Roles.Add(role.ToString());
            }

        // ---- Arrests and citations dated on a matter's day ----
        foreach (var day in order.Matters.Select(m => m.ArrestOrConductOn).OfType<DateOnly>().Distinct())
        {
            var from = day.ToDateTime(TimeOnly.MinValue);
            var to = from.AddDays(1);
            foreach (var id in await db.Arrests.AsNoTracking().ReadToDecide(access)
                         .Where(a => a.ArrestedAt >= from && a.ArrestedAt < to).Select(a => a.Id).ToListAsync(cancellationToken))
                At(CourtOrders.ArrestRecord, id).Reasons.Add(CourtOrders.MatchedMatterDate);
            foreach (var id in await db.Citations.AsNoTracking().ReadToDecide(access)
                         .Where(x => x.IssueDate >= from && x.IssueDate < to).Select(x => x.Id).ToListAsync(cancellationToken))
                At(CourtOrders.CitationRecord, id).Reasons.Add(CourtOrders.MatchedMatterDate);
        }

        // ---- The person's other records: every report a matched name is on, in any role ----
        var personIds = personAndMerged.ToList();
        if (personIds.Count > 0)
        {
            foreach (var x in await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                         .Where(x => personIds.Contains(x.NameId) && x.UnlinkedAtUtc == null && !x.IsDeleted
                                     && (x.OwnerType == InvolvementOwnerTypes.Incident || x.OwnerType == InvolvementOwnerTypes.Arrest
                                         || x.OwnerType == InvolvementOwnerTypes.Citation))
                         .Select(x => new { x.OwnerType, x.OwnerId, x.NameId }).ToListAsync(cancellationToken))
            {
                var c = At(x.OwnerType, x.OwnerId);
                c.Reasons.Add(CourtOrders.MatchedPersonInvolved);
                Person(c, x.NameId);
            }

            // ---- And every report whose crime data names them, as an offender or a victim: such a row points at a name record of its own, which
            // need be on the report in no other way, so no entry above leads to it. The filter comes after the join, or SQLite is asked for an APPLY. ----
            var inCrimeData = (await db.Incidents.AsNoTracking().ReadToDecide(access).SelectMany(i => i.Offenders, (i, o) => new { i.Id, o.NameId })
                    .Where(o => o.NameId != null && personIds.Contains(o.NameId.Value)).ToListAsync(cancellationToken))
                .Concat(await db.Incidents.AsNoTracking().ReadToDecide(access).SelectMany(i => i.Victims, (i, v) => new { i.Id, v.NameId })
                    .Where(v => v.NameId != null && personIds.Contains(v.NameId.Value)).ToListAsync(cancellationToken));
            foreach (var x in inCrimeData)
            {
                var c = At(CourtOrders.IncidentRecord, x.Id);
                c.Reasons.Add(CourtOrders.MatchedCrimeData);
                Person(c, x.NameId);
            }

            // ---- And every record on which a vehicle names them as who drove or owned it, or an item as its owner: that is a name record of its own too.
            // Whoever may not read vehicles, or property, is told neither which one it is nor whom it names, as on the record itself: only that the record is to be decided. ----
            // What they may read comes first, so that beside its reason nothing says that there is more.
            foreach (var x in (await CourtOrderDriversAndOwners.NamingAsync(db, access, personIds, cancellationToken)).OrderByDescending(x => access.MayBeTold(x.ByVehicle)))
            {
                var c = At(x.RecordType, x.RecordId);
                if (!access.MayBeTold(x.ByVehicle))
                {
                    if (c.Reasons.Count == 0)
                        c.Reasons.Add(CourtOrders.MatchedLinked);
                    continue;
                }
                c.Reasons.Add(x.ByVehicle ? CourtOrders.MatchedVehicle : CourtOrders.MatchedProperty);
                Person(c, x.NameId);
            }

            // ---- Records that name the person but no scope line can carry (Out of Scope; PR 3b): a warrant on them, a
            // protection order naming them as either party, a field contact with them on it. Listed beside the candidates, each to the readers of its own
            // module, and decided by a set-aside. ----
            foreach (var w in await db.Warrants.AsNoTracking().ReadToDecide(access)
                         .Where(w => personIds.Contains(w.SubjectNameId))
                         .Select(w => new { w.Id, w.SubjectNameId }).ToListAsync(cancellationToken))
            {
                var c = At(CourtOrders.WarrantRecord, w.Id);
                c.Reasons.Add(CourtOrders.MatchedPersonInvolved);
                c.Roles.Add(WarrantSubjectRole);
                Person(c, w.SubjectNameId);
            }
            foreach (var o in await db.ProtectionOrders.AsNoTracking().ReadToDecide(access)
                         .Where(o => o.Parties.Any(x => personIds.Contains(x.NameId)))
                         .Select(o => new { o.Id, Parties = o.Parties.Select(x => new { x.NameId, x.Role }).ToList() })
                         .ToListAsync(cancellationToken))
                foreach (var p in o.Parties.Where(x => personIds.Contains(x.NameId)))
                {
                    var c = At(CourtOrders.ProtectionOrderRecord, o.Id);
                    c.Reasons.Add(CourtOrders.MatchedPersonInvolved);
                    c.Roles.Add(p.Role.ToString());
                    Person(c, p.NameId);
                }
            foreach (var p in await db.FieldContacts.AsNoTracking().ReadToDecide(access)
                         .SelectMany(x => x.Persons)
                         .Where(p => p.NameId != null && personIds.Contains(p.NameId.Value))
                         .Select(p => new { p.FieldContactId, p.NameId, p.Role }).ToListAsync(cancellationToken))
            {
                var c = At(CourtOrders.FieldContactRecord, p.FieldContactId);
                c.Reasons.Add(CourtOrders.MatchedPersonInvolved);
                c.Roles.Add(p.Role.ToString());
                Person(c, p.NameId);
            }
        }

        // ---- A sealed record is dropped before its links are followed, or a report found only through it would tell the
        // reader that it exists (D25) ----
        if (!withSealed)
            await DropSealedAsync(db, access, candidates, cancellationToken);

        // ---- The incidents and field contacts linked to a proposed arrest or citation, and the cases on every proposed incident ----
        var arrestIds = Ids(candidates, CourtOrders.ArrestRecord);
        var citationIds = Ids(candidates, CourtOrders.CitationRecord);
        var linked = new HashSet<Guid>();
        if (arrestIds.Count > 0)
        {
            linked.UnionWith(await db.IncidentArrestLinks.AsNoTracking().Where(l => arrestIds.Contains(l.ArrestId)).Select(l => l.IncidentId).ToListAsync(cancellationToken));
            linked.UnionWith(await db.Arrests.AsNoTracking().ReadToDecide(access)
                .Where(a => arrestIds.Contains(a.Id) && a.PrimaryIncidentId != null).Select(a => a.PrimaryIncidentId!.Value).ToListAsync(cancellationToken));
        }
        if (citationIds.Count > 0)
            linked.UnionWith(await db.IncidentCitationLinks.AsNoTracking().Where(l => citationIds.Contains(l.CitationId)).Select(l => l.IncidentId).ToListAsync(cancellationToken));
        foreach (var id in linked)
            At(CourtOrders.IncidentRecord, id).Reasons.Add(CourtOrders.MatchedLinked);
        // The field contacts linked to them (roadmap 1.17, D8): the stop an arrest or a citation came from, which names nobody
        // when the officer did not identify the driver on it.
        foreach (var id in await db.FieldContacts.AsNoTracking().ReadToDecide(access)
                     .SelectMany(x => x.Links)
                     .Where(l => (l.RecordType == InvolvementOwnerTypes.Arrest && arrestIds.Contains(l.RecordId))
                                 || (l.RecordType == InvolvementOwnerTypes.Citation && citationIds.Contains(l.RecordId)))
                     .Select(l => l.FieldContactId).Distinct().ToListAsync(cancellationToken))
            At(CourtOrders.FieldContactRecord, id).Reasons.Add(CourtOrders.MatchedLinked);
        if (!withSealed)
            await DropSealedAsync(db, access, candidates, cancellationToken);
        var incidentIds = Ids(candidates, CourtOrders.IncidentRecord);
        if (incidentIds.Count > 0)
            foreach (var x in await db.Cases.AsNoTracking().ReadToDecide(access)
                         .Where(x => incidentIds.Contains(x.IncidentId)).Select(x => new { x.Id, x.IncidentId }).ToListAsync(cancellationToken))
            {
                var c = At(CourtOrders.CaseRecord, x.Id);
                c.Reasons.Add(CourtOrders.MatchedLinked);
                c.PersonNameIds.UnionWith(candidates[(CourtOrders.IncidentRecord, x.IncidentId)].PersonNameIds);
            }

        // ---- What each record is, in the agency: its number and date. A record of another agency (a link across
        // agencies, an involvement row whose owner has gone) is not this agency's to propose. ----
        var kept = await DescribeAsync(db, access, candidates, zone, cancellationToken);

        // ---- Sealed records are proposed to a custodian of records alone, and to nobody else counted (D25) ----
        var sealedIds = await SealedAsync(db, access, kept.Select(c => (c.RecordType, c.RecordId)).ToList(), cancellationToken);
        foreach (var c in kept)
            c.IsSealed = sealedIds.Contains(c.RecordId);

        return new CourtOrderCandidateSet(InOrder(kept.Where(c => withSealed || !c.IsSealed)), matched.ToList(), personAndMerged);
    }

    /// <summary>
    /// The name records the index matches to <paramref name="order"/>'s subject, with every name merged into one of them,
    /// and nothing else: what a person on a report is compared with (D14).
    /// </summary>
    /// <param name="evenSealed">
    /// Matches by what the agency's sealed records alone hold, whoever asks: for a question about a record a custodian put on the order (B10).
    /// </param>
    public static async Task<IReadOnlySet<Guid>> PersonAsync(
        IApplicationDbContext db, RecordAccess access, Guid jurisdictionId, CourtOrder order, CancellationToken cancellationToken, bool evenSealed = false)
    {
        var dob = order.SubjectDateOfBirth?.ToDateTime(TimeOnly.MinValue);
        var probes = Readings(order.SubjectName).Select(r => new NameMatchProfile
        {
            NameType = NameTypes.Person, LastOrBusinessName = r.Last, FirstName = r.First, DateOfBirth = dob,
        }).ToList();
        return await WithMergedAsync(
            db, access, await MatchedNamesAsync(db, access, jurisdictionId, probes, withSealed: evenSealed || !access.SealedRecordsHidden, cancellationToken),
            cancellationToken);
    }

    /// <summary>
    /// The name records the name index's matcher matches to any of <paramref name="probes"/>, and the deleted ones it would:
    /// the index drops a deleted name's keys, but its involvements stay on the reports, and an order reaches deleted records
    /// (D8). Deleted names are narrowed in SQL by a word of the name or the date of birth and compared in memory.
    /// What a sealed record gave the index matches nobody, nor does a name that is on sealed records alone, unless a warrant or a protection order names it:
    /// that one shows the name to its own readers, and would tell of the seal by being left out. With <paramref name="withSealed"/> that is so of the records
    /// another agency sealed alone, which are closed to this agency's custodian too.
    /// </summary>
    private static async Task<HashSet<Guid>> MatchedNamesAsync(
        IApplicationDbContext db, RecordAccess access, Guid jurisdictionId, IReadOnlyList<NameMatchProfile> probes, bool withSealed,
        CancellationToken cancellationToken)
    {
        var matched = new HashSet<Guid>();
        // The whole index (roadmap 1.3, D15): a juvenile-only subject hidden from the clerk is still matched, so their
        // reports are counted as candidates the clerk cannot open, and the scope cannot be declared without them.
        var finder = new NameMatchFinder(db, wholeIndex: true, withoutSealedDetails: true, asCustodian: withSealed);
        foreach (var probe in probes)
            foreach (var found in await finder.FindAsync(jurisdictionId, probe, null, cancellationToken))
                matched.Add(found.Candidate.Id);

        var deletedNames = db.Names.AsNoTracking().ReadToDecide(access)
            .Where(n => n.IsDeleted && n.NameType == NameTypes.Person && n.MergedIntoNameId == null);
        var words = probes.SelectMany(p => MatchWords(p.LastOrBusinessName).Concat(MatchWords(p.FirstName))).Distinct().ToList();
        var deleted = new List<(Guid Id, string Last, string? First, DateTime? Birth)>();
        // The words have no apostrophes or periods ("o'brien" is "obrien"), so neither has the stored name compared with them.
        foreach (var word in words)
            deleted.AddRange((await deletedNames.Where(n => n.LastOrBusinessName.ToLower().Replace("'", "").Replace("’", "").Replace(".", "").Contains(word))
                    .Select(n => new { n.Id, n.LastOrBusinessName, n.FirstName, n.DateOfBirth }).ToListAsync(cancellationToken))
                .Select(n => (n.Id, n.LastOrBusinessName, n.FirstName, n.DateOfBirth)));
        if (probes.FirstOrDefault()?.DateOfBirth is { } birth)
            deleted.AddRange((await deletedNames.Where(n => n.DateOfBirth == birth)
                    .Select(n => new { n.Id, n.LastOrBusinessName, n.FirstName, n.DateOfBirth }).ToListAsync(cancellationToken))
                .Select(n => (n.Id, n.LastOrBusinessName, n.FirstName, n.DateOfBirth)));
        if (deleted.Count > 0)
        {
            var nicknames = await NicknameLookup.LoadForAsync(db, jurisdictionId, probes.Select(p => p.FirstName), cancellationToken);
            foreach (var n in deleted.DistinctBy(n => n.Id))
            {
                var profile = new NameMatchProfile { NameType = NameTypes.Person, LastOrBusinessName = n.Last, FirstName = n.First, DateOfBirth = n.Birth };
                if (probes.Any(p => NameMatcher.Compare(p, profile, nicknames).IsCandidate))
                    matched.Add(n.Id);
            }
        }
        if (matched.Count > 0)
        {
            var on = await db.JuvenileOnlyNameRecords.AsNoTracking().Where(j => matched.Contains(j.NameId))
                .Select(j => new { j.NameId, j.RecordId }).ToListAsync(cancellationToken);
            var closed = await CourtOrderSealing.ClosedSealsAsync(
                db, access, on.Select(j => j.RecordId).Distinct().ToList(), cancellationToken, evenSealed: withSealed, orNames: true);
            var alone = on.GroupBy(j => j.NameId).Where(g => g.All(j => closed.Contains(j.RecordId))).Select(g => g.Key).ToHashSet();
            if (alone.Count > 0)
                alone.ExceptWith(await OnOtherPapersAsync(db, access, alone, cancellationToken));
            matched.ExceptWith(alone);
        }
        return matched;
    }

    /// <summary>Those of <paramref name="names"/> that a warrant or a protection order of the agency names, by a name record since merged into one too.</summary>
    private static async Task<IReadOnlySet<Guid>> OnOtherPapersAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken)
    {
        var standsFor = await NamesStandingForAsync(db, access, names, cancellationToken);
        var ids = standsFor.Keys.ToList();
        var warrants = await db.Warrants.AsNoTracking().ReadToDecide(access).Where(w => ids.Contains(w.SubjectNameId))
            .Select(w => w.SubjectNameId).ToListAsync(cancellationToken);
        var orders = await db.ProtectionOrders.AsNoTracking().ReadToDecide(access).SelectMany(o => o.Parties).Where(p => ids.Contains(p.NameId))
            .Select(p => p.NameId).ToListAsync(cancellationToken);
        return warrants.Concat(orders).Select(id => standsFor[id]).ToHashSet();
    }

    private static readonly string[] TypeOrder =
    [
        CourtOrders.ArrestRecord, CourtOrders.CitationRecord, CourtOrders.IncidentRecord, CourtOrders.CaseRecord,
        CourtOrders.WarrantRecord, CourtOrders.ProtectionOrderRecord, CourtOrders.FieldContactRecord,
    ];

    /// <summary>
    /// The readings of a full name as an order states it, each a surname and a first name: "DOE, JOHN Q." is read one way;
    /// "JOHN QUINCY DOE" as "DOE" and as "QUINCY DOE" (a compound surname), each with "JOHN", and so on to three readings.
    /// A suffix (JR, III) is dropped, after a comma too ("JOHN DOE, JR." is "JOHN DOE").
    /// The name index's matcher tries each with first and last swapped as well.
    /// </summary>
    internal static IReadOnlyList<(string Last, string? First)> Readings(string fullName)
    {
        var readings = new List<(string Last, string? First)>();
        // A part after a comma that is only a suffix is not a given name: drop it before deciding how the name is written.
        var parts = fullName.Split(',', StringSplitOptions.TrimEntries).ToList();
        while (parts.Count > 1 && Words(parts[^1]) is var tail && (tail.Count == 0 || tail.All(IsSuffix)))
            parts.RemoveAt(parts.Count - 1);
        if (parts.Count > 1 && MatchNormalizer.Name(parts[0]).Length > 0)
        {
            var given = Words(string.Join(' ', parts.Skip(1)));
            readings.Add((parts[0], given.FirstOrDefault()));
        }

        // A comma says which part is the surname, so the name is read that way only.
        if (readings.Count > 0)
            return readings;
        var words = Words(string.Join(' ', parts));
        if (words.Count == 1)
            readings.Add((words[0], null));
        for (var k = words.Count - 1; k >= 1 && readings.Count < MaxReadings; k--)
            readings.Add((string.Join(' ', words.Skip(k)), words[0]));
        return readings.DistinctBy(r => (MatchNormalizer.Name(r.Last), MatchNormalizer.Name(r.First))).Take(MaxReadings).ToList();

        static bool IsSuffix(string word) => Suffixes.Contains(MatchNormalizer.Identifier(word));

        static List<string> Words(string value)
        {
            var parts = value.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(w => MatchNormalizer.Name(w).Length > 0).ToList();
            while (parts.Count > 1 && IsSuffix(parts[^1]))
                parts.RemoveAt(parts.Count - 1);
            return parts;
        }
    }

    private static readonly HashSet<string> Suffixes = new(StringComparer.Ordinal) { "JR", "SR", "II", "III", "IV", "V", "VI", "2ND", "3RD", "4TH" };

    /// <summary>The letters-only words of a name two letters long or more, lower case, for narrowing recorded names in SQL.</summary>
    private static IEnumerable<string> MatchWords(string? name) =>
        MatchNormalizer.NameForms(name).Skip(MatchNormalizer.NameForms(name).Count > 1 ? 1 : 0)
            .Where(w => w.Length >= 2).Select(w => w.ToLowerInvariant());

    /// <summary>A surname word this long or longer is looked for anywhere in a recorded surname; a shorter one only whole.</summary>
    private const int LongWord = 4;

    private sealed record Snapshot(string RecordType, Guid RecordId, string NameType, string LastOrBusinessName, string? FirstName, DateTime? DateOfBirth);

    /// <summary>
    /// The recorded names of arrests and citations worth comparing: those whose surname contains a word of the subject's
    /// surname (both sides lower-cased), and those with the subject's date of birth. The comparison itself is the name
    /// index's matcher, in memory.
    /// </summary>
    private static async Task<List<Snapshot>> SnapshotsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<string> words, DateTime? dob, CancellationToken cancellationToken)
    {
        var arrests = db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(access);
        var citations = db.CitationNameSnapshots.AsNoTracking().ReadToDecide(access);
        var found = new List<Snapshot>();
        // The words are normalised without apostrophes or periods ("O'BRIEN" is "obrien"), so the recorded surname is
        // compared without them too, or "O'Brien" as recorded would never contain "obrien". A word of four letters or more
        // is looked for anywhere in it; a shorter one ("Li", "Ng") only as a whole word, or it would match a large share
        // of every surname held.
        foreach (var word in words.Where(w => w.Length >= LongWord))
        {
            found.AddRange(await arrests.Where(s => s.LastOrBusinessName.ToLower().Replace("'", "").Replace("’", "").Replace(".", "").Contains(word))
                .Select(s => new Snapshot(CourtOrders.ArrestRecord, s.ArrestId, s.NameType, s.LastOrBusinessName, s.FirstName, s.DateOfBirth))
                .ToListAsync(cancellationToken));
            found.AddRange(await citations.Where(s => s.LastOrBusinessName.ToLower().Replace("'", "").Replace("’", "").Replace(".", "").Contains(word))
                .Select(s => new Snapshot(CourtOrders.CitationRecord, s.CitationId, s.NameType, s.LastOrBusinessName, s.FirstName, s.DateOfBirth))
                .ToListAsync(cancellationToken));
        }
        foreach (var word in words.Where(w => w.Length < LongWord))
        {
            string first = word + " ", firstHyphen = word + "-", last = " " + word, lastHyphen = "-" + word;
            found.AddRange(await arrests
                .Where(s => s.LastOrBusinessName.ToLower().Replace("'", "").Replace("’", "").Replace(".", "") == word
                            || s.LastOrBusinessName.ToLower().StartsWith(first) || s.LastOrBusinessName.ToLower().StartsWith(firstHyphen)
                            || s.LastOrBusinessName.ToLower().EndsWith(last) || s.LastOrBusinessName.ToLower().EndsWith(lastHyphen))
                .Select(s => new Snapshot(CourtOrders.ArrestRecord, s.ArrestId, s.NameType, s.LastOrBusinessName, s.FirstName, s.DateOfBirth))
                .ToListAsync(cancellationToken));
            found.AddRange(await citations
                .Where(s => s.LastOrBusinessName.ToLower().Replace("'", "").Replace("’", "").Replace(".", "") == word
                            || s.LastOrBusinessName.ToLower().StartsWith(first) || s.LastOrBusinessName.ToLower().StartsWith(firstHyphen)
                            || s.LastOrBusinessName.ToLower().EndsWith(last) || s.LastOrBusinessName.ToLower().EndsWith(lastHyphen))
                .Select(s => new Snapshot(CourtOrders.CitationRecord, s.CitationId, s.NameType, s.LastOrBusinessName, s.FirstName, s.DateOfBirth))
                .ToListAsync(cancellationToken));
        }
        if (dob is { } birth)
        {
            found.AddRange(await arrests.Where(s => s.DateOfBirth == birth)
                .Select(s => new Snapshot(CourtOrders.ArrestRecord, s.ArrestId, s.NameType, s.LastOrBusinessName, s.FirstName, s.DateOfBirth))
                .ToListAsync(cancellationToken));
            found.AddRange(await citations.Where(s => s.DateOfBirth == birth)
                .Select(s => new Snapshot(CourtOrders.CitationRecord, s.CitationId, s.NameType, s.LastOrBusinessName, s.FirstName, s.DateOfBirth))
                .ToListAsync(cancellationToken));
        }
        return found.DistinctBy(s => (s.RecordType, s.RecordId)).ToList();
    }

    /// <summary>
    /// The people of field contacts whose surname as recorded contains a word of the subject's, narrowed as
    /// <see cref="SnapshotsAsync"/> narrows an arrest's or a citation's, each with what they were to the contact.
    /// </summary>
    private static async Task<List<(Snapshot Recorded, FieldContactPersonRole Role)>> ContactSnapshotsAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<string> words, CancellationToken cancellationToken)
    {
        var people = db.FieldContacts.AsNoTracking().ReadToDecide(access)
            .SelectMany(x => x.Persons)
            .Where(p => p.Snapshot != null)
            .Select(p => new
            {
                p.Id, p.FieldContactId, p.Role, p.Snapshot!.NameType, p.Snapshot.LastOrBusinessName, p.Snapshot.FirstName, p.Snapshot.DateOfBirth,
                Plain = p.Snapshot.LastOrBusinessName.ToLower().Replace("'", "").Replace("’", "").Replace(".", ""),
            });
        var found = new Dictionary<Guid, (Snapshot, FieldContactPersonRole)>();
        foreach (var word in words)
        {
            string first = word + " ", firstHyphen = word + "-", last = " " + word, lastHyphen = "-" + word;
            var matching = word.Length >= LongWord
                ? people.Where(p => p.Plain.Contains(word))
                : people.Where(p => p.Plain == word || p.Plain.StartsWith(first) || p.Plain.StartsWith(firstHyphen)
                                    || p.Plain.EndsWith(last) || p.Plain.EndsWith(lastHyphen));
            foreach (var p in await matching.ToListAsync(cancellationToken))
                found[p.Id] = (new Snapshot(CourtOrders.FieldContactRecord, p.FieldContactId, p.NameType, p.LastOrBusinessName, p.FirstName, p.DateOfBirth), p.Role);
        }
        return found.Values.ToList();
    }

    private static NameMatchProfile Profile(Snapshot s) => new()
    {
        NameType = s.NameType, LastOrBusinessName = s.LastOrBusinessName, FirstName = s.FirstName, DateOfBirth = s.DateOfBirth,
    };

    private static void AddRecorded(
        Func<string, Guid, CourtOrderCandidate> at, Snapshot s, IReadOnlyList<NameMatchProfile> probes, DateTime? dob,
        NicknameTable nicknames)
    {
        var type = s.RecordType;
        if (s.NameType != NameTypes.Person)
            return;
        var recorded = Profile(s);
        if (probes.Any(p => NameMatcher.Compare(p, recorded, nicknames).IsCandidate))
            at(type, s.RecordId).Reasons.Add(CourtOrders.MatchedRecordedName);
        if (dob is { } birth && s.DateOfBirth?.Date == birth)
            at(type, s.RecordId).Reasons.Add(CourtOrders.MatchedDateOfBirth);
    }

    private static List<Guid> Ids(Dictionary<(string, Guid), CourtOrderCandidate> candidates, string type) =>
        candidates.Values.Where(c => c.RecordType == type).Select(c => c.RecordId).ToList();

    /// <summary>The candidates that are records of the caller's agency, each with its number and date; the rest are dropped.</summary>
    private static async Task<List<CourtOrderCandidate>> DescribeAsync(
        IApplicationDbContext db, RecordAccess access, Dictionary<(string, Guid), CourtOrderCandidate> candidates, TimeZoneInfo zone,
        CancellationToken cancellationToken)
    {
        var kept = new List<CourtOrderCandidate>();
        var arrests = Ids(candidates, CourtOrders.ArrestRecord);
        foreach (var a in await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrests.Contains(a.Id))
                     .Select(a => new { a.Id, a.RecordNumber, a.ArrestedAt }).ToListAsync(cancellationToken))
            kept.Add(Describe(candidates[(CourtOrders.ArrestRecord, a.Id)], a.RecordNumber, DateOnly.FromDateTime(a.ArrestedAt)));
        var citations = Ids(candidates, CourtOrders.CitationRecord);
        foreach (var x in await db.Citations.AsNoTracking().ReadToDecide(access).Where(x => citations.Contains(x.Id))
                     .Select(x => new { x.Id, x.RecordNumber, x.IssueDate }).ToListAsync(cancellationToken))
            kept.Add(Describe(candidates[(CourtOrders.CitationRecord, x.Id)], x.RecordNumber, DateOnly.FromDateTime(x.IssueDate)));
        var incidents = Ids(candidates, CourtOrders.IncidentRecord);
        foreach (var i in await db.Incidents.AsNoTracking().ReadToDecide(access).Where(i => incidents.Contains(i.Id))
                     .Select(i => new { i.Id, i.RecordNumber, i.OccurredOn, i.OccurredOnOffsetMinutes, i.TimeZoneId }).ToListAsync(cancellationToken))
            kept.Add(Describe(candidates[(CourtOrders.IncidentRecord, i.Id)], i.RecordNumber,
                i.OccurredOn is { } when ? DateOnly.FromDateTime(OccurredLocal(when, i.OccurredOnOffsetMinutes, i.TimeZoneId, zone)) : null));
        var cases = Ids(candidates, CourtOrders.CaseRecord);
        foreach (var x in await db.Cases.AsNoTracking().ReadToDecide(access).Where(x => cases.Contains(x.Id))
                     .Select(x => x.Id).ToListAsync(cancellationToken))
            kept.Add(candidates[(CourtOrders.CaseRecord, x)]);
        var warrants = Ids(candidates, CourtOrders.WarrantRecord);
        foreach (var w in await db.Warrants.AsNoTracking().ReadToDecide(access).Where(w => warrants.Contains(w.Id))
                     .Select(w => new { w.Id, w.RecordNumber, w.IssuedOn }).ToListAsync(cancellationToken))
            kept.Add(Describe(candidates[(CourtOrders.WarrantRecord, w.Id)], w.RecordNumber, w.IssuedOn));
        var protectionOrders = Ids(candidates, CourtOrders.ProtectionOrderRecord);
        foreach (var o in await db.ProtectionOrders.AsNoTracking().ReadToDecide(access).Where(o => protectionOrders.Contains(o.Id))
                     .Select(o => new { o.Id, o.RecordNumber, o.IssuedOn }).ToListAsync(cancellationToken))
            kept.Add(Describe(candidates[(CourtOrders.ProtectionOrderRecord, o.Id)], o.RecordNumber, o.IssuedOn));
        var contacts = Ids(candidates, CourtOrders.FieldContactRecord);
        foreach (var c in await db.FieldContacts.AsNoTracking().ReadToDecide(access).Where(c => contacts.Contains(c.Id))
                     .Select(c => new { c.Id, c.RecordNumber, c.ContactedAtUtc, c.ContactedAtOffsetMinutes, c.TimeZoneId }).ToListAsync(cancellationToken))
            kept.Add(Describe(candidates[(CourtOrders.FieldContactRecord, c.Id)], c.RecordNumber,
                DateOnly.FromDateTime(OccurredLocal(c.ContactedAtUtc, c.ContactedAtOffsetMinutes, c.TimeZoneId, zone))));
        return kept;

        static CourtOrderCandidate Describe(CourtOrderCandidate c, long number, DateOnly? on)
        {
            c.RecordNumber = number;
            c.On = on;
            return c;
        }
    }

    /// <summary>The incident's (or field contact's) time on the clock where it happened, or the agency's when it was not recorded.</summary>
    internal static DateTime OccurredLocal(DateTime occurredOnUtc, short? offsetMinutes, string? timeZoneId, TimeZoneInfo zone) =>
        RecordTimes.Incident(DateTime.SpecifyKind(occurredOnUtc, DateTimeKind.Utc), offsetMinutes, timeZoneId, zone).Local;

    /// <summary>Takes the candidates under a seal out of <paramref name="candidates"/>.</summary>
    private static async Task DropSealedAsync(
        IApplicationDbContext db, RecordAccess access, Dictionary<(string, Guid), CourtOrderCandidate> candidates,
        CancellationToken cancellationToken)
    {
        var sealedIds = await SealedAsync(db, access, [.. candidates.Keys], cancellationToken);
        foreach (var key in candidates.Keys.Where(k => sealedIds.Contains(k.Item2)).ToList())
            candidates.Remove(key);
    }

    /// <summary>
    /// The records under a seal among <paramref name="records"/>: an arrest, citation, incident or field contact carrying the flag, and a case whose incident
    /// does. A warrant or a protection order never carries it (1.3 restricts reports, arrests, citations and contacts); a sealed warrant
    /// (roadmap 1.16, D21) is the warrant module's, shown to its readers who may read sealed warrants and counted for others.
    /// </summary>
    public static async Task<IReadOnlySet<Guid>> SealedAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyList<(string RecordType, Guid RecordId)> records, CancellationToken cancellationToken)
    {
        var sealedFlag = (int)RecordRestrictions.Sealed;
        var recordIds = records.Where(c => c.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord or CourtOrders.IncidentRecord
                or CourtOrders.FieldContactRecord)
            .Select(c => c.RecordId).ToList();
        var caseIds = records.Where(c => c.RecordType == CourtOrders.CaseRecord).Select(c => c.RecordId).ToList();
        var caseIncidents = caseIds.Count == 0
            ? []
            : await db.Cases.AsNoTracking().ReadToDecide(access).Where(x => caseIds.Contains(x.Id))
                .Select(x => new { x.Id, x.IncidentId }).ToListAsync(cancellationToken);
        var ids = recordIds.Concat(caseIncidents.Select(x => x.IncidentId)).Distinct().ToList();
        if (ids.Count == 0)
            return new HashSet<Guid>();
        var agencyId = access.AgencyId;
        var sealedRecords = (await db.RestrictedRecords.AsNoTracking()
            .Where(r => r.AgencyId == agencyId && ids.Contains(r.RecordId) && (r.Restrictions & sealedFlag) != 0 && r.RecordType != CourtOrders.NameRecord)
            .Select(r => r.RecordId).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var x in caseIncidents.Where(x => sealedRecords.Contains(x.IncidentId)))
            sealedRecords.Add(x.Id);
        return sealedRecords;
    }

    /// <summary>
    /// <paramref name="names"/> and every name record merged into one of them, each with the one of them it stands for: a copy
    /// or a filing made before a merge names the record as it was then.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, Guid>> NamesStandingForAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken)
    {
        var all = await WithMergedAsync(db, access, names, cancellationToken);
        return all.ToDictionary(id => id, id => all.SurvivorOf.GetValueOrDefault(id, id));
    }

    /// <summary><paramref name="names"/> with every name record merged into one of them, through a chain of merges.</summary>
    private static async Task<MergedNames> WithMergedAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlyCollection<Guid> names, CancellationToken cancellationToken)
    {
        var all = new MergedNames(names);
        var frontier = names.ToList();
        for (var round = 0; round < MaxMerges && frontier.Count > 0; round++)
        {
            var batch = frontier;
            var merged = await db.Names.AsNoTracking().ReadToDecide(access)
                .Where(n => n.MergedIntoNameId != null && batch.Contains(n.MergedIntoNameId.Value))
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value }).ToListAsync(cancellationToken);
            frontier = [];
            foreach (var n in merged.Where(n => all.Add(n.Id)))
            {
                all.SurvivorOf[n.Id] = all.SurvivorOf.GetValueOrDefault(n.Into, n.Into);
                frontier.Add(n.Id);
            }
        }
        return all;
    }

    /// <summary>Name records standing for the matched persons, each merged name mapped to the survivor it was matched through.</summary>
    private sealed class MergedNames : HashSet<Guid>, IReadOnlySet<Guid>
    {
        public MergedNames(IEnumerable<Guid> names) : base(names) { }

        public Dictionary<Guid, Guid> SurvivorOf { get; } = [];
    }

    /// <summary>
    /// The candidates the caller may open: the record type's read permission, the agency and the record's restrictions
    /// (1.3), whether or not the record is deleted (D8), as a scope line asks (<see cref="CourtOrderRules.ReadableIdsAsync"/>);
    /// for a warrant, a protection order or a field contact, its module's read (a sealed warrant: the sealed-warrant read as
    /// well; a contact: its restrictions too).
    /// </summary>
    public static async Task<IReadOnlySet<(string Type, Guid Id)>> ReadableAsync(
        IApplicationDbContext db, RecordAccess access, IEnumerable<CourtOrderCandidate> candidates, CancellationToken cancellationToken)
    {
        var readable = new HashSet<(string, Guid)>();
        foreach (var group in candidates.GroupBy(c => c.RecordType))
            foreach (var id in await CourtOrderRules.ReadableIdsAsync(db, access, group.Key, group.Select(c => c.RecordId).ToList(), cancellationToken))
                readable.Add((group.Key, id));
        return readable;
    }

    /// <summary>
    /// How many of the candidates are undecided on <paramref name="order"/>, those the caller cannot open included: what
    /// declaring the scope, confirming it, and closing as no records or cannot identify each refuse while it is above
    /// nought (D8).
    /// </summary>
    public static async Task<int> UndecidedAsync(
        IApplicationDbContext db, RecordAccess access, Guid jurisdictionId, CourtOrder order, TimeZoneInfo zone,
        CancellationToken cancellationToken) =>
        (await RunAsync(db, access, jurisdictionId, order, zone, cancellationToken)).Undecided(order).Count;
}

/// <summary>
/// What a record holds that changes how an order's line on it is decided, read to decide: whether its subject was under
/// the adult criminal age at the time (D12), and whether a report concerns someone besides the person (D14). Values are
/// never shown, only these answers.
/// </summary>
internal static class CourtOrderRecordFacts
{
    /// <summary>
    /// The records whose subject was under <paramref name="adultCriminalAge"/> at the time, by every known date of birth
    /// (the name record's, any other the person gave, a merged name's, and as recorded on the record), the exports' rule
    /// (any reading under the age counts): an arrest's arrestee on the day of the arrest, on its incident's or on a charge's
    /// offense date (<see cref="LinkedRecordFacts.ConductOfArrest"/>); a citation's defendant on the
    /// day it was issued; for an incident, the person the order concerns (one of <paramref name="person"/>'s name records)
    /// in an offender's role on the day they were involved or the day it occurred, or as the arrestee or defendant of an
    /// arrest or citation linked to it; a case follows its incident. Where the index matched no name to the order's
    /// subject, any person in an offender's role counts, since the person cannot be told apart. An unknown age is not
    /// counted: the warning is for a known juvenile (D12 warns and records, it never refuses). An arrest or a citation whose seal is closed to the
    /// caller is left out, and so is a date of birth the index has from a record so closed: the answer would tell them that it is there
    /// (<see cref="CourtOrderSealing"/>).
    /// </summary>
    /// <param name="byCitations">Whether a citation of the person makes the report it is on count too.</param>
    /// <param name="evenSealed">Leaves out no seal of the caller's agency, as <see cref="CourtOrderSealing.ClosedSealsAsync"/> says.</param>
    public static async Task<IReadOnlySet<Guid>> JuvenileAsync(
        IApplicationDbContext db, RecordAccess access, int adultCriminalAge, TimeZoneInfo zone, IReadOnlySet<Guid> person,
        IReadOnlyCollection<(string Type, Guid Id)> records, CancellationToken cancellationToken, bool byCitations = true, bool evenSealed = false)
    {
        var juvenile = new HashSet<Guid>();
        var caseIds = records.Where(r => r.Type == CourtOrders.CaseRecord).Select(r => r.Id).ToList();
        var caseIncident = caseIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.Cases.AsNoTracking().ReadToDecide(access).Where(x => caseIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.IncidentId, cancellationToken);
        var incidentIds = records.Where(r => r.Type == CourtOrders.IncidentRecord).Select(r => r.Id).Concat(caseIncident.Values).Distinct().ToList();

        // Arrests and citations asked about, and those linked to an incident asked about.
        var arrestIncidents = incidentIds.Count == 0 ? [] : await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => incidentIds.Contains(l.IncidentId)).Select(l => new { l.ArrestId, l.IncidentId }).ToListAsync(cancellationToken);
        var citationIncidents = incidentIds.Count == 0 ? [] : await db.IncidentCitationLinks.AsNoTracking()
            .Where(l => incidentIds.Contains(l.IncidentId)).Select(l => new { l.CitationId, l.IncidentId }).ToListAsync(cancellationToken);
        var arrestIds = records.Where(r => r.Type == CourtOrders.ArrestRecord).Select(r => r.Id).Concat(arrestIncidents.Select(l => l.ArrestId)).Distinct().ToList();
        var citationIds = records.Where(r => r.Type == CourtOrders.CitationRecord).Select(r => r.Id).Concat(citationIncidents.Select(l => l.CitationId)).Distinct().ToList();

        var arrests = arrestIds.Count == 0 ? [] : await db.Arrests.AsNoTracking().ReadToDecide(access)
            .Where(a => arrestIds.Contains(a.Id) || (a.PrimaryIncidentId != null && incidentIds.Contains(a.PrimaryIncidentId.Value)))
            .Select(a => new { a.Id, a.NameId, a.ArrestedAt, a.PrimaryIncidentId }).ToListAsync(cancellationToken);
        var citations = citationIds.Count == 0 ? [] : await db.Citations.AsNoTracking().ReadToDecide(access)
            .Where(x => citationIds.Contains(x.Id)).Select(x => new { x.Id, x.DefendantNameId, x.IssueDate }).ToListAsync(cancellationToken);
        var closed = await CourtOrderSealing.ClosedSealsAsync(db, access, arrests.Select(a => a.Id).Concat(citations.Select(c => c.Id)).ToList(), cancellationToken, evenSealed);
        arrests.RemoveAll(a => closed.Contains(a.Id));
        citations.RemoveAll(c => closed.Contains(c.Id));
        var arrestSnapshots = await ReleaseDecideReads.ArrestSnapshotsAsync(db, access, arrests.Select(a => a.Id).ToList(), cancellationToken);
        var citationSnapshots = await ReleaseDecideReads.CitationSnapshotsAsync(db, access, citations.Select(c => c.Id).ToList(), cancellationToken);

        var involvements = incidentIds.Count == 0 ? [] : await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && incidentIds.Contains(x.OwnerId) && x.UnlinkedAtUtc == null && !x.IsDeleted)
            .Select(x => new { x.OwnerId, x.NameId, x.RoleId, x.InvolvedOn, x.EstimatedAgeHigh, SnapshotBirth = x.Snapshot != null ? x.Snapshot.DateOfBirth : null })
            .ToListAsync(cancellationToken);
        var roleIds = involvements.Select(x => x.RoleId).Distinct().ToList();
        var roles = roleIds.Count == 0 ? new Dictionary<Guid, string>() : await db.PicklistItems.AsNoTracking()
            .IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => roleIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Value, cancellationToken);
        var occurred = incidentIds.Count == 0 ? new Dictionary<Guid, DateTime?>() : (await db.Incidents.AsNoTracking().ReadToDecide(access)
                .Where(i => incidentIds.Contains(i.Id)).Select(i => new { i.Id, i.OccurredOn, i.OccurredOnOffsetMinutes, i.TimeZoneId })
                .ToListAsync(cancellationToken))
            .ToDictionary(i => i.Id, i => i.OccurredOn is { } when
                ? (DateTime?)CourtOrderCandidateSearch.OccurredLocal(when, i.OccurredOnOffsetMinutes, i.TimeZoneId, zone).Date
                : null);

        var nameIds = arrests.Select(a => a.NameId).Concat(citations.Select(c => c.DefendantNameId)).Concat(involvements.Select(x => (Guid?)x.NameId))
            .OfType<Guid>().Distinct().ToList();
        var (names, survivorOf) = await ReleaseDecideReads.NamesAsync(db, access, nameIds, cancellationToken,
            sources => CourtOrderSealing.ClosedSealsAsync(db, access, sources, cancellationToken, evenSealed));
        IEnumerable<DateTime?> Births(Guid? nameId, DateTime? recorded)
        {
            yield return recorded;
            if (nameId is not { } id)
                yield break;
            var facts = names.GetValueOrDefault(survivorOf.GetValueOrDefault(id, id)) ?? names.GetValueOrDefault(id);
            if (facts is null)
                yield break;
            yield return facts.DateOfBirth;
            foreach (var other in facts.OtherDatesOfBirth)
                yield return other;
        }
        bool Under(IEnumerable<DateTime?> births, DateTime? on) =>
            on is { } day && births.OfType<DateTime>().Any() && ExportContext.WasJuvenile(births.ToList(), [day], adultCriminalAge);

        var conduct = new LinkedRecordFacts(db);
        await conduct.LoadAsync([], [], cancellationToken, arrests.Select(a => a.Id));
        var juvenileArrests = arrests.Where(a => new[] { a.ArrestedAt.Date, conduct.ConductOfArrest(a.Id, zone) }
            .Any(on => Under(Births(a.NameId, arrestSnapshots.GetValueOrDefault(a.Id)?.DateOfBirth), on))).ToList();
        var juvenileCitations = citations.Where(c => Under(Births(c.DefendantNameId, citationSnapshots.GetValueOrDefault(c.Id)?.DateOfBirth), c.IssueDate.Date)).ToList();
        juvenile.UnionWith(juvenileArrests.Select(a => a.Id));
        juvenile.UnionWith(juvenileCitations.Select(c => c.Id));

        // On a report, the person the order concerns; anyone, where no name was matched to tell them apart.
        bool Concerned(Guid? nameId) => person.Count == 0 || nameId is { } id && person.Contains(id);
        foreach (var incidentId in incidentIds)
        {
            var offenders = involvements.Where(x => x.OwnerId == incidentId && Concerned(x.NameId)
                && (roles.GetValueOrDefault(x.RoleId) is not { } role || !VictimPseudonyms.NonOffenderRoles.Contains(role)));
            var under = offenders.Any(x => Under(Births(x.NameId, x.SnapshotBirth), x.InvolvedOn?.Date ?? occurred.GetValueOrDefault(incidentId))
                                           || x.EstimatedAgeHigh is { } high && high < adultCriminalAge)
                || juvenileArrests.Any(a => Concerned(a.NameId)
                                            && (a.PrimaryIncidentId == incidentId || arrestIncidents.Any(l => l.ArrestId == a.Id && l.IncidentId == incidentId)))
                || byCitations && juvenileCitations.Any(c => Concerned(c.DefendantNameId)
                                              && citationIncidents.Any(l => l.CitationId == c.Id && l.IncidentId == incidentId));
            if (under)
                juvenile.Add(incidentId);
        }
        foreach (var (caseId, incidentId) in caseIncident)
            if (juvenile.Contains(incidentId))
                juvenile.Add(caseId);
        return juvenile;
    }

    /// <summary>
    /// The records among <paramref name="records"/> that are not the person's alone, which are removed only on the
    /// adviser's instruction: an incident (and, by its incident, a case) that concerns someone besides the person (D14): a
    /// person on it who is not one of <paramref name="person"/>'s name records, anyone in the victim's role, a victim
    /// segment for anyone but society, an offender of its crime data who is somebody else, somebody else who drove or owned a vehicle on it or owned an item,
    /// or a linked arrest or citation of anyone else; and an arrest, a citation or a name
    /// record whose arrestee, defendant or name is not one of the person's. A record with no person counts as someone
    /// else's. An arrest or a citation whose seal is closed to the caller is left out, as <see cref="JuvenileAsync"/> leaves it out.
    /// </summary>
    /// <param name="evenSealed">Leaves out no seal of the caller's agency, as <see cref="CourtOrderSealing.ClosedSealsAsync"/> says.</param>
    public static async Task<IReadOnlySet<Guid>> ConcernsOthersAsync(
        IApplicationDbContext db, RecordAccess access, IReadOnlySet<Guid> person,
        IReadOnlyCollection<(string Type, Guid Id)> records, CancellationToken cancellationToken, bool evenSealed = false)
    {
        var others = new HashSet<Guid>();
        var ownArrests = records.Where(r => r.Type == CourtOrders.ArrestRecord).Select(r => r.Id).ToList();
        if (ownArrests.Count > 0)
            others.UnionWith((await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => ownArrests.Contains(a.Id))
                    .Select(a => new { a.Id, a.NameId }).ToListAsync(cancellationToken))
                .Where(a => a.NameId is not { } nameId || !person.Contains(nameId)).Select(a => a.Id));
        var ownCitations = records.Where(r => r.Type == CourtOrders.CitationRecord).Select(r => r.Id).ToList();
        if (ownCitations.Count > 0)
            others.UnionWith((await db.Citations.AsNoTracking().ReadToDecide(access).Where(c => ownCitations.Contains(c.Id))
                    .Select(c => new { c.Id, c.DefendantNameId }).ToListAsync(cancellationToken))
                .Where(c => c.DefendantNameId is not { } nameId || !person.Contains(nameId)).Select(c => c.Id));
        others.ExceptWith(await CourtOrderSealing.ClosedSealsAsync(db, access, [.. others], cancellationToken, evenSealed));
        others.UnionWith(records.Where(r => r.Type == CourtOrders.NameRecord && !person.Contains(r.Id)).Select(r => r.Id));

        var caseIds = records.Where(r => r.Type == CourtOrders.CaseRecord).Select(r => r.Id).ToList();
        var caseIncident = caseIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.Cases.AsNoTracking().ReadToDecide(access).Where(x => caseIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.IncidentId, cancellationToken);
        var incidentIds = records.Where(r => r.Type == CourtOrders.IncidentRecord).Select(r => r.Id).Concat(caseIncident.Values).Distinct().ToList();
        if (incidentIds.Count == 0)
            return others;

        var involvements = await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && incidentIds.Contains(x.OwnerId) && x.UnlinkedAtUtc == null && !x.IsDeleted)
            .Select(x => new { x.OwnerId, x.NameId, x.RoleId }).ToListAsync(cancellationToken);
        var roleIds = involvements.Select(x => x.RoleId).Distinct().ToList();
        var victimRoles = roleIds.Count == 0 ? [] : (await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                .Where(x => roleIds.Contains(x.Id)).Select(x => new { x.Id, x.Value }).ToListAsync(cancellationToken))
            .Where(x => string.Equals(x.Value, "Victim", StringComparison.OrdinalIgnoreCase)).Select(x => x.Id).ToHashSet();
        foreach (var x in involvements.Where(x => !person.Contains(x.NameId) || victimRoles.Contains(x.RoleId)))
            others.Add(x.OwnerId);

        var society = NibrsCodes.VictimSociety;
        var personIds = person.ToList();
        others.UnionWith(await db.Incidents.AsNoTracking().ReadToDecide(access)
            .Where(i => incidentIds.Contains(i.Id) && (i.Victims.Any(v => v.VictimType != society)
                                                       || i.Offenders.Any(o => o.NameId != null && !personIds.Contains(o.NameId.Value))))
            .Select(i => i.Id).ToListAsync(cancellationToken));
        others.UnionWith((await CourtOrderDriversAndOwners.OnAsync(db, access, InvolvementOwnerTypes.Incident, incidentIds, cancellationToken))
            .Where(x => !person.Contains(x.NameId)).Select(x => x.RecordId));

        others.UnionWith((await CourtOrderSealing.LinkedAsync(db, access, incidentIds, cancellationToken, evenSealed))
            .Where(l => l.NameId is not { } nameId || !person.Contains(nameId)).Select(l => l.IncidentId));

        foreach (var (caseId, incidentId) in caseIncident)
            if (others.Contains(incidentId))
                others.Add(caseId);
        return others;
    }
}
