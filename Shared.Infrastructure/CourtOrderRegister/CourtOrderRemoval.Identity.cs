using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.History;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// Taking a wrongly named person off an arrest or a citation that stays (roadmap 1.20 PR 8b, D17), and putting whoever was really arrested or
/// cited in their place, where somebody knows who that is. A report or a case of such an order is a line of its own, and is cleared as one a
/// person is taken out of is (D14); what differs there is only that their entries can go to somebody.
/// </summary>
/// <remarks>
/// A row that goes to somebody else is deleted, and written again under them with an id of its own: no entry of the trail, no event that was not
/// delivered and no copy says that the one was the other.
/// </remarks>
internal sealed partial class CourtOrderRemoval
{
    /// <param name="People">Every name record that is the wrongly named person.</param>
    /// <param name="WasSubject">They are who was arrested or cited by the record, and not only somebody else on it: what it says of its arrestee was said of them.</param>
    /// <param name="Linked">Whose name record the arrest or the citation points at now.</param>
    /// <param name="PhotographsGo">The photographs of the arrest are of them: the police had the wrong person (55A.006(1)).</param>
    private sealed record MistakenIdentity(
        CourtOrderSubjectLine Line, string Table, IReadOnlySet<Guid> People, bool WasSubject, Guid? Linked, bool PhotographsGo)
    {
        public Guid Record => Line.RecordId;
        public string LinkColumn => Table == "Arrests" ? nameof(Arrest.NameId) : nameof(Citation.DefendantNameId);
        public string SnapshotTable => Table == "Arrests" ? "ArrestNameSnapshots" : "CitationNameSnapshots";
        public string SnapshotColumn => Table == "Arrests" ? nameof(ArrestNameSnapshot.ArrestId) : nameof(CitationNameSnapshot.CitationId);
    }

    /// <summary>A row that goes to whoever takes the person's place.</summary>
    private sealed record Move(Guid Line, Guid To)
    {
        /// <summary>The row's id under them.</summary>
        public Guid Id { get; } = Guid.NewGuid();

        /// <summary>What is written otherwise than it was, beside what every row of its table loses.</summary>
        public Dictionary<string, object?> Set { get; } = new(StringComparer.Ordinal);

        /// <summary>Of a victim's entry: the numbers of the offenders the order takes off the report, whom a relationship no longer names.</summary>
        public HashSet<int> OffendersGone { get; } = [];
    }

    /// <summary>The arrests and the citations that stay without the person they named, by id.</summary>
    private readonly Dictionary<Guid, MistakenIdentity> _identities = [];

    /// <summary>For each line, whoever takes the person's place: only somebody whose name record stands.</summary>
    private readonly Dictionary<Guid, Guid> _substitutes = [];

    private readonly Dictionary<(string Table, Guid Id), Move> _moves = [];

    /// <summary>The filings whose defendant is somebody else now, each with its line.</summary>
    private readonly Dictionary<Guid, Guid> _filingsMoved = [];

    /// <summary>Every detail learned from the records when it was asked what was decided of each: one that is there later was decided by nobody.</summary>
    private readonly HashSet<Guid> _detailsAsked = [];

    /// <summary>The records that make their own copy of whoever they are of now.</summary>
    private readonly List<(MistakenIdentity Of, Guid NameId)> _copied = [];

    private static readonly string[] ReportedOfArrestee =
    [
        nameof(Arrest.NibrsAge), nameof(Arrest.NibrsSex), nameof(Arrest.NibrsRace), nameof(Arrest.NibrsEthnicity), nameof(Arrest.NibrsResidentStatus),
        nameof(Arrest.NibrsJuvenileDisposition),
    ];

    private static string OwnerTypeOf(string table) => table switch
    {
        "Arrests" => InvolvementOwnerTypes.Arrest,
        "Citations" => InvolvementOwnerTypes.Citation,
        _ => InvolvementOwnerTypes.Incident,
    };

    private Guid? SubstituteOn(Guid line) => _substitutes.TryGetValue(line, out var name) ? name : null;

    /// <summary>The arrests, or the citations, whose arrestee this order changes.</summary>
    private IEnumerable<MistakenIdentity> OfAnother(string? table = null) => _identities.Values.Where(i => i.WasSubject && (table is null || i.Table == table));

    /// <summary>
    /// Holds the name records of whoever takes a place, and asks again what was asked when the scope was confirmed: any of it can have changed.
    /// The details somebody decided to take off a name record go, those that are the other person's to them; again, those the journal says did.
    /// </summary>
    private async Task AskIdentitiesAsync(CancellationToken cancellationToken)
    {
        var lines = _lines.Where(l => l.Identity is not null).ToList();
        if (lines.Count == 0)
            return;
        var given = lines.Where(l => l.Identity!.SubstituteNameId is not null).ToDictionary(l => l.Id, l => l.Identity!.SubstituteNameId!.Value);
        var standing = await StandingAsync(given.Values.ToHashSet(), hold: !order.OnlyLook, cancellationToken);
        foreach (var (line, name) in given)
            if (standing.Contains(name))
                _substitutes[line] = name;
            else if (order.Again && LineOf(line).AreRowsBack)
                TextsToRead++; // the place is left empty, and somebody is told
        // Again, the details that went to them the first time do: the journal has the rows go, and says of which.
        foreach (var line in lines.Where(_ => order.Again))
            foreach (var (table, id) in line.Identity!.Moved.Where(m => CourtOrderStoreCatalog.Find(m.Table)!.Class == CourtOrderStoreClass.SourcedDetail))
                if (SubstituteOn(line.Id) is { } to)
                    _moves.TryAdd((table, id), new Move(line.Id, to));
        if (order.Asked is not { } asked)
            return;

        // Held before they are read: what somebody decided is of the detail as it was then, and it is moved or deleted as it is.
        _detailsAsked.UnionWith(await DetailsOfIdentitiesAsync(hold: !order.OnlyLook, cancellationToken));
        var answers = await CourtOrderIdentityCarryOut.AskAsync(db, RecordAccess.AllOf(order.AgencyId), asked, cancellationToken);
        var going = new List<(string Table, Guid Id, Guid Line)>();
        foreach (var line in lines.Where(l => answers.ContainsKey(l.Id)))
        {
            foreach (var problem in answers[line.Id].Problems)
                Refuse(line.Id, problem);
            foreach (var detail in answers[line.Id].Details.Where(d => d.Decision != CourtOrders.KeepRow))
            {
                if (detail.Decision == CourtOrders.MoveRow && SubstituteOn(line.Id) is { } to)
                    _moves.TryAdd((detail.Table, detail.RowId), new Move(line.Id, to));
                going.Add((detail.Table, detail.RowId, line.Id));
            }
        }
        await _walk.FollowAsync(_taken, going, null, Follows, cancellationToken); // with what a merge of two name records says of one it moved
    }

    /// <summary>The details whose source is one of the records, on anybody's name record, and what one of the records said of a detail before.</summary>
    private async Task<HashSet<Guid>> DetailsOfIdentitiesAsync(bool hold, CancellationToken cancellationToken)
    {
        var records = _lines.Where(l => l.Identity is not null).Select(l => l.RecordId).ToList();
        var details = new HashSet<Guid>();
        foreach (var table in CourtOrderStoreCatalog.All.Where(s => s.Class == CourtOrderStoreClass.SourcedDetail).Select(s => _tables[s.Table]))
            foreach (var source in SourceColumns.SelectMany(table.Columns))
                details.UnionWith((await _tables.SelectAsync(table, source, records, [], cancellationToken, forUpdate: hold)).Select(row => CourtOrderTables.ToGuid(row[0])));
        return details;
    }

    /// <summary>Those of <paramref name="names"/> that are there, in the order's own index, not deleted and not merged into another.</summary>
    private async Task<HashSet<Guid>> StandingAsync(IReadOnlyCollection<Guid> names, bool hold, CancellationToken cancellationToken) =>
        (await _tables.SelectAsync(_tables["Names"], "Id", names, [nameof(Name.JurisdictionId), nameof(Name.IsDeleted), nameof(Name.MergedIntoNameId)], cancellationToken, forUpdate: hold))
        .Where(row => row[^1] is null && !Convert.ToBoolean(row[^2], System.Globalization.CultureInfo.InvariantCulture) && CourtOrderTables.ToGuid(row[^3]) == order.JurisdictionId)
        .Select(row => CourtOrderTables.ToGuid(row[0])).ToHashSet();

    /// <summary>Whom an arrest or a citation points at, and of whom it keeps a copy; null when it is not there.</summary>
    private async Task<(Guid? Linked, List<(Guid Id, Guid? Source)> Copies)?> NamedOnAsync(string table, Guid record, CancellationToken cancellationToken)
    {
        var isArrest = table == "Arrests";
        var there = isArrest
            ? await db.Arrests.IgnoreQueryFilters().AsNoTracking().Where(a => a.Id == record).Select(a => new { NameId = a.NameId }).FirstOrDefaultAsync(cancellationToken)
            : await db.Citations.IgnoreQueryFilters().AsNoTracking().Where(c => c.Id == record).Select(c => new { NameId = c.DefendantNameId }).FirstOrDefaultAsync(cancellationToken);
        if (there is null)
            return null;
        var copies = isArrest
            ? await db.ArrestNameSnapshots.IgnoreQueryFilters().AsNoTracking().Where(s => s.ArrestId == record).Select(s => new { s.Id, s.SourceNameId }).ToListAsync(cancellationToken)
            : await db.CitationNameSnapshots.IgnoreQueryFilters().AsNoTracking().Where(s => s.CitationId == record).Select(s => new { s.Id, s.SourceNameId }).ToListAsync(cancellationToken);
        return (there.NameId, copies.Select(s => (s.Id, s.SourceNameId)).ToList());
    }

    /// <summary>Settles how the person is on the arrest or the citation. Before any report is looked at: one that is dealt with here is not one that this order leaves.</summary>
    private async Task FindIdentityAsync(CourtOrderSubjectLine line, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        var table = TableOf(line.RecordType);
        if (await NamedOnAsync(table, line.RecordId, cancellationToken) is not { } on)
            return;
        // A record that says of nobody the index knows that they were arrested or cited is of whoever the clerk named (CourtOrderIdentities.IsOnAsync). Again,
        // only where the record is as it was: one that was put right since says so of nobody as well.
        var namesNobody = on.Linked is null && on.Copies.TrueForAll(c => c.Source is null);
        var isTheirs = on.Copies.Exists(c => c.Source is { } source && people.Contains(source)) || (on.Linked is { } linked && people.Contains(linked));
        _identities[line.RecordId] = new MistakenIdentity(line, table, people, isTheirs || (namesNobody && line.AreRowsBack), on.Linked,
            PhotographsGo: table == "Arrests" && line.Identity!.IsClericalError);
    }

    private async Task TakeOffAsync(MistakenIdentity identity, CancellationToken cancellationToken)
    {
        var line = identity.Line.Id;
        await MoveEntriesAsync(line, OwnerTypeOf(identity.Table), identity.Record, identity.People, _ => true, cancellationToken);
        var found = await FindOfIdentityAsync(identity, cancellationToken);
        await TakeFoundAsync(found, line, cancellationToken);
        if (identity.WasSubject)
            await PutInPlaceAsync(identity, cancellationToken);
        MoveVersions((identity.Table, identity.Record), line);
    }

    private async Task TakeFoundAsync(OfPerson found, Guid line, CancellationToken cancellationToken)
    {
        await _walk.FollowAsync(_taken, found.Rows.Select(r => (r.Table, r.Id, line)), null, Follows, cancellationToken);
        foreach (var (table, id, set) in found.Edits.Where(e => !_taken.Has(e.Table, e.Id)))
            Edit(table, id, line, set);
        foreach (var (table, key, id) in found.Pointers.Where(p => !_taken.Has(p.Table, p.Id)))
            EmptyPointer(table, key, id, line);
    }

    /// <summary>
    /// Who the record is of now, its copy of them, and what it tells the state of its arrestee, which is entered again: nothing says that it was not the
    /// wrong person's (D17). The state's number for a person is theirs; the jail's and the event's are not.
    /// </summary>
    private async Task PutInPlaceAsync(MistakenIdentity identity, CancellationToken cancellationToken)
    {
        var (line, to) = (identity.Line.Id, SubstituteOn(identity.Line.Id));
        var (_, copies) = (await NamedOnAsync(identity.Table, identity.Record, cancellationToken))!.Value;
        var isTheirs = identity.Linked is not { } linked || identity.People.Contains(linked);
        if (!isTheirs && to is not null && to != identity.Linked)
        {
            Refuse(line, "The record names somebody else already, who is not the one this line puts in the person's place. Say on the line who that is, or put the record right first.");
            return;
        }
        if (isTheirs && copies.Exists(c => c.Source is { } source && !identity.People.Contains(source) && source != to))
        {
            Refuse(line, "The record keeps a copy of somebody else than the person it names, made before it named them. Bring that copy up to date first.");
            return;
        }
        var now = isTheirs ? to : identity.Linked;
        foreach (var copy in copies)
            _taken.Add(identity.SnapshotTable, copy.Id, line);
        if (now is { } name)
            _copied.Add((identity, name));
        var set = ReportedOfArrestee.ToDictionary(c => c, _ => (object?)null, StringComparer.Ordinal);
        if (isTheirs)
            set[identity.LinkColumn] = now;
        Edit(identity.Table, identity.Record, line, set);
        if (identity.Table == "Arrests")
            foreach (var tracking in await db.ArrestTrackings.IgnoreQueryFilters().AsNoTracking().Where(t => t.ArrestId == identity.Record && t.StateIdNumber != null)
                         .Select(t => t.Id).ToListAsync(cancellationToken))
            {
                Edit("ArrestTrackings", tracking, line, new Dictionary<string, object?> { [nameof(ArrestTracking.StateIdNumber)] = null });
                _edits.Add(new CourtOrderEdit("ArrestTrackings", tracking, line, [],
                    new Dictionary<string, object?> { [_tables["ArrestTrackings"].Column(nameof(ArrestTracking.NumbersVersion))] = Guid.NewGuid() }));
            }
    }

    /// <summary>
    /// Which of the person's entries on a record go to whoever takes their place: those that hold now, and only into a role that the other does not
    /// have there already. The rest go, as when nobody takes it.
    /// </summary>
    /// <param name="goes">Of the entries that hold, those the line takes off the record.</param>
    private async Task MoveEntriesAsync(
        Guid line, string ownerType, Guid owner, IReadOnlySet<Guid> people, Func<Guid, bool> goes, CancellationToken cancellationToken)
    {
        if (SubstituteOn(line) is not { } to)
            return;
        var entries = await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.OwnerType == ownerType && x.OwnerId == owner && x.UnlinkedAtUtc == null && !x.IsDeleted && (x.NameId == to || people.Contains(x.NameId)))
            .Select(x => new { x.Id, x.NameId, x.RoleId, x.SequenceNumber }).ToListAsync(cancellationToken);
        var roles = entries.Where(x => x.NameId == to).Select(x => x.RoleId).ToHashSet();
        var moved = entries.Where(x => x.NameId != to && goes(x.Id)).OrderBy(x => x.SequenceNumber).ThenBy(x => x.Id)
            .Where(x => MayMove("NameInvolvements", x.Id, line) && roles.Add(x.RoleId)).Select(x => x.Id).ToList();
        foreach (var id in moved)
            _moves.TryAdd(("NameInvolvements", id), new Move(line, to));
        // What stands for the name of a victim was given to them, and is not for the next to have.
        if (!order.Again && await db.VictimPseudonyms.IgnoreQueryFilters().AnyAsync(p => moved.Contains(p.InvolvementId) && p.WithdrawnAtUtc == null, cancellationToken))
            Refuse(line, "The person is on the record under a pseudonym, which whoever takes their place cannot be given. Withdraw it first.");
    }

    /// <summary>Which offender, and where the entry as a victim goes which victim, of the report's crime data is whoever takes the person's place.</summary>
    private async Task MoveSegmentsAsync(ClearedReport report, CancellationToken cancellationToken)
    {
        if (SubstituteOn(report.Line) is not { } to)
            return;
        foreach (var name in report.VictimGoes ? new[] { "IncidentOffenders", "IncidentVictims" } : ["IncidentOffenders"])
        {
            var table = _tables[name];
            var rows = (await _tables.SelectAsync(table, table.Column("IncidentId"), [report.Incident], [table.Column("NameId"), table.Column("SequenceNumber")], cancellationToken))
                .Where(r => r[1] is not null)
                .Select(r => (Id: CourtOrderTables.ToGuid(r[0]), Name: CourtOrderTables.ToGuid(r[1]), Number: Convert.ToInt32(r[2], System.Globalization.CultureInfo.InvariantCulture))).ToList();
            if (rows.Exists(r => r.Name == to))
                continue; // listed there already
            foreach (var row in rows.Where(r => report.People.Contains(r.Name) && MayMove(name, r.Id, report.Line)).OrderBy(r => r.Number).Take(1))
                _moves.TryAdd((name, row.Id), new Move(report.Line, to));
        }
    }

    /// <summary>Again, only a row that went to them the first time does.</summary>
    private bool MayMove(string table, Guid id, Guid line) => !order.Again || LineOf(line).Identity!.Moved.Contains((table, id));

    private CourtOrderSubjectLine LineOf(Guid line) => _lines.First(l => l.Id == line);

    /// <summary>
    /// Everything of the person on one arrest or citation, except the filings (<see cref="TakeFilingsAsync"/>). Asked once to plan, and once more before the commit, when it has to
    /// find nothing.
    /// </summary>
    private async Task<OfPerson> FindOfIdentityAsync(MistakenIdentity identity, CancellationToken cancellationToken)
    {
        var found = new OfPerson();
        var (record, ownerType, people) = (identity.Record, OwnerTypeOf(identity.Table), identity.People.ToList());
        found.Rows.AddRange((await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.OwnerType == ownerType && x.OwnerId == record && people.Contains(x.NameId)).Select(x => x.Id).ToListAsync(cancellationToken))
            .Select(id => ("NameInvolvements", id)));

        if (await NamedOnAsync(identity.Table, record, cancellationToken) is { } on)
        {
            found.Rows.AddRange(on.Copies.Where(c => c.Source is { } source && identity.People.Contains(source)).Select(c => (identity.SnapshotTable, c.Id)));
            if (on.Linked is { } linked && identity.People.Contains(linked))
                found.Edits.Add((identity.Table, record, new Dictionary<string, object?> { [identity.LinkColumn] = SubstituteOn(identity.Line.Id) }));
        }
        if (identity.Table == "Arrests")
            await FindPhotographsAsync(identity, found, cancellationToken);
        await FindOwnedAsync(record, identity.People, always: true, found, cancellationToken);
        await FindSourcedAsync(record, identity.People, withContacts: false, found, cancellationToken);
        await FindPointersAsync(identity.Line, identity.Table, record, identity.People, found, cancellationToken);
        await FindInMergesAsync(record, identity.People, victimGoes: true, found, cancellationToken);
        // That a message about the record went to another system stays on the interface engine's ledger; that it named them does not (1G.0, D36).
        found.Rows.AddRange((await db.InterfaceLedgerEntries.IgnoreQueryFilters().AsNoTracking().Where(e => e.RecordId == record)
                .SelectMany(e => e.People).Where(p => people.Contains(p.NameId)).Select(p => p.Id).ToListAsync(cancellationToken))
            .Select(id => ("InterfaceLedgerPeople", id)));
        // What the message said names them as the person arrested, whoever is on the record now.
        found.Rows.AddRange((await db.InterfaceSentContents.IgnoreQueryFilters().AsNoTracking().Where(c => c.RecordId == record)
            .Select(c => c.Id).ToListAsync(cancellationToken)).Select(id => ("InterfaceSentContents", id)));
        // And a jail's booking number leads to them there.
        found.Rows.AddRange((await db.InterfaceOutsideReferences.IgnoreQueryFilters().AsNoTracking().Where(r => r.RecordId == record)
            .Select(r => r.Id).ToListAsync(cancellationToken)).Select(id => ("InterfaceOutsideReferences", id)));
        // A blotter prints whoever was arrested or cited.
        if (identity.WasSubject)
            await FindIssuedAsync(record, found, cancellationToken);
        return found;
    }

    /// <summary>
    /// What a merge of two of the person's name records says it moved from the one to the other: the record, and of what is on it that which <paramref name="found"/>
    /// takes from them. A line of a report's crime data is said there with the report's own id.
    /// </summary>
    private async Task FindInMergesAsync(Guid record, IReadOnlySet<Guid> people, bool victimGoes, OfPerson found, CancellationToken cancellationToken)
    {
        var names = people.ToList();
        var moved = await db.NameMerges.IgnoreQueryFilters().AsNoTracking().Where(m => names.Contains(m.SurvivorNameId) || names.Contains(m.RetiredNameId))
            .SelectMany(m => m.Entries).Where(e => e.ItemId != null).Select(e => new { e.Id, e.Kind, ItemId = e.ItemId!.Value, e.Detail }).ToListAsync(cancellationToken);
        var entries = found.Rows.Where(r => r.Table == "NameInvolvements").Select(r => r.Id).ToHashSet();
        bool IsEmptied(string table, string column, Guid id) => found.Edits.Exists(e => e.Table == table && e.Id == id && e.Set.ContainsKey(column));
        found.Rows.AddRange(moved.Where(e => e.ItemId == record || e.Kind switch
        {
            NameMergeEntryKinds.Involvement => entries.Contains(e.ItemId),
            NameMergeEntryKinds.PropertyOwner => IsEmptied("PropertyInvolvements", "OwnerNameId", e.ItemId),
            NameMergeEntryKinds.VehicleOwner => IsEmptied("VehicleInvolvements", "OwnerNameId", e.ItemId),
            NameMergeEntryKinds.VehicleDriver => IsEmptied("VehicleInvolvements", "DriverNameId", e.ItemId),
            NameMergeEntryKinds.IncidentOffender => e.Detail == record.ToString("D"),
            NameMergeEntryKinds.IncidentVictim => victimGoes && e.Detail == record.ToString("D"),
            _ => false,
        }).Select(e => ("NameMergeEntries", e.Id)));
    }

    /// <summary>What leads from a case of a mistaken identity to the person, beside its filings.</summary>
    private async Task<OfPerson> FindOnCaseAsync(Guid caseId, Guid line, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        var found = new OfPerson();
        if (LineOf(line) is { Identity: not null } of)
            await FindPointersAsync(of, "Cases", caseId, people, found, cancellationToken);
        return found;
    }

    /// <summary>
    /// The photographs were taken of whoever was arrested. Who gave somebody else's name is on them, so they stay with the arrest and leave the name
    /// record of the person named (55A.006(2)). Where the police had the wrong person they are that person's, and go (55A.006(1)); one that is another arrest's
    /// too stays that arrest's. One that stays loses the name its file was given, which can be the person's.
    /// </summary>
    private async Task FindPhotographsAsync(MistakenIdentity identity, OfPerson found, CancellationToken cancellationToken)
    {
        var (record, people) = (identity.Record, identity.People.ToList());
        var links = db.MugshotLinks.IgnoreQueryFilters().AsNoTracking();
        var ofArrest = links.Where(l => l.OwnerType == MugshotOwnerTypes.Arrest && l.OwnerId == record);
        var going = identity.PhotographsGo && identity.WasSubject
            ? ofArrest
            : links.Where(l => l.OwnerType == MugshotOwnerTypes.Name && people.Contains(l.OwnerId) && ofArrest.Any(a => a.MugshotId == l.MugshotId));
        found.Rows.AddRange((await going.Select(l => l.Id).ToListAsync(cancellationToken)).Select(id => ("MugshotLinks", id)));
        if (identity.PhotographsGo || !identity.WasSubject)
            return;
        var named = (await db.Mugshots.IgnoreQueryFilters().AsNoTracking().Where(m => ofArrest.Any(a => a.MugshotId == m.Id))
                .Select(m => new { m.Id, m.FileName, m.ContentType }).ToListAsync(cancellationToken)).Select(m => (Table: "Mugshots", m.Id, m.FileName, m.ContentType))
            .Concat((await db.MugshotReadModels.IgnoreQueryFilters().AsNoTracking().Where(m => ofArrest.Any(a => a.MugshotId == m.Id))
                .Select(m => new { m.Id, m.FileName, m.ContentType }).ToListAsync(cancellationToken)).Select(m => (Table: "MugshotReadModels", m.Id, m.FileName, m.ContentType)));
        foreach (var photograph in named)
            if (NameOfPhotograph(photograph.ContentType) is var name && photograph.FileName != name)
                found.Edits.Add((photograph.Table, photograph.Id, new Dictionary<string, object?> { [nameof(Mugshot.FileName)] = name }));
    }

    /// <summary>What the file of a photograph is called once the name it was given may be the wrong person's.</summary>
    internal static string NameOfPhotograph(string contentType) => "photograph" + contentType switch { "image/png" => ".png", "image/webp" => ".webp", _ => ".jpg" };

    /// <summary>
    /// What points at the record as where something was learned, and would lead from the person's vehicle to it: a vehicle, a plate and a status of one. A
    /// warrant for the person that arose from the record or was served by it, which stays as the court's, and a field contact that names them. And
    /// the protection order that arose from the arrest, only where the line says that it names the wrong person too: it is the court's (D17).
    /// </summary>
    private async Task FindPointersAsync(
        CourtOrderSubjectLine line, string table, Guid record, IReadOnlySet<Guid> people, OfPerson found, CancellationToken cancellationToken)
    {
        var names = people.ToList();
        found.Rows.AddRange((await db.FieldContacts.IgnoreQueryFilters().AsNoTracking().Where(c => c.Persons.Any(p => p.NameId != null && names.Contains(p.NameId.Value)))
                .SelectMany(c => c.Links).Where(l => l.RecordId == record).Select(l => l.Id).ToListAsync(cancellationToken))
            .Select(id => ("FieldContactLinks", id)));
        var warrants = (await db.Warrants.IgnoreQueryFilters().AsNoTracking().Where(w => names.Contains(w.SubjectNameId)).Select(w => w.Id).ToListAsync(cancellationToken)).ToHashSet();
        foreach (var (store, key) in CourtOrderWalk.Naming(table, CourtOrderKeyRule.Empties)
                     .Where(x => x.Store.Class == CourtOrderStoreClass.Index || x.Store.Table is "Warrants" or "WarrantServices"
                                 || (table == "Arrests" && x.Store.Table == "ProtectionOrders" && (order.Again || line.Identity!.ProtectionOrderNamedWrongPerson))))
        {
            var at = _tables[store.Table];
            var isWarrant = store.Table is "Warrants" or "WarrantServices";
            var journaled = order.Again && !isWarrant ? Journaled(line, at, key.Column) : null;
            var ofWarrant = store.Table == "WarrantServices" ? at.Column("WarrantId") : at.KeyColumns[0];
            foreach (var row in await _tables.SelectAsync(at, at.Column(key.Column), [record], [ofWarrant], cancellationToken))
                if (journaled?.Contains(CourtOrderTables.ToGuid(row[0])) != false && (!isWarrant || warrants.Contains(CourtOrderTables.ToGuid(row[^1]))))
                    found.Pointers.Add((store.Table, key, CourtOrderTables.ToGuid(row[0])));
        }
    }

    /// <summary>Again: the rows of which the journal says that the column was emptied, or given to somebody else.</summary>
    private static HashSet<Guid> Journaled(CourtOrderSubjectLine line, CourtOrderTable table, string column) =>
        line.Journaled!.Contents.SelectMany(c => c.Emptied).Where(e => e.Table == table.Name && table.Columns(column).Contains(e.Column))
            .SelectMany(e => e.Ids).Select(Guid.Parse).ToHashSet();

    /// <summary>
    /// A filing against the person for a record that has somebody else in their place is against that one: the case, the charges and what was disclosed are
    /// theirs. Its packets say who the defendant was, and go. Where nobody is known there is no defendant, and the filing goes as with a person taken out of a case.
    /// </summary>
    private async Task GiveFilingsAsync(IReadOnlyCollection<(Guid Id, Guid Line, Guid? To)> filings, CancellationToken cancellationToken)
    {
        await _walk.FollowAsync(_taken, filings.Where(f => f.To is null).Select(f => ("CaseFilings", f.Id, f.Line)), null, Follows, cancellationToken);
        var moved = filings.Where(f => f.To is not null && !_taken.Has("CaseFilings", f.Id) && _filingsMoved.TryAdd(f.Id, f.Line)).ToDictionary(f => f.Id);
        foreach (var (id, line, to) in moved.Values)
        {
            Edit("CaseFilings", id, line, new Dictionary<string, object?> { [nameof(CaseFiling.DefendantNameId)] = to });
            MoveVersions(("CaseFilings", id), line);
        }
        var ids = moved.Keys.ToList();
        // A merge of the person's name records says that it moved the filing between them, which is somebody else's now.
        var merged = (await db.NameMerges.IgnoreQueryFilters().AsNoTracking().SelectMany(m => m.Entries, (m, e) => new { m.SurvivorNameId, m.RetiredNameId, e.Id, e.Kind, e.ItemId })
                .Where(e => e.Kind == NameMergeEntryKinds.CaseFiling && e.ItemId != null && ids.Contains(e.ItemId.Value)).ToListAsync(cancellationToken))
            .Select(e => (e.Id, moved[e.ItemId!.Value].Line, Of: new[] { e.SurvivorNameId, e.RetiredNameId })).Where(e => PeopleOf(e.Line).Overlaps(e.Of));
        await _walk.FollowAsync(_taken, merged.Select(e => ("NameMergeEntries", e.Id, e.Line)), null, Follows, cancellationToken);
        await TakePacketsAsync((await db.CaseFilingPackets.IgnoreQueryFilters().AsNoTracking().Where(p => ids.Contains(p.FilingId))
            .Select(p => new { p.Id, p.FilingId }).ToListAsync(cancellationToken)).Select(p => (p.Id, moved[p.FilingId].Line)).ToList(), cancellationToken);
    }

    /// <summary>Whom a line takes off its record, and off the case that goes with it: every name record that is them.</summary>
    private HashSet<Guid> PeopleOf(Guid line) => _identities.Values.Where(i => i.Line.Id == line).SelectMany(i => i.People)
        .Concat(_reportsCleared.Values.Where(r => r.Line == line).SelectMany(r => r.People))
        .Concat(_casesCleared.Values.Where(c => c.Line == line).SelectMany(c => c.People)).ToHashSet();

    /// <summary>The filings for an arrest of a mistaken identity, against the person who was named.</summary>
    private async Task<List<(Guid Id, Guid Line, Guid? To)>> FilingsOfIdentitiesAsync(CancellationToken cancellationToken)
    {
        var arrests = _identities.Values.Where(i => i.Table == "Arrests").Select(i => i.Record).ToList();
        return (await db.CaseFilings.IgnoreQueryFilters().AsNoTracking().Where(f => f.ArrestId != null && arrests.Contains(f.ArrestId.Value))
                .Select(f => new { f.Id, ArrestId = f.ArrestId!.Value, f.DefendantNameId }).ToListAsync(cancellationToken))
            .Where(f => _identities[f.ArrestId].People.Contains(f.DefendantNameId))
            .Select(f => (f.Id, _identities[f.ArrestId].Line.Id, SubstituteOn(_identities[f.ArrestId].Line.Id))).ToList();
    }

    /// <summary>
    /// After a restore: the filings against the person for the arrest, and those the journal says went to somebody else. Where the backup does not have who
    /// that is, no filing can be without a defendant, and to delete one that the order kept would be a guess.
    /// </summary>
    private async Task GiveFilingsAgainAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        var filings = _tables["CaseFilings"];
        var moved = _lines.Where(l => l.Identity is not null)
            .SelectMany(l => Journaled(l, filings, nameof(CaseFiling.DefendantNameId)).Select(id => (Id: id, Line: l.Id))).DistinctBy(f => f.Id).ToDictionary(f => f.Id, f => f.Line);
        var back = (await _tables.SelectAsync(filings, "Id", moved.Keys, [filings.Column(nameof(CaseFiling.DefendantNameId))], cancellationToken))
            .Select(row => (Id: CourtOrderTables.ToGuid(row[0]), Defendant: CourtOrderTables.ToGuid(row[1])))
            .Where(f => personNames[moved[f.Id]].Contains(f.Defendant)).Select(f => (f.Id, Line: moved[f.Id], To: SubstituteOn(moved[f.Id])))
            .Concat(await FilingsOfIdentitiesAsync(cancellationToken)).DistinctBy(f => f.Id).Where(f => !_taken.Has("CaseFilings", f.Id)).ToList();
        foreach (var line in back.Where(f => f.To is null && LineOf(f.Line).Identity!.SubstituteNameId is not null).Select(f => f.Line).Distinct())
            Refuse(line, "A filing names the person again, and whoever took their place is not in this backup.");
        await GiveFilingsAsync(back, cancellationToken);
    }

    /// <summary>
    /// The release copies of a report that carried the arrest or the citation, as they were made: the file of one that was issued goes and its row stays,
    /// what was decided on one of the arrest or the citation goes (it keeps a digest of what the copy said, their name among it), and one that is being prepared is discarded.
    /// </summary>
    private async Task TakeCopiesOfIdentitiesAsync(CancellationToken cancellationToken)
    {
        var identities = OfAnother().ToDictionary(i => i.Record);
        if (identities.Count == 0)
            return;
        var decisions = _tables["ReleaseCopyDecisions"];
        var about = (await _tables.SearchAsync(decisions, decisions.Column(nameof(ReleaseCopyDecision.ElementKey)), null, identities.Keys, cancellationToken))
            .ToDictionary(d => d.Id, d => identities[d.Names]);
        var ids = about.Keys.ToList();
        foreach (var copy in await db.ReleaseCopies.IgnoreQueryFilters().AsNoTracking().Where(c => c.Decisions.Any(d => ids.Contains(d.Id)))
                     .Select(c => new
                     {
                         c.Id, c.Status, Files = db.ReleaseCopyFiles.IgnoreQueryFilters().Where(f => f.CopyId == c.Id).Select(f => f.Id).ToList(),
                         Decisions = c.Decisions.Where(d => ids.Contains(d.Id)).Select(d => new { d.Id, d.ElementKey, d.Decision }).ToList(),
                     }).ToListAsync(cancellationToken))
        {
            var line = about[copy.Decisions[0].Id].Line.Id;
            foreach (var decision in copy.Decisions)
                _taken.Add(decisions.Name, decision.Id, line);
            if (copy.Status == ReleaseCopies.Draft)
                Edit("ReleaseCopies", copy.Id, line, Discarding());
            else if (copy.Decisions.Exists(d => d.Decision == ReleaseCopies.Included))
                foreach (var file in copy.Files)
                    _taken.Add("ReleaseCopyFiles", file, line);
        }
    }

    /// <summary>
    /// The rows that go to somebody else as they stand now, before they are deleted. A detail is written the same under the other person; an entry and a
    /// line of the crime data lose what they say of how the first one looked and how old they were. An entry copies the other when it is written.
    /// </summary>
    private async Task<List<(CourtOrderTable Table, Move Move, Dictionary<string, object?> Row)>> ReadMovedAsync(CancellationToken cancellationToken)
    {
        var rows = new List<(CourtOrderTable, Move, Dictionary<string, object?>)>();
        foreach (var group in _moves.Where(m => _taken.Has(m.Key.Table, m.Key.Id)).GroupBy(m => m.Key.Table).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var table = _tables[group.Key];
            var moves = group.ToDictionary(m => m.Key.Id, m => m.Value);
            foreach (var (id, row) in (await _tables.WholeAsync(table, table.KeyColumns[0], moves.Keys, cancellationToken)).OrderBy(r => r.Key))
            {
                var move = moves[id];
                foreach (var column in Lost(table.Name))
                    row[table.Column(column)] = null;
                foreach (var (column, value) in move.Set)
                    row[table.Column(column)] = value;
                row[table.Column(PersonColumn(table))] = move.To;
                row[table.KeyColumns[0]] = move.Id;
                if (table.Columns("RowVersion").Count > 0)
                    row[table.Column("RowVersion")] = Guid.NewGuid().ToByteArray();
                rows.Add((table, move, row));
            }
        }
        await ReadFilledAnswersAsync(rows, cancellationToken);
        return rows;

        static string[] Lost(string table) => table switch
        {
            "NameInvolvements" => [nameof(NameInvolvement.DescriptionAtTime), nameof(NameInvolvement.EstimatedAgeLow), nameof(NameInvolvement.EstimatedAgeHigh)],
            "IncidentOffenders" => [nameof(IncidentOffender.Age), nameof(IncidentOffender.Sex), nameof(IncidentOffender.Race), nameof(IncidentOffender.Ethnicity)],
            "IncidentVictims" =>
                [nameof(IncidentVictim.Age), nameof(IncidentVictim.Sex), nameof(IncidentVictim.Race), nameof(IncidentVictim.Ethnicity), nameof(IncidentVictim.ResidentStatus)],
            Facts => [nameof(IndexFact.ShownFromUtc)], // what a record showed it showed of somebody else
            _ => [],
        };
    }

    /// <summary>
    /// The answers the entry page filled in on an entry of the crime data that goes to somebody else (4.13 entry by type, E13). The entry keeps
    /// them under a new id, and nobody chose them now either, so each is listed again on that id. Without its row an answer would read as the
    /// officer's own. Only an answer the entry keeps is listed at all: how the first one looked and how old they were never is.
    /// </summary>
    private async Task ReadFilledAnswersAsync(List<(CourtOrderTable Table, Move Move, Dictionary<string, object?> Row)> rows, CancellationToken cancellationToken)
    {
        var entries = _moves.Where(m => m.Key.Table is "IncidentOffenders" or "IncidentVictims" && _taken.Has(m.Key.Table, m.Key.Id)).ToDictionary(m => m.Key.Id, m => m.Value);
        if (entries.Count == 0)
            return;
        var table = _tables[FilledAnswers];
        var (entry, answer, value) = (table.Column(nameof(IncidentFilledAnswer.EntryId)), table.Column(nameof(IncidentFilledAnswer.Answer)), table.Column(nameof(IncidentFilledAnswer.Value)));
        foreach (var (_, row) in (await _tables.WholeAsync(table, entry, entries.Keys, cancellationToken)).OrderBy(r => r.Key))
        {
            var move = entries[CourtOrderTables.ToGuid(row[entry])];
            if (FilledAnswerRules.Find(row[answer] as string) is not { } rule)
                continue;
            if (rule.Answer == FilledAnswerRules.VictimRelationships && WithoutOffenders(row[value] as string, move.OffendersGone) is { } left)
            {
                if (left.Length == 0)
                    continue; // the entry has no such answer left
                row[value] = left;
            }
            row[entry] = move.Id;
            row[table.KeyColumns[0]] = Guid.NewGuid();
            rows.Add((table, move, row));
        }
    }

    /// <summary>Whose a row is, in a table whose rows can go to somebody else.</summary>
    private static string PersonColumn(CourtOrderTable table) => table.Columns("SubjectId").Count > 0 ? "SubjectId" : "NameId";

    /// <summary>The columns of a detail that say where it came from, not what it is.</summary>
    private static readonly HashSet<string> NotContent = new(StringComparer.Ordinal)
    {
        "Id", "NameId", "SubjectId", "JurisdictionId", "RecordedAtUtc", "RecordedByUserId", "RecordedByAgencyId", "RemovedAtUtc", "RemovedByUserId",
        "SourceOwnerType", "SourceOwnerId", "RowVersion", "Version", "CreatedAt", "CreatedBy", "ModifiedAt", "ModifiedBy", "IsDeleted",
    };

    /// <summary>
    /// Writes what goes to somebody else, now that the rows it was are gone, and the copies the records make of whoever they are of. What their history is given comes
    /// first: their entry on a report and the record's own copy say what their name record shows with it.
    /// </summary>
    private async Task WriteMovedAsync(List<(CourtOrderTable Table, Move Move, Dictionary<string, object?> Row)> rows, CancellationToken cancellationToken)
    {
        var given = new HashSet<Guid>();
        foreach (var (table, move, row) in rows.Where(r => r.Table.Name == Facts))
            if (!await HasSameAsync(table, move.To, row, cancellationToken))
            {
                await WriteFirstAsync(move.To, (string)row[table.Column(nameof(IndexFact.Field))]!, cancellationToken);
                await WriteRowAsync(table, move, row, cancellationToken);
                given.Add(move.Id);
            }
        await ShowGivenAsync(given, cancellationToken);
        foreach (var (table, move, row) in rows.Where(r => r.Table.Name != Facts))
        {
            if (CourtOrderStoreCatalog.Find(table.Name)!.Class == CourtOrderStoreClass.SourcedDetail && await HasSameAsync(table, move.To, row, cancellationToken))
                continue; // their name record says it already, and one row says it
            if (table.Name == "NameInvolvements" && row[table.Column(nameof(ReportPersonSnapshot.CapturedAtUtc))] is not null)
                foreach (var (column, value) in await CopyOfAsync(table, move.To, cancellationToken))
                    row[column] = value;
            await WriteRowAsync(table, move, row, cancellationToken);
        }
        foreach (var (identity, nameId) in _copied)
        {
            var (name, primary, secondary) = await PersonNowAsync(nameId, cancellationToken);
            object copy = identity.Table == "Arrests"
                ? CourtOrderIdentityCarryOut.CopyOf(
                    await db.Arrests.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.Id == identity.Record, cancellationToken), name, primary, secondary, ByUserId)
                : CourtOrderIdentityCarryOut.CopyOf(
                    await db.Citations.IgnoreQueryFilters().AsNoTracking().FirstAsync(c => c.Id == identity.Record, cancellationToken), name, primary, secondary, ByUserId);
            var table = _tables[identity.SnapshotTable];
            await _tables.InsertAsync(table, _tables.ColumnsOf(table, copy), cancellationToken);
        }
    }

    private async Task WriteRowAsync(CourtOrderTable table, Move move, Dictionary<string, object?> row, CancellationToken cancellationToken)
    {
        await _tables.InsertAsync(table, row, cancellationToken);
        foreach (var column in CourtOrderStoreCatalog.Find(table.Name)!.FreeText.SelectMany(table.Columns))
            if (await PlainAsync(table.Name, move.Id, move.Line, row[column], cancellationToken) is { } text && !string.IsNullOrWhiteSpace(text))
                _textsAfter[(table.Name, move.Id, column)] = await _kept.DigestAsync(table.Name, move.Id, text, cancellationToken); // read when it was decided
    }

    /// <summary>Whether a detail is on the person's name record in the same words, or is a role on a vehicle that they have there now (<see cref="Vehicle.HasCurrentPersonLink"/>).</summary>
    private async Task<bool> HasSameAsync(CourtOrderTable table, Guid person, Dictionary<string, object?> row, CancellationToken cancellationToken)
    {
        if (table.Name == Facts)
            return await HasSameFactAsync(table, person, row, cancellationToken);
        var isLive = row.GetValueOrDefault("RemovedAtUtc") is null;
        var isLink = table.Name == "VehiclePersonLinks";
        return (await _tables.WholeAsync(table, table.Column(PersonColumn(table)), [person], cancellationToken)).Values
            .Any(theirs => (!isLive || theirs.GetValueOrDefault("RemovedAtUtc") is null)
                           && ((isLink && IsCurrent(row) && IsCurrent(theirs) && IsSameIn(theirs, nameof(VehiclePersonLink.VehicleId)) && IsSameIn(theirs, nameof(VehiclePersonLink.Role)))
                               || theirs.Where(c => !NotContent.Contains(c.Key)).All(c => IsSame(c.Value, row[c.Key]))));

        bool IsSameIn(Dictionary<string, object?> theirs, string column) => IsSame(theirs[column], row[column]);

        static bool IsCurrent(Dictionary<string, object?> link) =>
            link[nameof(VehiclePersonLink.RemovedAtUtc)] is null && link[nameof(VehiclePersonLink.ToDate)] is null;

        static bool IsSame(object? one, object? other) =>
            one is string a && other is string b ? string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase) : Equals(one, other);
    }

    /// <summary>What a report copies of somebody who is put on it now, by column.</summary>
    private async Task<Dictionary<string, object?>> CopyOfAsync(CourtOrderTable table, Guid nameId, CancellationToken cancellationToken)
    {
        var (name, primary, _) = await PersonNowAsync(nameId, cancellationToken);
        return _tables.ColumnsOf(table, CourtOrderIdentityCarryOut.CopyOf(name, primary, ByUserId), nameof(NameInvolvement.Snapshot), typeof(NameInvolvement));
    }

    private async Task<(Name Name, Location? Primary, Location? Secondary)> PersonNowAsync(Guid nameId, CancellationToken cancellationToken)
    {
        var name = await db.Names.IgnoreQueryFilters().AsNoTracking().FirstAsync(n => n.Id == nameId, cancellationToken);
        var locations = await db.Locations.IgnoreQueryFilters().AsNoTracking()
            .Where(l => l.Id == name.PrimaryLocationId || l.Id == name.SecondaryLocationId).ToDictionaryAsync(l => l.Id, cancellationToken);
        return (name, At(name.PrimaryLocationId), At(name.SecondaryLocationId));

        Location? At(Guid? id) => id is { } location ? locations.GetValueOrDefault(location) : null;
    }

    /// <summary>Who carries the order out: they made the copies. Nobody, when the system repeats it.</summary>
    private Guid ByUserId => order.Again ? Guid.Empty : db.Access.UserId;

    /// <summary>
    /// Asks again, before the commit, all that says the person is on a record they were taken off, that no filing for it is against them, and that whoever took
    /// their place still stands.
    /// </summary>
    private async Task<bool> IsIdentityThereAsync(CancellationToken cancellationToken)
    {
        foreach (var identity in _identities.Values)
            if ((await FindOfIdentityAsync(identity, cancellationToken)).Any)
                return true;
        foreach (var (id, of) in _casesCleared)
            if ((await FindOnCaseAsync(id, of.Line, of.People, cancellationToken)).Any)
                return true;
        if (order.Asked is not null)
        {
            var written = _moves.Values.Select(m => m.Id).ToHashSet();
            if ((await DetailsOfIdentitiesAsync(hold: false, cancellationToken)).Any(id => !_detailsAsked.Contains(id) && !written.Contains(id)))
                return true;
        }
        var substitutes = _substitutes.Values.ToHashSet();
        return (await FilingsOfIdentitiesAsync(cancellationToken)).Count > 0 || (await StandingAsync(substitutes, hold: false, cancellationToken)).Count != substitutes.Count;
    }
}
