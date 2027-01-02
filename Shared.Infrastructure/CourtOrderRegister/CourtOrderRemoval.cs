using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Audit;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <inheritdoc cref="ICourtOrderRemoval"/>
/// <remarks>
/// Whatever is unsure refuses the order: a record of someone else's must never go with this one, and a record half removed
/// must never be called done. So the plan is made whole before anything is written, the rows deleted are the rows planned and
/// no others, and before the commit every way to a removed record is asked again and must find nothing. A removal repeated
/// after a restore (<see cref="CourtOrderSubject.Again"/>) is this same work, from the journal's own list.
/// </remarks>
internal sealed partial class CourtOrderRemoval(
    AppDbContext db, IDbContextTransaction transaction, CourtOrderSubject order, IServiceScopeFactory scopes, ICourtOrderJournalStore journal,
    CourtOrderAfterCommit afterCommit, IAuditTombstones tombstones, ILogger logger) : ICourtOrderRemoval
{
    private static readonly CourtOrderKeyRule[] Follows = [CourtOrderKeyRule.GoesWith];

    private readonly CourtOrderTables _tables = new(db);
    private readonly CourtOrderWalk _walk = new(new CourtOrderTables(db));
    private readonly CourtOrderRows _taken = new();
    private readonly List<CourtOrderEdit> _edits = [];
    private readonly List<CourtOrderObstacle> _obstacles = [];
    private readonly List<CourtOrderPendingFile> _files = [];
    private readonly Dictionary<Guid, List<CourtOrderJournalFile>> _filesOf = [];
    private readonly Dictionary<(Guid Line, string Table), int> _notCleared = [];

    /// <summary>What goes with a name record and is of another agency's work with it: neither counted nor journaled (<see cref="SetApartRowsOfOthersAsync"/>).</summary>
    private readonly CourtOrderRows _ofOthers = new();

    /// <summary>The incidents of other agencies that a detail was learned from (<see cref="ReportsOfOthersAsync"/>).</summary>
    private readonly HashSet<Guid> _incidentsOfOthers = [];

    /// <summary>Narratives that stay because a surviving record links to them too: their text is read.</summary>
    private readonly Dictionary<Guid, Guid> _keptNarratives = [];

    /// <summary>For a surviving incident a removed arrest or citation was on: the lines of those.</summary>
    private readonly Dictionary<Guid, HashSet<Guid>> _incidents = [];

    /// <summary>Incidents that stay and whose crime report was cut: the ones above, and one a removed record was taken off before.</summary>
    private readonly HashSet<Guid> _reported = [];

    private CourtOrderSurvivors _survivors = CourtOrderSurvivors.None;
    private Dictionary<Guid, CourtOrderLineRemoval> _entries = [];
    private HashSet<Guid> _restricted = [];
    private HashSet<Guid> _sealed = [];

    /// <summary>Of a removal repeated, the lines whose record was gone before it: whether everyone could open it can no longer be asked.</summary>
    private readonly HashSet<Guid> _notThere = [];
    private Dictionary<Guid, CourtOrderJournalContent> _journaled = [];
    private bool _planned;
    private bool _deleted;

    /// <summary>Which names the records that this changes or takes away closed to somebody, read before anything is deleted (PR 7b-4).</summary>
    private IReadOnlyList<JuvenileOnlyNames.Closing> _closings = [];

    /// <summary>What the journal will say of the agency's other orders that this removal left with no record.</summary>
    private IReadOnlyList<CourtOrderReductionNote> _endings = [];

    /// <summary>The lines that take their record away, as the order lists them.</summary>
    private readonly IReadOnlyList<CourtOrderSubjectLine> _lines = order.Lines;

    /// <summary>The seal of the records the order keeps closed, in this transaction; its journal entries go out with the removal's own.</summary>
    private readonly CourtOrderMarking? _closed = order is { Asked.HasClosedRetainedLine: true, OnlyLook: false, Again: false }
        ? new CourtOrderMarking(db, transaction, order.Asked, scopes, journal, afterCommit, logger, withinRemoval: true)
        : null;

    public ICourtOrderMarking? Closed => _closed;

    /// <summary>The table of each kind of scope line.</summary>
    internal static string TableOf(string recordType) =>
        FindTableOf(recordType) ?? throw new InvalidOperationException("Not a kind of record a scope line names.");

    internal static string? FindTableOf(string recordType) => recordType switch
    {
        CourtOrders.ArrestRecord => "Arrests",
        CourtOrders.CitationRecord => "Citations",
        CourtOrders.IncidentRecord => "Incidents",
        CourtOrders.CaseRecord => "Cases",
        CourtOrders.NameRecord => "Names",
        _ => null,
    };

    /// <summary>The kind of scope line of each table of whole records.</summary>
    internal static string TypeOf(string table) => CourtOrders.RecordTypes.First(type => FindTableOf(type) == table);

    /// <summary>The tables of whole records, each a kind a scope line can name.</summary>
    internal static readonly IReadOnlyList<string> SubjectTables = ["Arrests", "Citations", "Incidents", "Cases", "Names"];

    public async Task<CourtOrderRemovalPlan> PlanAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadPlanAsync(personNames, cancellationToken);
        }
        catch (Exception exception) when (IsRace(exception))
        {
            throw CaughtUp(exception);
        }
    }

    private async Task<CourtOrderRemovalPlan> ReadPlanAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        if (_planned)
            throw new InvalidOperationException("The order was already planned.");
        RequireRuleForEveryTable();
        if (order.BesideSeal)
            await ReadTextsBesideSealAsync(cancellationToken);
        else if (await HoldRecordsAsync(cancellationToken))
        {
            _sealed = await SealedAsync(db, _lines, cancellationToken);
            await _walk.FollowAsync(_taken, _lines.Where(l => !l.TakesPersonOut).Select(l => (TableOf(l.RecordType), l.RecordId, l.Id)), null, Follows, cancellationToken);
            await TakeJournaledAsync(cancellationToken);
            await CourtOrderGather.TakeKeptByMergesAsync(db, RecordAccess.AllOf(order.AgencyId), _walk, _taken, cancellationToken);
            await TakeEvidenceRequestsAsync(cancellationToken);
            await AskIdentitiesAsync(cancellationToken);
            personNames = await TakePersonAsync(personNames, cancellationToken);
            await FindIncidentsAsync(cancellationToken);
            await TakeFilingsAsync(personNames, cancellationToken);
            await RefusePacketsOfRecordsAsync(cancellationToken);
            await TakeProposalsAsync(personNames, cancellationToken);
            await TakeRequestsAsync(cancellationToken);
            await TakeKeyedAsync(cancellationToken);
            await TakeCopiesOfIdentitiesAsync(cancellationToken);
            await TakeBlottersAsync(cancellationToken);
            await TakeStateReportsAsync(cancellationToken);
            while (await CourtOrderGather.TakeSharedAsync(db, _walk, _taken, _keptNarratives, cancellationToken))
            {
            }
            await TakeOldDescriptionsAsync(cancellationToken);
            await ForgetSendsAsync(cancellationToken);
            await LeaveLogsOfOtherAgenciesAsync(cancellationToken);

            CheckOtherLines();
            CheckOnlyJournaledRecords();
            await ReadCasesOpenedSinceAsync(cancellationToken);
            await SetApartRowsOfOthersAsync(cancellationToken);
            await CheckOwnersAsync(cancellationToken);
            await CheckStopsAsync(cancellationToken);
            await CheckEvidenceCustodyAsync(cancellationToken);
            await CheckEvidenceHoldsAsync(cancellationToken);
            var returned = await ForgetRecipientsAsync(cancellationToken);
            await CheckNamesAsync(cancellationToken);
            var emptied = await EmptyPointersAsync(cancellationToken);
            emptied.AddRange(returned);
            var neighbours = await NeighboursAsync(emptied, cancellationToken);
            await ReadTextsAsync(neighbours, cancellationToken);
            await TakeCopiesOfTextsAsync(cancellationToken);
            await TakeAffidavitPrintsAsync(cancellationToken);
            await ShowNameFieldsAgainAsync(cancellationToken);
            // The narratives of a cleared report with them: an event of theirs that was not delivered yet goes below.
            _survivors = await WithCasesAsync(SurvivorsOf(neighbours.Concat(_changedByText.Select(c => (c.Key.Table, c.Key.Id, c.Value)))
                .Concat(_rowsCleared.Where(r => r.Value.Table == "Narratives").Select(r => (r.Value.Table, r.Key, r.Value.Line)))
                .Concat(NamesOfIdentities()).Concat(_namesOfPastValues.Select(n => ("Names", n.Key, n.Value))).ToList()), cancellationToken);
            _survivors = _survivors with { NamesThatLostADetail = await NamesThatLostADetailAsync(cancellationToken) };
            await ForgetStartDigestsAsync(cancellationToken);
            await CourtOrderGather.TakeMessagesAsync(_tables, _taken,
                _changedByText.Select(c => (c.Key.Id, Line: c.Value)).Concat(_rowsCleared.Select(r => (Id: r.Key, r.Value.Line)))
                    .GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First().Line), _namesOfPastValues, cancellationToken);
            await CountCopiesOfTextsAsync(cancellationToken);
            _restricted = await RestrictedAsync(db, _tables, _lines, cancellationToken);
            await ListFilesAsync(cancellationToken);
        }
        _planned = true;
        var position = _lines.Select((l, i) => (l.Id, i)).ToDictionary(x => x.Id, x => x.i);
        return new CourtOrderRemovalPlan(_obstacles.Distinct().OrderBy(o => position[o.LineId]).ToList(), _survivors, _texts)
        {
            Filings = _taken.Ids("CaseFilings").Select(id => (id, _taken.LineOf("CaseFilings", id))).ToList(),
            FilingsMoved = [.. _filingsMoved.Keys],
            Pseudonyms = _taken.Ids("VictimPseudonyms").ToHashSet(),
        };
    }

    /// <summary>A table with no rule stops the order (D31): it was added since, and nobody has said what a removal does to it.</summary>
    private void RequireRuleForEveryTable()
    {
        var asked = _lines.Select(l => l.Disposition).Append(CourtOrders.Remove).Distinct().ToList();
        var ruled = CourtOrderStoreCatalog.All.Where(s => asked.TrueForAll(disposition => CourtOrderStoreRules.For(s, disposition) is not null))
            .Select(s => s.Table).ToHashSet(StringComparer.Ordinal);
        var without = db.Model.GetEntityTypes().Select(e => e.GetTableName()).OfType<string>().Distinct()
            .Where(t => !ruled.Contains(t)).Order(StringComparer.Ordinal).ToList();
        if (without.Count > 0)
            throw new InvalidOperationException($"No rule says what removing a record does to {string.Join(", ", without)}. Nothing was deleted.");
    }

    /// <param name="about">Which other records the reason tells of (<see cref="CourtOrderObstacle.About"/>).</param>
    private void Refuse(Guid line, string reason, params (string RecordType, Guid RecordId)[] about) =>
        _obstacles.Add(new CourtOrderObstacle(line, reason) { About = about });

    /// <summary>
    /// Holds each record against other writers until the end, and checks that it is there and the agency's own. A name record is
    /// the jurisdiction's, and is held to nobody else's needing it (<see cref="CheckNamesAsync"/>).
    /// </summary>
    private async Task<bool> HoldRecordsAsync(CancellationToken cancellationToken)
    {
        foreach (var group in _lines.GroupBy(l => TableOf(l.RecordType)).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var table = _tables[group.Key];
            var owners = (await _tables.SelectAsync(table, "Id", group.Select(l => l.RecordId).ToList(), ["JurisdictionId", "AgencyId"],
                    cancellationToken, forUpdate: !order.OnlyLook))
                .ToDictionary(r => CourtOrderTables.ToGuid(r[0]), r => (Jurisdiction: CourtOrderTables.ToGuid(r[1]), Agency: CourtOrderTables.ToGuid(r[2])));
            _notThere.UnionWith(group.Where(l => !owners.ContainsKey(l.RecordId)).Select(l => l.Id));
            foreach (var line in group)
                if (!owners.TryGetValue(line.RecordId, out var owner)
                        ? !order.Again // removed again, a record can be gone and something of it be back
                        : owner.Jurisdiction != order.JurisdictionId || (group.Key != "Names" && owner.Agency != order.AgencyId))
                    Refuse(line.Id, order.Again
                        ? "Its record is another agency's."
                        : "Its record is no longer there to remove. Take the line off the scope.");
        }
        return _obstacles.Count == 0;
    }

    private async Task FindIncidentsAsync(CancellationToken cancellationToken)
    {
        // One that names somebody else now is on its incidents still, whose reports to the state say who it was of.
        var changed = OfAnother().ToDictionary(i => i.Record, i => i.Line.Id);
        Guid LineOfOne(string table, Guid id) => changed.TryGetValue(id, out var line) ? line : _taken.LineOf(table, id);

        void Add(Guid incident, Guid line)
        {
            if (_taken.Has("Incidents", incident))
                return;
            if (!_incidents.TryGetValue(incident, out var lines))
                _incidents[incident] = lines = [];
            lines.Add(line);
        }

        var arrests = _taken.Ids("Arrests").Union(OfAnother("Arrests").Select(i => i.Record)).ToList();
        var citations = _taken.Ids("Citations").Union(OfAnother("Citations").Select(i => i.Record)).ToList();
        foreach (var l in await db.IncidentArrestLinks.IgnoreQueryFilters().AsNoTracking().Where(l => arrests.Contains(l.ArrestId))
                     .Select(l => new { l.IncidentId, l.ArrestId }).ToListAsync(cancellationToken))
            Add(l.IncidentId, LineOfOne("Arrests", l.ArrestId));
        foreach (var a in await db.Arrests.IgnoreQueryFilters().AsNoTracking().Where(a => arrests.Contains(a.Id) && a.PrimaryIncidentId != null)
                     .Select(a => new { a.Id, a.PrimaryIncidentId }).ToListAsync(cancellationToken))
            Add(a.PrimaryIncidentId!.Value, LineOfOne("Arrests", a.Id));
        foreach (var l in await db.IncidentCitationLinks.IgnoreQueryFilters().AsNoTracking().Where(l => citations.Contains(l.CitationId))
                     .Select(l => new { l.IncidentId, l.CitationId }).ToListAsync(cancellationToken))
            Add(l.IncidentId, LineOfOne("Citations", l.CitationId));
    }

    /// <summary>
    /// The person's filings on an incident that stays. One that names the arrest went with it; one that names no arrest is this
    /// person's for this arrest only when nothing else of theirs on the incident could have been what was filed. Any other
    /// filing of the case that left a packet may hold the person, and no code can take them out of it. Both were asked when the
    /// order was carried out, so a removal repeated takes the filings the journal names, and guesses at no other. A filing of a mistaken
    /// identity goes to whoever takes the person's place (<see cref="GiveFilingsAsync"/>).
    /// </summary>
    private async Task TakeFilingsAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        if (order.Again)
        {
            await GiveFilingsAgainAsync(personNames, cancellationToken);
            return;
        }
        await GiveFilingsAsync(await FilingsOfIdentitiesAsync(cancellationToken), cancellationToken);

        // Of a case the person is taken out of, every filing and packet of theirs is dealt with already.
        var takenOut = _lines.Where(l => l.TakesPersonOut && !_identities.ContainsKey(l.RecordId)).Select(l => l.Id).ToHashSet();
        var linesOn = _incidents.Where(i => !takenOut.IsSupersetOf(i.Value)).ToDictionary(i => i.Key, i => i.Value.Except(takenOut).ToList());
        if (linesOn.Count == 0)
            return;
        var incidents = linesOn.Keys.ToList();
        var filings = await db.CaseFilings.IgnoreQueryFilters().AsNoTracking().Where(f => incidents.Contains(f.IncidentId))
            .Select(f => new { f.Id, f.CaseId, f.IncidentId, f.ArrestId, f.DefendantNameId }).ToListAsync(cancellationToken);
        filings.RemoveAll(f => _taken.Has("CaseFilings", f.Id) || _filingsMoved.ContainsKey(f.Id) || _casesCleared.ContainsKey(f.CaseId));
        if (filings.Count == 0)
            return;

        var arrested = await db.IncidentArrestLinks.IgnoreQueryFilters().AsNoTracking().Where(l => incidents.Contains(l.IncidentId))
            .Join(db.Arrests.IgnoreQueryFilters(), l => l.ArrestId, a => a.Id, (l, a) => new { l.IncidentId, Id = a.Id, a.NameId })
            .ToListAsync(cancellationToken);
        var cited = await db.IncidentCitationLinks.IgnoreQueryFilters().AsNoTracking().Where(l => incidents.Contains(l.IncidentId))
            .Join(db.Citations.IgnoreQueryFilters(), l => l.CitationId, c => c.Id, (l, c) => new { l.IncidentId, Id = c.Id, NameId = c.DefendantNameId })
            .ToListAsync(cancellationToken);
        var others = arrested.Where(a => !_taken.Has("Arrests", a.Id)).Concat(cited.Where(c => !_taken.Has("Citations", c.Id)))
            .Where(x => x.NameId is { } named && !(_identities.TryGetValue(x.Id, out var changed) && changed.People.Contains(named)))
            .Select(x => (x.IncidentId, x.NameId!.Value)).ToHashSet();

        var own = new List<(Guid Id, Guid Line, Guid? To)>();
        foreach (var filing in filings.Where(f => f.ArrestId is null))
        {
            var theirs = linesOn[filing.IncidentId].Where(l => personNames[l].Contains(filing.DefendantNameId)).ToList();
            if (theirs.Count == 0)
                continue;
            if (personNames[theirs[0]].Any(n => others.Contains((filing.IncidentId, n))))
                Refuse(theirs[0], "A filing that stays may be the person's for this record or for another of theirs. Say on the filing which one it is for.");
            else if (theirs.Select(SubstituteOn).Distinct().Count() > 1)
                Refuse(theirs[0], "A filing may be for this record or for another on this order, and the person's place on the two does not go to the same person. "
                                  + "Say on the filing which one it is for.");
            else
                own.Add((filing.Id, theirs[0], SubstituteOn(theirs[0])));
        }
        await GiveFilingsAsync(own, cancellationToken);

        var rest = filings.Where(f => !_taken.Has("CaseFilings", f.Id) && !_filingsMoved.ContainsKey(f.Id)).ToDictionary(f => f.Id, f => f.IncidentId);
        var ids = rest.Keys.ToList();
        var sent = await db.CaseFilingPackets.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.FilingId)).Select(p => p.FilingId)
            .Union(db.CaseFilingExports.IgnoreQueryFilters().AsNoTracking().Where(e => ids.Contains(e.FilingId)).Select(e => e.FilingId))
            .ToListAsync(cancellationToken);
        foreach (var line in sent.SelectMany(f => linesOn[rest[f]]).Distinct())
            Refuse(line, PacketStays);
    }

    private const string PacketStays =
        "Another filing that stays keeps the packet as it was sent, which can name the person. That packet has to be dealt with first.";

    /// <summary>
    /// A packet can hold the narratives, files and booking photos of arrests and citations that its filing does not name (the owner's rulings of 26 December 2026), and that were
    /// taken off the case's report since. It says which record by its id, also of one whose files it only says are left out; and what the filing says
    /// it disclosed leads to a file's. A narrative that was sent stops the order by itself too (<see cref="CourtOrderKeyRule.Stops"/>), unless it stays
    /// with another record.
    /// </summary>
    private async Task RefusePacketsOfRecordsAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return; // as the filings
        foreach (var line in await PacketsOfRecordsAsync(cancellationToken))
            Refuse(line, PacketStays);
    }

    /// <summary>The lines whose arrest or citation, or a file or a photo that goes with it, a packet that stays holds something of (<see cref="RefusePacketsOfRecordsAsync"/>).</summary>
    private async Task<IReadOnlyList<Guid>> PacketsOfRecordsAsync(CancellationToken cancellationToken)
    {
        var files = new[] { AttachmentStore, "Mugshots" }.SelectMany(table => _taken.Ids(table).Select(id => (Id: id, Line: _taken.LineOf(table, id))))
            .ToDictionary(f => f.Id, f => f.Line);
        var records = new[] { "Arrests", "Citations" }.SelectMany(table => _taken.Ids(table).Select(id => (Id: id, Line: _taken.LineOf(table, id)))
            .Concat(OfAnother(table).Select(i => (Id: i.Record, Line: i.Line.Id)))).ToDictionary(r => r.Id, r => r.Line);
        var stored = _tables["CaseFilingPackets"];
        var naming = await _tables.SearchAsync(stored, stored.Column(nameof(CaseFilingPacket.Content)), null, records.Keys, cancellationToken);
        return (await PacketsListingAsync(files, cancellationToken)).Concat(naming.Select(p => (p.Id, Line: records[p.Names])))
            .Where(p => !_taken.Has(stored.Name, p.Id)).Select(p => p.Line).Distinct().ToList();
    }

    /// <summary>
    /// Proposed updates of the person's name records hold what a report said of them and do not say which report, so every one
    /// this agency entered goes: waiting (the spec, "Indices"), and already applied or turned down (the owner, 22 December 2026). Another
    /// agency's stays, being from a report of its own. Of anyone else on a removed report, to take one would be a guess: somebody
    /// decides those that wait.
    /// </summary>
    private async Task TakeProposalsAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        var lineOf = new Dictionary<Guid, Guid>();
        foreach (var line in _lines)
            foreach (var name in personNames[line.Id])
                lineOf.TryAdd(name, line.Id);
        var people = new Dictionary<Guid, Guid>();
        var involvements = _taken.Ids("NameInvolvements");
        foreach (var x in await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking().Where(x => involvements.Contains(x.Id))
                     .Select(x => new { x.NameId, x.Id }).ToListAsync(cancellationToken))
            people.TryAdd(x.NameId, _taken.LineOf("NameInvolvements", x.Id));

        var names = lineOf.Keys.Concat(people.Keys).Distinct().ToList();
        var entered = await db.NameProposedUpdates.IgnoreQueryFilters().AsNoTracking()
            .Where(p => names.Contains(p.NameId) && p.ProposedByAgencyId == order.AgencyId)
            .Select(p => new { p.Id, p.NameId, Pending = p.Status == NameProposedUpdateStatuses.Pending }).ToListAsync(cancellationToken);
        var going = new List<(string, Guid, Guid)>();
        foreach (var p in entered.Where(p => !_taken.Has("NameProposedUpdates", p.Id)))
            if (lineOf.TryGetValue(p.NameId, out var line))
                going.Add(("NameProposedUpdates", p.Id, line));
            else if (p.Pending && order.Again)
                TextsToRead++; // nobody is asked first now, so somebody is told after
            else if (p.Pending)
                Refuse(people[p.NameId], "Somebody on the record has a proposed update waiting, which may be from it. Apply it or turn it down first.");
        await _walk.FollowAsync(_taken, going, null, Follows, cancellationToken); // with what the record's history says came from one (roadmap 1.29)
    }

    /// <summary>A record this one takes with it (an incident's case, a name merged into another) that somebody decided should stay.</summary>
    private void CheckOtherLines()
    {
        var kept = order.Kept
            .Where(r => r.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord or CourtOrders.IncidentRecord
                or CourtOrders.CaseRecord or CourtOrders.NameRecord);
        foreach (var (type, id) in kept)
            if (_taken.Has(TableOf(type), id))
                Refuse(_taken.LineOf(TableOf(type), id), "Removing it would also remove a record that this order keeps or that was set aside from it.");
    }

    /// <summary>
    /// Another agency's people open, pin and change the name records that the agencies share, and each has a list of them (<see cref="CourtOrderStoreRules.ListsOfPeople"/>).
    /// Such a row goes with its record like those of this agency's people, or it would say for good that somebody worked with a record that is gone. So does the mention of
    /// the person beside a message that another agency sent of a record of its own, which they are not on any more. Neither is this agency's to know of, so nothing says that
    /// it went: not the order's counts, which its certificate prints, nor the journal, which has no need of it, since the record leads to it again.
    /// </summary>
    private async Task SetApartRowsOfOthersAsync(CancellationToken cancellationToken)
    {
        foreach (var name in CourtOrderStoreRules.ListsOfPeople)
            SetApart(name, await _tables.SelectAsync(_tables[name], _tables[name].KeyColumns[0], _taken.Ids(name), [_tables[name].Column("AgencyId")], cancellationToken), a => a);

        // The mention has no agency of its own: the line of the ledger that it is beside has. One without its line is nobody else's, and does not stop the order.
        const string people = "InterfaceLedgerPeople";
        var beside = await _tables.SelectAsync(_tables[people], _tables[people].KeyColumns[0], _taken.Ids(people), [_tables[people].Column("EntryId")], cancellationToken);
        var entries = _tables["InterfaceLedgerEntries"];
        var agencyOf = (await _tables.SelectAsync(
                entries, entries.KeyColumns[0], beside.Select(row => CourtOrderTables.ToGuid(row[^1])).ToHashSet(), [entries.Column("AgencyId")], cancellationToken))
            .ToDictionary(row => CourtOrderTables.ToGuid(row[0]), row => CourtOrderTables.ToGuid(row[^1]));
        SetApart(people, beside, entry => agencyOf.GetValueOrDefault(entry, order.AgencyId));

        void SetApart(string name, List<object?[]> rows, Func<Guid, Guid> agency)
        {
            foreach (var row in rows.Where(row => agency(CourtOrderTables.ToGuid(row[^1])) != order.AgencyId))
            {
                var id = CourtOrderTables.ToGuid(row[0]);
                _ofOthers.Add(name, id, _taken.LineOf(name, id));
                _taken.Remove(name, id.ToString("D"));
            }
        }
    }

    /// <summary>
    /// Nothing of another agency goes with this one's order. A name record is the jurisdiction's, so another agency can keep a
    /// file, a photograph or a print of its own with one that no report names. That it entered the record, or that a record of its own closed it once, keeps
    /// nothing (<see cref="CourtOrderStoreRules.SaysWhoseRowItIs"/>). A message about the record is not anybody's: it would only bring back what is gone.
    /// </summary>
    private async Task CheckOwnersAsync(CancellationToken cancellationToken)
    {
        foreach (var name in _taken.Tables.ToList())
        {
            var table = _tables[name];
            var owners = OwnerColumns.Where(c => CourtOrderStoreRules.SaysWhoseRowItIs(name, c)).SelectMany(c => table.Columns(c).Take(1)).ToList();
            if (owners.Count == 0 || CourtOrderStoreCatalog.Find(name) is not { } store
                || CourtOrderStoreRules.For(store, CourtOrders.Remove) == CourtOrderStoreEffect.Searched)
                continue;
            foreach (var by in _taken.In(name).Values.GroupBy(r => r.Id is null ? r.Column : table.KeyColumns[0]))
            {
                var lines = by.GroupBy(r => r.Id ?? r.Of).ToDictionary(g => g.Key, g => g.First().Line);
                foreach (var row in await _tables.SelectAsync(table, by.Key, lines.Keys, [.. owners, by.Key], cancellationToken))
                    if (row.Skip(table.KeyColumns.Count).Take(owners.Count).OfType<object>().Select(CourtOrderTables.ToGuid)
                        .Any(id => id != order.JurisdictionId && id != order.AgencyId))
                        Refuse(lines[CourtOrderTables.ToGuid(row[^1])], RefersStill);
            }
        }
    }

    /// <summary>What says whose a row is: its agency, or whose entry it was on a record the agencies share.</summary>
    private static readonly string[] OwnerColumns = ["JurisdictionId", "AgencyId", "RecordedByAgencyId", "ProposedByAgencyId"];

    private const string RefersStill = "Something that stays still refers to it.";

    private async Task CheckStopsAsync(CancellationToken cancellationToken)
    {
        foreach (var of in _taken.Tables.ToList())
            foreach (var (store, key) in CourtOrderWalk.Naming(of, CourtOrderKeyRule.Stops))
            {
                var table = _tables[store.Table];
                var column = table.Column(key.Column);
                var stops = (await _tables.SelectAsync(table, column, _taken.Ids(of), [column], cancellationToken))
                    .Where(row => !_taken.Has(store.Table, CourtOrderTables.KeyOf(table, row))).ToList();
                if (stops.Count == 0)
                    continue;
                var left = await LeftAmongAsync(
                    store.Table, table.HasOwnId ? stops.Select(row => CourtOrderTables.ToGuid(row[0])).ToList() : [],
                    _taken.LineOf(of, CourtOrderTables.ToGuid(stops[0][^1])), cancellationToken);
                foreach (var row in stops.Where(row => !(table.HasOwnId && left.Contains(CourtOrderTables.ToGuid(row[0])))))
                    Refuse(_taken.LineOf(of, CourtOrderTables.ToGuid(row[^1])), StopReason(store.Table));
            }
        await ReadLeftAsync(cancellationToken);
    }

    private static string StopReason(string table) => table switch
    {
        "CaseFilingDisclosedItems" => "Something of it was disclosed under a filing that stays.",
        _ => "Another part of the system still names it, and cannot be cleared yet.",
    };

    /// <summary>A name record goes only as its own line, and only when nothing of any agency refers to it (the spec, "Indices").</summary>
    private async Task CheckNamesAsync(CancellationToken cancellationToken)
    {
        var names = _taken.Ids("Names");
        if (names.Count == 0)
            return;
        foreach (var (store, key) in CourtOrderWalk.Naming("Names", CourtOrderKeyRule.RefersTo))
        {
            var table = _tables[store.Table];
            var column = table.Column(key.Column);
            var emptied = _edits.Where(e => e.Table == store.Table && e.Set.TryGetValue(column, out var value) && (value is null || (value is Guid to && !names.Contains(to))))
                .Select(e => e.Id).ToHashSet();
            foreach (var row in await _tables.SelectAsync(table, column, names, [column], cancellationToken))
                if (!_taken.Has(store.Table, CourtOrderTables.KeyOf(table, row)) && !(table.HasOwnId && emptied.Contains(CourtOrderTables.ToGuid(row[0])))
                    && !(table.HasOwnId && _returnsOpen.Contains((store.Table, CourtOrderTables.ToGuid(row[0])))))
                    Refuse(_taken.LineOf("Names", CourtOrderTables.ToGuid(row[^1])), RefersStill);
        }
        foreach (var n in await db.Names.IgnoreQueryFilters().AsNoTracking().Where(n => names.Contains(n.Id) && n.MergedIntoNameId != null)
                     .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value }).ToListAsync(cancellationToken))
            if (!_taken.Has("Names", n.Into))
                Refuse(_taken.LineOf("Names", n.Id), order.Again
                    ? "It was merged into another record, which stays. Undo the merge first."
                    : "It was merged into another record, which stays. Undo the merge first, or put that record on the order.");
    }

    /// <summary>Empties every pointer at a removed row in a row that stays, and answers those rows.</summary>
    private async Task<List<(string Table, CourtOrderRow Row)>> EmptyPointersAsync(CancellationToken cancellationToken)
    {
        var rows = new List<(string, CourtOrderRow)>();
        foreach (var of in _taken.Tables.ToList())
            foreach (var (store, key) in CourtOrderWalk.Naming(of, CourtOrderKeyRule.Empties))
            {
                var table = _tables[store.Table];
                var column = table.Column(key.Column);
                foreach (var row in await _tables.SelectAsync(table, column, _taken.Ids(of), [column], cancellationToken))
                {
                    var id = CourtOrderTables.ToGuid(row[0]);
                    if (_taken.Has(store.Table, id))
                        continue;
                    var line = _taken.LineOf(of, CourtOrderTables.ToGuid(row[^1]));
                    EmptyPointer(store.Table, key, id, line);
                    rows.Add((store.Table, new CourtOrderRow(line, id, table.KeyColumns[0], id)));
                }
            }
        return rows;
    }

    private void EmptyPointer(string name, CourtOrderStoreKey key, Guid id, Guid line)
    {
        var table = _tables[name];
        var set = table.Emptying(key);
        var columns = set.Keys.ToList();
        if (table.Columns("ContentVersion").Count > 0)
            set[table.Column("ContentVersion")] = Guid.NewGuid();
        // Like the version, neither journaled nor counted: a count of the order would say that the record had been sealed.
        if (IsOfSealed(line))
            foreach (var (column, value) in table.StayingClosed())
                set[column] = value;
        _edits.Add(new CourtOrderEdit(name, id, line, columns, set));
    }

    /// <summary>
    /// The line's record is under a court's seal, or the journal says that it was when the order that is repeated was carried out: the backup can be from before
    /// the seal.
    /// </summary>
    private bool IsOfSealed(Guid line) => _sealed.Contains(line) || order.WereSealed.Contains(LineOf(line).RecordId);

    /// <summary>
    /// The rows that stay and were joined to a removed one: the other side of a link, the owner of a pointer that was emptied,
    /// a narrative another record still links to.
    /// </summary>
    private async Task<List<(string Table, Guid Id, Guid Line)>> NeighboursAsync(
        List<(string Table, CourtOrderRow Row)> emptied, CancellationToken cancellationToken)
    {
        var found = new List<(string Table, Guid Id, Guid Line)>();
        // A row of the old descriptions leads to nobody: what its report gave is in the facts, and those of other reports go only because it can repeat what this one gave.
        foreach (var table in _taken.Tables.Where(t => t != OldDescriptions).ToList())
            if (CourtOrderStoreCatalog.Find(table) is { Class: not (CourtOrderStoreClass.Copy or CourtOrderStoreClass.Log) })
                found.AddRange(await _walk.NamedByAsync(table, _taken.In(table).Values.ToList(), cancellationToken));
        foreach (var group in emptied.GroupBy(e => e.Table))
        {
            found.AddRange(group.Select(e => (e.Table, e.Row.Id!.Value, e.Row.Line)));
            found.AddRange(await _walk.NamedByAsync(group.Key, group.Select(e => e.Row).ToList(), cancellationToken));
        }
        found.AddRange(_keptNarratives.Select(n => ("Narratives", n.Key, n.Value)));
        var ofOthers = await ReportsOfOthersAsync(found, cancellationToken);
        return found.Where(n => !_taken.Has(n.Table, n.Id) && !ofOthers.Contains((n.Table, n.Id))).DistinctBy(n => (n.Table, n.Id)).ToList();
    }

    /// <summary>
    /// The reports of other agencies that a detail of a name record was learned from, which the record itself is not on, or it would stay. They are left to their
    /// agency. Nobody here may open one, so its text would wait for a reader for good, and the review would say how many texts another agency has.
    /// </summary>
    private async Task<HashSet<(string Table, Guid Id)>> ReportsOfOthersAsync(List<(string Table, Guid Id, Guid Line)> found, CancellationToken cancellationToken)
    {
        var ofOthers = new HashSet<(string, Guid)>();
        foreach (var name in new[] { "Incidents", "Arrests", "Citations" })
        {
            var ids = found.Where(n => n.Table == name).Select(n => n.Id).Distinct().ToList();
            ofOthers.UnionWith((await _tables.SelectAsync(_tables[name], "Id", ids, [_tables[name].Column("AgencyId")], cancellationToken))
                .Where(r => CourtOrderTables.ToGuid(r[^1]) != order.AgencyId).Select(r => (name, CourtOrderTables.ToGuid(r[0]))));
        }
        _incidentsOfOthers.UnionWith(ofOthers.Where(r => r.Item1 == "Incidents").Select(r => r.Item2));
        return ofOthers;
    }

    /// <summary>
    /// Empties the digest of the request a report was saved from (roadmap 4.13, entry by type, E22) on every report that stays and
    /// lost something: it was made of everything the report said when it was started, so a guess at who or what is gone could be
    /// held against it, by whoever sends the request again or reads the database. The start key stays. It is a number the page made
    /// up and says nothing, and with it a page that sends its request again is told that the report is saved
    /// (<c>report.already-started</c>), where without it the request would make a second report with the person on it.
    /// A report of another agency that a detail was learned from had the person on it, and can have had them from the start: of it, this alone is touched.
    /// </summary>
    private async Task ForgetStartDigestsAsync(CancellationToken cancellationToken)
    {
        var staying = _survivors.Incidents.Concat(_incidentsOfOthers).ToHashSet();
        foreach (var incident in await db.Incidents.IgnoreQueryFilters().AsNoTracking()
                     .Where(i => staying.Contains(i.Id) && i.StartDigest != null).Select(i => i.Id).ToListAsync(cancellationToken))
            // Like a version that moves: neither journaled nor counted, so the line it is put under says nothing.
            _edits.Add(new CourtOrderEdit("Incidents", incident, _lines[0].Id, [],
                new Dictionary<string, object?>(StringComparer.Ordinal) { [_tables["Incidents"].Column(nameof(Incident.StartDigest))] = null }));
    }

    private CourtOrderSurvivors SurvivorsOf(List<(string Table, Guid Id, Guid Line)> neighbours)
    {
        List<Guid> Of(string table) => neighbours.Where(n => n.Table == table).Select(n => n.Id).Distinct().ToList();
        return new CourtOrderSurvivors(
            Of("Incidents").Union(_incidents.Keys).Union(_reported).ToList(), Of("Arrests"), Of("Citations"), Of("Cases"), Of("Names"), Of("Vehicles"),
            Of("FieldContacts"), Of("Narratives"))
        {
            NameInvolvements = _moves.Where(m => m.Key.Table == "NameInvolvements" && _taken.Has(m.Key.Table, m.Key.Id)).Select(m => m.Value.Id).ToList(),
            HasAnotherArrestee = OfAnother().Any(),
        };
    }

    /// <summary>The wrongly named person's name records, and those of whoever takes their place: what each index shows of them is made again.</summary>
    private IEnumerable<(string Table, Guid Id, Guid Line)> NamesOfIdentities() =>
        _lines.Where(l => l.Identity is not null).SelectMany(l =>
            (_identities.TryGetValue(l.RecordId, out var identity) ? identity.People
                : _reportsCleared.TryGetValue(l.RecordId, out var report) ? report.People
                : _casesCleared.TryGetValue(l.RecordId, out var of) ? of.People : new HashSet<Guid>())
            .Concat(_moves.Values.Where(m => m.Line == l.Id).Select(m => m.To)).Concat(SubstituteOn(l.Id) is { } to ? [to] : [])
            .Select(name => ("Names", name, l.Id))).Where(n => !_taken.Has("Names", n.Item2));

    /// <summary>
    /// The names that stay and had one of the removed details that the duplicate scan matches on, and those that had it before a merge moved
    /// it, or after one that was undone; and those that show something else of what it matches on.
    /// </summary>
    private async Task<IReadOnlyCollection<Guid>> NamesThatLostADetailAsync(CancellationToken cancellationToken)
    {
        var names = _namesMatchedOtherwise.ToHashSet();
        var details = new List<Guid>();
        foreach (var table in new[] { "NameAliases", "NameAdditionalDatesOfBirth", "NameIdentifiers", "NameAddresses" })
        {
            var ids = _taken.Ids(table);
            details.AddRange(ids);
            foreach (var row in await _tables.SelectAsync(_tables[table], "Id", ids, ["NameId"], cancellationToken))
                names.Add(CourtOrderTables.ToGuid(row[^1]));
        }
        if (details.Count > 0)
            foreach (var merge in await db.NameMerges.IgnoreQueryFilters().AsNoTracking()
                         .Where(m => m.Entries.Any(e => e.ItemId != null && details.Contains(e.ItemId.Value)))
                         .Select(m => new { m.SurvivorNameId, m.RetiredNameId }).ToListAsync(cancellationToken))
                names.UnionWith([merge.SurvivorNameId, merge.RetiredNameId]);
        names.RemoveWhere(id => _taken.Has("Names", id));
        return names;
    }

    /// <summary>The cases of a surviving incident with it: a case's read model says the start of the incident's description.</summary>
    private async Task<CourtOrderSurvivors> WithCasesAsync(CourtOrderSurvivors survivors, CancellationToken cancellationToken)
    {
        var cases = await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => survivors.Incidents.Contains(c.IncidentId)).Select(c => c.Id).ToListAsync(cancellationToken);
        return survivors with { Cases = survivors.Cases.Union(cases.Where(id => !_taken.Has("Cases", id))).ToList() };
    }

    /// <summary>Those of <paramref name="lines"/> whose record not everyone who reads its kind could open: restricted, deleted, or a name that is only a juvenile's.</summary>
    internal static async Task<HashSet<Guid>> RestrictedAsync(
        AppDbContext db, CourtOrderTables tables, IReadOnlyCollection<CourtOrderSubjectLine> lines, CancellationToken cancellationToken)
    {
        var cases = lines.Where(l => l.RecordType == CourtOrders.CaseRecord).Select(l => l.RecordId).ToList();
        var incidentOf = await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => cases.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        var records = lines.Select(l => l.RecordId).Concat(incidentOf.Values).Distinct().ToList();
        var restricted = (await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking()
                // A name's own mark closes it only where it has a row below (1.3, D15).
                .Where(r => records.Contains(r.RecordId) && r.RecordType != CourtOrders.NameRecord
                    && (r.Restrictions & ~(int)RecordRestrictions.HeldForCourtOrder) != 0).Select(r => r.RecordId).ToListAsync(cancellationToken))
            .Concat(await db.Set<JuvenileOnlyNameRecord>().IgnoreQueryFilters().AsNoTracking()
                .Where(r => records.Contains(r.NameId)).Select(r => r.NameId).ToListAsync(cancellationToken))
            .ToHashSet();
        foreach (var group in lines.GroupBy(l => CourtOrderMarking.TableOf(l.RecordType)).Where(g => tables[g.Key].Columns("IsDeleted").Count > 0))
            foreach (var row in await tables.SelectAsync(tables[group.Key], "Id", group.Select(l => l.RecordId).ToList(), ["IsDeleted"], cancellationToken))
                if (Convert.ToBoolean(row[^1], System.Globalization.CultureInfo.InvariantCulture))
                    restricted.Add(CourtOrderTables.ToGuid(row[0]));
        return lines.Where(l => restricted.Contains(l.RecordId)
                                || (incidentOf.TryGetValue(l.RecordId, out var incident) && restricted.Contains(incident)))
            .Select(l => l.Id).ToHashSet();
    }

    /// <summary>Those of <paramref name="lines"/> whose record is under a court's seal, or, for a case, whose report is: a custodian's of records to read (D18).</summary>
    internal static async Task<HashSet<Guid>> SealedAsync(AppDbContext db, IReadOnlyCollection<CourtOrderSubjectLine> lines, CancellationToken cancellationToken)
    {
        var cases = lines.Where(l => l.RecordType == CourtOrders.CaseRecord).Select(l => l.RecordId).ToList();
        var incidentOf = await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => cases.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        var records = lines.Select(l => l.RecordId).Concat(incidentOf.Values).Distinct().ToList();
        var sealedOnes = await db.Set<RestrictedRecord>().IgnoreQueryFilters().AsNoTracking()
            .Where(r => records.Contains(r.RecordId) && (r.Restrictions & (int)RecordRestrictions.Sealed) != 0 && r.RecordType != CourtOrders.NameRecord)
            .Select(r => r.RecordId).ToHashSetAsync(cancellationToken);
        return lines.Where(l => sealedOnes.Contains(l.RecordId) || (incidentOf.TryGetValue(l.RecordId, out var incident) && sealedOnes.Contains(incident)))
            .Select(l => l.Id).ToHashSet();
    }

    private void NotCleared(string table, Guid line, int count) =>
        _notCleared[(line, table)] = _notCleared.GetValueOrDefault((line, table)) + count;

    private async Task ListFilesAsync(CancellationToken cancellationToken)
    {
        foreach (var (line, store, key) in await CourtOrderGather.FilesAsync(_tables, _taken, cancellationToken))
        {
            if (!_filesOf.TryGetValue(line, out var files))
                _filesOf[line] = files = [];
            files.Add(new CourtOrderJournalFile(store, key));
            _files.Add(new CourtOrderPendingFile(order.OrderId, store, key, DateTime.UtcNow));
        }
    }

    public async Task<CourtOrderRemovalResult> DeleteAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await DeletePlannedAsync(cancellationToken);
        }
        catch (Exception exception) when (IsRace(exception))
        {
            throw CaughtUp(exception);
        }
    }

    private async Task<CourtOrderRemovalResult> DeletePlannedAsync(CancellationToken cancellationToken)
    {
        if (!_planned || order.OnlyLook || _obstacles.Count > 0 || _texts?.Exists(t => !t.Reviewed) == true || _deleted)
            throw new InvalidOperationException("Only a plan with nothing in its way is carried out, and once.");
        _deleted = true;
        _numbers = await NumbersAsync(cancellationToken);
        _closings = await JuvenileOnlyNames.ClosingsAsync(db,
            [
                .. _survivors.Incidents.Concat(_taken.Ids("Incidents")).Select(id => (RestrictableRecordTypes.Incident, id)),
                .. _survivors.Arrests.Concat(_taken.Ids("Arrests")).Select(id => (RestrictableRecordTypes.Arrest, id)),
                .. _survivors.Citations.Concat(_taken.Ids("Citations")).Select(id => (RestrictableRecordTypes.Citation, id)),
            ], order.WereSealed, cancellationToken);

        // The database lets a typed word of a chain of custody change only in a transaction that says it carries out an order, and only to a text
        // with a redaction's mark (roadmap 1.11, D6; 1.20 PR 4d-2): said for the edits alone.
        if (WritesEvidence)
            await _tables.SayRemovalAsync(order.OrderId, cancellationToken);
        // The pointers first: some are foreign keys, which would hold the row they name.
        foreach (var edit in _edits)
            try
            {
                if (await _tables.UpdateAsync(_tables[edit.Table], edit.Id, edit.Set, cancellationToken) != 1)
                    throw Moved();
            }
            catch (DbException ex) when (edit.IsRedaction && AppDbContext.IsUniqueViolation(ex))
            {
                throw new DomainException(CourtOrderTexts.InvalidCode,
                    "The order was not carried out, and nothing was deleted. What was marked leaves two texts the same that have to differ, such as the ids "
                    + "of two pieces of digital evidence on one report. Read them again, and leave something of each.");
            }
        if (WritesEvidence)
            await _tables.SayRemovalAsync(null, cancellationToken);
        await WriteKeptOtherwiseAsync(cancellationToken);
        var moved = await ReadMovedAsync(cancellationToken);
        // The database lets a row of evidence go only in a transaction that says it carries out an order, and only once its report is gone
        // (roadmap 1.11, D6 and D28): said for the deletes alone, and taken back before anything else is written.
        if (TakesEvidence)
            await _tables.SayRemovalAsync(order.OrderId, cancellationToken);
        foreach (var table in _tables.InDeleteOrder(_taken.Tables))
        {
            var rows = _taken.In(table.Name).Values;
            if (table.HasOwnId)
            {
                var deleted = await _tables.DeleteAsync(table, table.KeyColumns[0], _taken.Ids(table.Name), cancellationToken);
                RowsDeleted += deleted;
                if (deleted != rows.Count() && !order.Again) // the journal also names rows that did not come back
                    throw Moved();
                continue;
            }
            foreach (var by in rows.GroupBy(r => r.Column))
                RowsDeleted += await _tables.DeleteAsync(table, by.Key, by.Select(r => r.Of).Distinct().ToList(), cancellationToken);
        }
        if (TakesEvidence)
            await _tables.SayRemovalAsync(null, cancellationToken);
        // One that its owner took off their list meanwhile is gone as it should be, and one that came is found before the commit.
        foreach (var name in _ofOthers.Tables)
            await _tables.DeleteAsync(_tables[name], _tables[name].KeyColumns[0], _ofOthers.Ids(name), cancellationToken);
        await WriteMovedAsync(moved, cancellationToken);
        await ForgetReviewsAsync(cancellationToken);
        var emptied = await EmptyAuditAsync(cancellationToken);

        var names = _lines.Where(l => l.RecordType == CourtOrders.NameRecord).Select(l => l.Id).ToHashSet();
        var counts = _taken.Tables.SelectMany(t => _taken.In(t).Values.Select(r => (r.Line, Table: t)))
            .Where(r => !(names.Contains(r.Line) && CourtOrderStoreRules.SaysForWhomANameIsClosed(r.Table)) && !CourtOrderStoreRules.SaysThereIsAnotherOrder(r.Table))
            .Concat(_edits.Where(e => e.Columns.Count > 0 && e.Table != "CourtOrderCopiesLeft").DistinctBy(e => (e.Table, e.Id)).Select(e => (e.Line, e.Table)))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => (Found: g.Count(), Cleared: g.Count()));
        foreach (var (at, found) in _notCleared)
            counts[at] = counts.TryGetValue(at, out var c) ? (c.Found + found, c.Cleared) : (found, 0);
        foreach (var of in emptied)
            foreach (var (store, count) in new[] { (CourtOrderTrail.Entries, of.Entries), (CourtOrderTrail.Listed, of.Subjects) })
                if (count > 0)
                    counts[(of.Key, store)] = (count, count);

        _entries = _lines.ToDictionary(l => l.Id, l => new CourtOrderLineRemoval(l.Journaled?.EntryId ?? Guid.NewGuid(), _restricted.Contains(l.Id), _sealed.Contains(l.Id)));
        _journaled = _lines.ToDictionary(l => l.Id, JournalOf);
        // Before anything is gone for good: what the check after a restore could not read, it could not remove again (D29).
        if (!order.Again && _lines.Any(l => !CourtOrderJournalForm.IsKnown(l.Disposition, _journaled[l.Id], _tables)))
            throw new InvalidOperationException("The journal could not say what this order takes in a form that can be read back. Nothing was deleted.");
        return new CourtOrderRemovalResult(
            counts.OrderBy(c => c.Key.Table, StringComparer.Ordinal)
                .Select(c => new CourtOrderStoreCount(order.OrderId, c.Key.Line, c.Key.Table, c.Value.Found, c.Value.Cleared)).ToList(),
            _files, _entries,
            SubjectTables.SelectMany(table => _taken.In(table).Values.Where(r => r.Id is not null)
                .Select(r => new CourtOrderGoneRecord(TypeOf(table), r.Id!.Value, _restricted.Contains(r.Line) || _notThere.Contains(r.Line), _sealed.Contains(r.Line)))).ToList());
    }

    private CourtOrderJournalContent JournalOf(CourtOrderSubjectLine line) => new(
        line.RecordType, line.RecordId,
        _taken.Tables.Order(StringComparer.Ordinal)
            .Select(t => (Table: t, Ids: (IReadOnlyList<string>)_taken.In(t).Values.Where(r => r.Line == line.Id)
                .Select(r => r.Id is { } id ? id.ToString("D") : $"{r.Column}={r.Of:D}").Distinct().Order(StringComparer.Ordinal).ToList()))
            .Where(x => x.Ids.Count > 0).ToDictionary(x => x.Table, x => x.Ids),
        _edits.Where(e => e.Line == line.Id && !e.IsRedaction).SelectMany(e => e.Columns.Select(c => (e.Table, Column: c, e.Id))).GroupBy(e => (e.Table, e.Column))
            .Select(g => new CourtOrderJournalEmptied(g.Key.Table, g.Key.Column, g.Select(e => e.Id.ToString("D")).Distinct().Order(StringComparer.Ordinal).ToList()))
            .ToList(),
        _filesOf.GetValueOrDefault(line.Id) ?? [],
        _textsJournaled.Where(t => t.Line == line.Id).Select(t => t.Text).OrderBy(t => (t.Table, t.Column, t.Id)).ToList() is { Count: > 0 } texts ? texts : null,
        line.Identity is { Basis: { } basis } identity
            ? new CourtOrderJournalIdentity(basis, identity.SubstituteNameId, _moves.Where(m => m.Value.Line == line.Id && _taken.Has(m.Key.Table, m.Key.Id))
                .GroupBy(m => m.Key.Table).OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(m => m.Key.Id.ToString("D")).Order(StringComparer.Ordinal).ToList()))
            : null);

    /// <summary>Asks again every way the walk came: anything it finds now was written while the order was carried out.</summary>
    private async Task CheckNothingLeftAsync(CancellationToken cancellationToken)
    {
        foreach (var of in _taken.Tables.ToList())
        {
            var ids = _taken.Ids(of);
            if (ids.Count == 0)
                continue;
            if ((await _tables.SelectAsync(_tables[of], _tables[of].KeyColumns[0], ids, [], cancellationToken)).Count > 0)
                throw Moved();
            foreach (var (store, key) in CourtOrderWalk.Naming(of, Enum.GetValues<CourtOrderKeyRule>()))
            {
                var table = _tables[store.Table];
                // What was left to another agency after a restore still names it, and stays (CourtOrderRemoval.Again).
                if ((await _tables.SelectAsync(table, table.Column(key.Column), ids, [], cancellationToken))
                    .Exists(row => !_left.Has(store.Table, CourtOrderTables.KeyOf(table, row))))
                    throw Moved();
            }
        }
        var reported = _taken.Ids("Arrests").Count + _taken.Ids("Citations").Count + _taken.Ids("Incidents").Count + _reportsCleared.Count > 0 || OfAnother().Any();
        if ((reported && await CourtOrderGather.PreparingAsync(db, order.AgencyId, cancellationToken))
            || await CourtOrderGather.NamedInContentAsync(db, _tables, _taken, order.AgencyId, cancellationToken)
            || await IsPersonThereAsync(cancellationToken)
            || await WasSomethingSaidAsync(cancellationToken)
            || (!order.Again && (await PacketsOfRecordsAsync(cancellationToken)).Count > 0)
            || (await HeldReportsAsync(await OtherReportsAsync(cancellationToken), cancellationToken)).Count > 0)
            throw Moved();
    }

    /// <summary>
    /// The database would not go on because of what somebody else wrote at the same moment: two transactions waited for each other, or a row that this one
    /// deletes got another that names it after the look. (On SQLite, with its one writer at a time, only the first can be; the second would be a key that the
    /// catalog lacks, which the tests are to see.) A refusal of the product's own triggers has the code of a foreign key that restricts and names no
    /// constraint: it would come every time, so it is an error and nothing to try again.
    /// </summary>
    private static bool IsRace(Exception exception) => AppDbContextAuditWriter.IsBusy(exception)
        || exception is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.ForeignKeyViolation }
            or Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.RestrictViolation, ConstraintName.Length: > 0 };

    /// <summary>With the database's own words in the log: a key that the catalog lacks would say the same to whoever carries the order out, each time.</summary>
    private DomainException CaughtUp(Exception exception)
    {
        logger.LogWarning(exception, "Court order {OrderId} was not carried out: the database stopped it because of what was written at the same moment.", order.OrderId);
        return Moved();
    }

    private static DomainException Moved() => new("court-order.busy",
        "Someone changed a record on this order at the same moment. Nothing was deleted. Try again.");

    public void NoteEndings(IReadOnlyCollection<CourtOrder> orders)
    {
        if (!_deleted || order.Again)
            throw new InvalidOperationException("Nothing was carried out.");
        // Each was verified before, or closed now with its last record: the register says who did, and when.
        _endings = orders.Where(CourtOrderReductionNote.IsNeededFor)
            .SelectMany(o => CourtOrderReductionNote.Of(o, o.ClosedByUserId, o.ClosedAtUtc ?? DateTime.UtcNow)).ToList();
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (!_deleted || order.Again)
            throw new InvalidOperationException("Nothing was carried out.");
        // Not all of a removed record's traces are rows: whether a name is only a juvenile subject rests on every record it is on.
        // The change rows of these stamps count them and name none: beside the order's own row they would say what it reached (D21).
        await StampRestrictionsAsync(cancellationToken);
        await CheckNothingLeftAsync(cancellationToken);
        await CheckTextsStandAsync(cancellationToken);
        // The records the order keeps closed were sealed in this transaction: the journal says so in the same write (D31), or nothing happens.
        if (_closed is not null && _closed.Entries.Count == 0)
            throw new InvalidOperationException("The records the order keeps closed were not sealed. Nothing was carried out.");
        await CourtOrderIntents.WriteAsync(scopes, journal, logger, order.OrderId,
            (epoch, now) => _lines.Select(l => new CourtOrderJournalEntry(
                    _entries[l.Id].JournalEntryId, order.JurisdictionId, order.AgencyId, order.OrderId, l.Id, l.Disposition, epoch, _journaled[l.Id], now))
                .Concat((_closed?.Entries ?? []).Select(e => new CourtOrderJournalEntry(
                    e.Id, order.JurisdictionId, order.AgencyId, order.OrderId, e.LineId, e.Disposition, epoch, e.Content, now)))
                .Concat(_endings.Select(e => e.Entry(epoch, now))),
            "nothing was deleted", cancellationToken);
        // From here the caller's token no longer stops it: the intents are written, and the commit completes them.
        await transaction.CommitAsync(CancellationToken.None);
        AuditScope.Current?.MarkChangeRowsWritten(); // the order's own change row, now that it is there to stay
        afterCommit.Knows(order.OrderId, _numbers, _peopleTakenOut, DateTime.UtcNow);
        await afterCommit.TryRunAsync(order.OrderId, CancellationToken.None);
        foreach (var ended in _endings.Select(e => e.OrderId).Distinct())
            await afterCommit.TryRunAsync(ended, CancellationToken.None);
    }

    private async Task StampRestrictionsAsync(CancellationToken cancellationToken)
    {
        var touched = new RecordRestrictionStamper.Touched();
        foreach (var id in _survivors.Incidents)
            touched.Add(RestrictableRecordTypes.Incident, id, contributed: false);
        foreach (var id in _survivors.Arrests)
            touched.Add(RestrictableRecordTypes.Arrest, id, contributed: false);
        foreach (var id in _survivors.Citations)
            touched.Add(RestrictableRecordTypes.Citation, id, contributed: false);
        touched.NameIds.UnionWith(_survivors.Names);
        touched.Names.UnionWith(_namesOfAnotherAge);
        // A name that a record closed which is gone, or which it is not on any more, stays closed by itself: destroying what a court had sealed, or a child's arrest,
        // would otherwise show everybody whom it was of (PR 7b-4; as for a field contact, roadmap 1.17 D20). A live record that does not close the name opens it.
        foreach (var closing in await JuvenileOnlyNames.EndedAsync(db, _closings, cancellationToken))
            foreach (var name in closing.Keep.Where(id => !_taken.Has("Names", id)))
            {
                touched.NameIds.Add(name);
                touched.ClosedByDisposed[name] = (closing.JurisdictionId, closing.AgencyId,
                    closing.Restrictions | (touched.ClosedByDisposed.TryGetValue(name, out var also) ? also.Restrictions : RecordRestrictions.None));
            }
        if (touched.Any)
            await RecordRestrictionStamper.ApplyAsync(db, touched, userId: null, actor: null, db.SaveStampsAsync, cancellationToken, countOnly: true);
    }

    public async ValueTask DisposeAsync() => await transaction.DisposeAsync();
}
