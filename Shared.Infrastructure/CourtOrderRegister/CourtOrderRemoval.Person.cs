using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Cases.Filing;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Shared.Infrastructure.CourtOrderRegister;

/// <summary>
/// Taking one person out of a report or a case that stays (roadmap 1.20 PR 5b, D14): the entries the line names, what the report says of
/// them as an offender, their filings, and every copy of the report that was made while they were on it. The record itself, the other
/// people on it and what is theirs stay. What the report says of them in prose goes by the review of the texts, which reads all of it.
/// </summary>
internal sealed partial class CourtOrderRemoval
{
    /// <param name="People">Every name record that is the person.</param>
    /// <param name="Left">The person's entries on the report that stay: nobody said that they go, and none is in an offender's role.</param>
    /// <param name="IsStillOn">One of those is there now: the report still lists the person, as its victim or a witness.</param>
    /// <param name="VictimGoes">An entry as a victim goes, and none stays: the report's victim row of the person is that entry's.</param>
    private sealed record ClearedReport(
        Guid Line, Guid Incident, IReadOnlySet<Guid> People, IReadOnlySet<Guid> Left, bool IsStillOn, bool VictimGoes);

    /// <summary>The reports a person is taken out of, by id. Of a removal repeated, only those that are back as they were.</summary>
    private readonly Dictionary<Guid, ClearedReport> _reportsCleared = [];

    /// <summary>The cases a person is taken out of, each with its line: a report's go with it unless the order keeps them.</summary>
    private readonly Dictionary<Guid, (Guid Line, IReadOnlySet<Guid> People)> _casesCleared = [];

    /// <summary>The rows of those reports and cases, whose events from before the order say of the person what the rows no longer do.</summary>
    private readonly Dictionary<Guid, Guid> _rowsCleared = [];

    /// <summary>The files on those reports and cases, as the review lists them.</summary>
    private readonly List<CourtOrderText> _fileDecisions = [];

    /// <summary>What a pass over a cleared report finds of the person: rows that go, and columns that are emptied of them.</summary>
    private sealed class OfPerson
    {
        public List<(string Table, Guid Id)> Rows { get; } = [];
        public List<(string Table, Guid Id, Dictionary<string, object?> Set)> Edits { get; } = [];
        public bool Any => Rows.Count > 0 || Edits.Count > 0;
    }

    /// <returns>Who each line is about, with those that only the journal's rows say.</returns>
    private async Task<ILookup<Guid, Guid>> TakePersonAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        foreach (var line in _lines.Where(l => l.TakesPersonOut))
        {
            if (_taken.Has(TableOf(line.RecordType), line.RecordId))
            {
                Refuse(line.Id, "The record the person is taken out of goes whole with another record of this order. Take this line off the scope.");
                continue;
            }
            // Again, the order's own word may not be there: the entries the journal names say who the person was, and nothing else of the
            // report is touched when none of them is back.
            var people = order.Again ? await JournaledPeopleAsync(line, cancellationToken) : personNames[line.Id].ToHashSet();
            if (people.Count == 0)
            {
                if (!order.Again)
                    Refuse(line.Id, "The line names nobody to take out of the record.");
                continue;
            }
            if (line.RecordType == CourtOrders.IncidentRecord)
                await ClearReportAsync(line, people, cancellationToken);
            else
                _casesCleared[line.RecordId] = (line.Id, people);
        }
        if (_reportsCleared.Count == 0 && _casesCleared.Count == 0)
            return personNames;
        if (order.Again)
            personNames = personNames.SelectMany(l => l.Select(name => (Line: l.Key, Name: name)))
                .Concat(_reportsCleared.Values.SelectMany(r => r.People.Select(name => (r.Line, Name: name))))
                .Concat(_casesCleared.Values.SelectMany(c => c.People.Select(name => (c.Line, Name: name)))).Distinct().ToLookup(x => x.Line, x => x.Name);

        await FindCasesAsync(cancellationToken);
        foreach (var report in _reportsCleared.Values)
        {
            var found = await FindOnReportAsync(report, cancellationToken);
            await _walk.FollowAsync(_taken, found.Rows.Select(r => (r.Table, r.Id, report.Line)), null, Follows, cancellationToken);
            foreach (var (table, id, set) in found.Edits.Where(e => !_taken.Has(e.Table, e.Id)))
                Edit(table, id, report.Line, set);
            if (!_incidents.TryGetValue(report.Incident, out var lines))
                _incidents[report.Incident] = lines = [];
            lines.Add(report.Line); // its report to the state is cut, and checked again
            MoveVersions(("Incidents", report.Incident), report.Line);
        }
        await TakeFilingsOfPersonAsync(cancellationToken);
        await TakePacketsAsync(await PacketsNamingAsync(cancellationToken), cancellationToken);
        foreach (var (id, of) in _casesCleared)
            MoveVersions(("Cases", id), of.Line);
        await FindRowsClearedAsync(cancellationToken);
        await DecideFilesAsync(cancellationToken);
        return personNames;
    }

    /// <summary>Who the journal's rows of a line are of, for those that are back.</summary>
    private async Task<IReadOnlySet<Guid>> JournaledPeopleAsync(CourtOrderSubjectLine line, CancellationToken cancellationToken)
    {
        var names = new HashSet<Guid>();
        foreach (var (table, column) in new[] { ("NameInvolvements", "NameId"), ("IncidentOffenders", "NameId"), ("CaseFilings", "DefendantNameId") })
        {
            var ids = line.Journaled!.Rows.Where(r => r.Table == table && r.Column is null).Select(r => r.Id).ToList();
            foreach (var row in await _tables.SelectAsync(_tables[table], "Id", ids, [_tables[table].Column(column)], cancellationToken))
                if (row[^1] is { } name)
                    names.Add(CourtOrderTables.ToGuid(name));
        }
        // Who had no entry of their own was on the report by an arrest or a citation, which the order took too.
        if (line.RecordType == CourtOrders.IncidentRecord && !line.Journaled!.Rows.Any(r => r.Table is "NameInvolvements" or "IncidentOffenders"))
            names.UnionWith(await ConcernedAsync(line.RecordId, null, _taken.Has, cancellationToken));
        return (await CourtOrderInvolvements.PeopleAsync(db, RecordAccess.AllOf(order.AgencyId), names, cancellationToken))
            .SelectMany(p => p).ToHashSet();
    }

    /// <summary>Settles which of the person's entries on the report go, and refuses the line where that is not what somebody decided.</summary>
    private async Task ClearReportAsync(CourtOrderSubjectLine line, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        var on = await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == line.RecordId && people.Contains(x.NameId))
            .Select(x => new { x.Id, x.RoleId, IsLive = x.UnlinkedAtUtc == null && !x.IsDeleted }).ToListAsync(cancellationToken);
        var offenders = await CourtOrderInvolvements.OffenderRolesAsync(db, on.Select(x => x.RoleId).Distinct().ToList(), cancellationToken);
        var named = order.Again
            ? line.Journaled!.Rows.Where(r => r.Table == "NameInvolvements").Select(r => r.Id).ToHashSet()
            : line.Involvements.ToHashSet();
        // An entry ends when its role is changed, and another begins: with that one there, nobody decided on the person as they are on it now.
        var isGone = CourtOrderInvolvements.IsGone(on.Where(x => x.IsLive).Select(x => x.Id), named);
        if (!order.Again && named.Except(on.Where(x => x.IsLive || isGone).Select(x => x.Id)).Any())
            Refuse(line.Id, "An entry this line takes off the report is not the person's there any more. Say again on the line which of their entries go.");
        // As an offender every entry goes. One added since the line was decided is somebody's to decide on, and one added since a backup is not
        // what the order took.
        var unnamed = on.Count(x => x.IsLive && offenders.Contains(x.RoleId) && !named.Contains(x.Id));
        if (unnamed > 0 && order.Again)
            TextsToRead += unnamed;
        else if (named.Count == 0 && on.Count > 0 && !order.Again)
            Refuse(line.Id, "The person was put on the report since this line was decided, when no entry of theirs was on it. Say again on the line which of their entries go.");
        else if (unnamed > 0)
            Refuse(line.Id, "The person was put on the report in an offender's role since this line was decided. Say again on the line which of their entries go.");

        var isStillOn = on.Any(x => x.IsLive && !named.Contains(x.Id));
        // An entry that was taken off the report before is history of it: an offender's goes always, and any other when nothing of the person is left.
        var left = on.Where(x => !named.Contains(x.Id) && (x.IsLive || (isStillOn && !offenders.Contains(x.RoleId)))).Select(x => x.Id).ToHashSet();
        // Again, the journal names the victim row that went.
        var victimGoes = !order.Again && (await RolesOfAsync(named, cancellationToken)).Overlaps(VictimRoles)
                         && !(await RolesOfAsync(on.Where(x => x.IsLive && left.Contains(x.Id)).Select(x => x.Id), cancellationToken)).Overlaps(VictimRoles);
        _reportsCleared[line.RecordId] = new ClearedReport(line.Id, line.RecordId, people, left, isStillOn, victimGoes);
        if (order.Again)
            return;

        if (!isStillOn && !victimGoes && await IsVictimRowAsync(line.RecordId, people, cancellationToken))
            Refuse(line.Id, "The report's crime data lists the person as a victim, and no entry of theirs that this line names is as one. Take them off there first.");
        if (await StillConcernedAsync(line.RecordId, people, cancellationToken))
            Refuse(line.Id, "An arrest or a citation of the person that stays is on this report, so they cannot be taken out of it. Take it off the report, "
                            + "put it on the order, or decide the report another way.");
        foreach (var (store, key) in CourtOrderWalk.Naming("Incidents", CourtOrderKeyRule.Stops).Where(x => x.Store.Table.StartsWith("Evidence", StringComparison.Ordinal)))
            if ((await _tables.SelectAsync(_tables[store.Table], _tables[store.Table].Column(key.Column), [line.RecordId], [], cancellationToken)).Count > 0)
                Refuse(line.Id, StopReason(store.Table));
    }

    private async Task<bool> IsVictimRowAsync(Guid incident, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        var victims = _tables["IncidentVictims"];
        return (await _tables.SelectAsync(victims, victims.Column("IncidentId"), [incident], [victims.Column("NameId")], cancellationToken))
            .Exists(row => row[^1] is { } name && people.Contains(CourtOrderTables.ToGuid(name)));
    }

    private static readonly IReadOnlySet<string> VictimRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Victim", "Deceased" };

    private async Task<HashSet<string>> RolesOfAsync(IEnumerable<Guid> involvements, CancellationToken cancellationToken)
    {
        var ids = involvements.ToList();
        return (await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking().Where(x => ids.Contains(x.Id))
            .Join(db.PicklistItems.IgnoreQueryFilters(), x => x.RoleId, p => p.Id, (_, p) => p.Value).ToListAsync(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether an arrest or a citation of the person that this order leaves is on the report.</summary>
    private async Task<bool> StillConcernedAsync(Guid incident, IReadOnlySet<Guid> people, CancellationToken cancellationToken) =>
        (await ConcernedAsync(incident, people, (table, id) => !_taken.Has(table, id), cancellationToken)).Count > 0;

    /// <summary>Whom those arrests and citations on the report are of that <paramref name="isOne"/> says: of <paramref name="people"/>, or of anybody.</summary>
    private async Task<IReadOnlySet<Guid>> ConcernedAsync(
        Guid incident, IReadOnlySet<Guid>? people, Func<string, Guid, bool> isOne, CancellationToken cancellationToken)
    {
        var arrests = await db.Arrests.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.NameId != null
                        && (a.PrimaryIncidentId == incident || db.IncidentArrestLinks.IgnoreQueryFilters().Any(l => l.ArrestId == a.Id && l.IncidentId == incident)))
            .Select(a => new { a.Id, Name = a.NameId!.Value }).ToListAsync(cancellationToken);
        var citations = await db.Citations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.DefendantNameId != null && db.IncidentCitationLinks.IgnoreQueryFilters().Any(l => l.CitationId == c.Id && l.IncidentId == incident))
            .Select(c => new { c.Id, Name = c.DefendantNameId!.Value }).ToListAsync(cancellationToken);
        return arrests.Where(a => isOne("Arrests", a.Id)).Concat(citations.Where(c => isOne("Citations", c.Id)))
            .Select(x => x.Name).Where(name => people is null || people.Contains(name)).ToHashSet();
    }

    /// <summary>The cases of the reports: those the order keeps are left as they are, by somebody's decision.</summary>
    private async Task FindCasesAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return; // the journal names what went of a case, and nothing says which case the order kept
        var incidents = _reportsCleared.Keys.ToList();
        var kept = order.Kept.Where(k => k.RecordType == CourtOrders.CaseRecord).Select(k => k.RecordId).ToHashSet();
        foreach (var c in await db.Cases.IgnoreQueryFilters().AsNoTracking().Where(c => incidents.Contains(c.IncidentId))
                     .Select(c => new { c.Id, c.IncidentId }).ToListAsync(cancellationToken))
        {
            var report = _reportsCleared[c.IncidentId];
            if (_casesCleared.TryGetValue(c.Id, out var own))
                _casesCleared[c.Id] = (own.Line, own.People.Union(report.People).ToHashSet());
            else if (kept.Contains(c.Id))
            {
                if (order.SetAside.Contains(c.Id)
                    && await db.CaseFilings.IgnoreQueryFilters().AnyAsync(f => f.CaseId == c.Id && report.People.Contains(f.DefendantNameId), cancellationToken))
                    Refuse(report.Line, "The case on this report was set aside from the order and has a filing against the person. Put the case on the order.");
            }
            else if (!_taken.Has("Cases", c.Id))
                _casesCleared[c.Id] = (report.Line, report.People);
        }
    }

    /// <summary>
    /// Everything of the person on one report that the keys cannot tell from another person's. Asked once to plan, and once more before the
    /// commit, when it has to find nothing.
    /// </summary>
    private async Task<OfPerson> FindOnReportAsync(ClearedReport report, CancellationToken cancellationToken)
    {
        var found = new OfPerson();
        var incident = report.Incident;
        var people = report.People.ToList();
        found.Rows.AddRange((await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == incident && people.Contains(x.NameId))
                .Select(x => new { x.Id, x.RoleId }).ToListAsync(cancellationToken))
            .Where(x => !report.Left.Contains(x.Id)).Select(x => ("NameInvolvements", x.Id)));

        await FindSegmentsAsync(report, found, cancellationToken);

        // Whom an item or a vehicle belongs to is said of a victim as well, so it stays with a person who does. Who drove is not.
        foreach (var (name, column, always) in new[]
                 {
                     ("PropertyInvolvements", "OwnerNameId", false), ("VehicleInvolvements", "OwnerNameId", false), ("VehicleInvolvements", "DriverNameId", true),
                 })
            if (always || !report.IsStillOn)
                foreach (var row in await RowsOfAsync(name, incident, column))
                    if (IsPerson(row[^1]))
                        found.Edits.Add((name, CourtOrderTables.ToGuid(row[0]), new Dictionary<string, object?> { [column] = null }));

        // What their name record learned from the report, unless they are on it still and it can be from that.
        if (!report.IsStillOn)
            foreach (var store in CourtOrderStoreCatalog.All.Where(s => s.Class == CourtOrderStoreClass.SourcedDetail))
            {
                var table = _tables[store.Table];
                var whose = new[] { "NameId", "SubjectId", "ContactNameId" }.SelectMany(table.Columns).Distinct().ToList();
                foreach (var row in await _tables.SelectAsync(table, table.Column("SourceOwnerId"), [incident], whose, cancellationToken))
                    if (row.Skip(table.KeyColumns.Count).Any(IsPerson))
                        found.Rows.Add((store.Table, CourtOrderTables.ToGuid(row[0])));
            }

        await FindCopiesAsync(report, found, cancellationToken);
        return found;

        bool IsPerson(object? value) => value is not null && report.People.Contains(CourtOrderTables.ToGuid(value));

        Task<List<object?[]>> RowsOfAsync(string name, Guid owner, string column) =>
            _tables.SelectAsync(_tables[name], _tables[name].Column("OwnerId"), [owner], [_tables[name].Column(column)], cancellationToken);
    }

    /// <summary>
    /// What the report tells the state of them: their offender rows, with the number that a victim's relationship and a Texas line name them
    /// by; and their victim row, only where the entry as a victim goes too.
    /// </summary>
    private async Task FindSegmentsAsync(ClearedReport report, OfPerson found, CancellationToken cancellationToken)
    {
        async Task<List<(Guid Id, Guid? Name, int Number, string? Relationships)>> RowsAsync(string name, params string[] also)
        {
            var table = _tables[name];
            return (await _tables.SelectAsync(table, table.Column("IncidentId"), [report.Incident],
                    [table.Column("NameId"), table.Column("SequenceNumber"), .. also.Select(table.Column)], cancellationToken))
                .Select(r => (CourtOrderTables.ToGuid(r[0]), r[1] is null ? (Guid?)null : CourtOrderTables.ToGuid(r[1]),
                    Convert.ToInt32(r[2], CultureInfo.InvariantCulture), also.Length > 0 ? r[3] as string : null)).ToList();
        }

        var offenders = await RowsAsync("IncidentOffenders");
        var gone = offenders.Where(o => o.Name is { } name && report.People.Contains(name)).ToList();
        found.Rows.AddRange(gone.Select(o => ("IncidentOffenders", o.Id)));
        var numbers = gone.Select(o => o.Number).ToHashSet();

        var victims = await RowsAsync("IncidentVictims", "Relationships");
        var victimsGone = report.VictimGoes ? victims.Where(v => v.Name is { } name && report.People.Contains(name)).ToList() : [];
        found.Rows.AddRange(victimsGone.Select(v => ("IncidentVictims", v.Id)));
        foreach (var victim in victims.Except(victimsGone))
        {
            var relationships = NibrsCodeRules.Split(victim.Relationships).Select(NibrsRelationship.Parse).ToList();
            if (relationships.Exists(r => numbers.Contains(r.OffenderSequenceNumber)))
                found.Edits.Add(("IncidentVictims", victim.Id, new Dictionary<string, object?>
                {
                    ["Relationships"] = NibrsCodeRules.Join(relationships.Where(r => !numbers.Contains(r.OffenderSequenceNumber)).Select(r => r.ToString())),
                }));
        }

        var texas = _tables["IncidentTexasSexOffenses"];
        string[] offender = ["OffenderAge", "OffenderSex", "OffenderRace", "OffenderEthnicity", "Relationship"];
        foreach (var row in await _tables.SelectAsync(texas, texas.Column("IncidentId"), [report.Incident],
                     [texas.Column("VictimSequenceNumber"), texas.Column("OffenderSequenceNumber"), texas.Column("OffenderSuspectedOfUsing"), .. offender.Select(texas.Column)],
                     cancellationToken))
        {
            var id = CourtOrderTables.ToGuid(row[0]);
            var number = Convert.ToInt32(row[2], CultureInfo.InvariantCulture);
            if (victimsGone.Exists(v => v.Number == Convert.ToInt32(row[1], CultureInfo.InvariantCulture)))
                found.Rows.Add((texas.Name, id));
            // A line whose offender is on no row describes one who was taken off the report before: nobody can say it is not this person.
            else if ((numbers.Contains(number) || !offenders.Exists(o => o.Number == number))
                     && (row[3] is string { Length: > 0 } || row.Skip(4).Any(v => v is string { Length: > 0 })))
                found.Edits.Add((texas.Name, id, new Dictionary<string, object?>(offender.ToDictionary(c => c, _ => (object?)null)) { ["OffenderSuspectedOfUsing"] = string.Empty }));
        }
    }

    /// <summary>
    /// The copies made of the report while the person was on it: the file of each release copy issued, whose own row stays and says that it left,
    /// and what was decided on one about the person; a copy not issued, which is discarded; and the blotters that carried the report.
    /// </summary>
    private async Task FindCopiesAsync(ClearedReport report, OfPerson found, CancellationToken cancellationToken)
    {
        var copies = await db.ReleaseCopies.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.RecordType == ReleaseCopies.IncidentRecord && c.RecordId == report.Incident).Select(c => new { c.Id, c.Status }).ToListAsync(cancellationToken);
        var ids = copies.Select(c => c.Id).ToList();
        found.Rows.AddRange((await db.ReleaseCopyFiles.IgnoreQueryFilters().AsNoTracking().Where(f => ids.Contains(f.CopyId)).Select(f => f.Id).ToListAsync(cancellationToken))
            .Select(id => ("ReleaseCopyFiles", id)));
        found.Edits.AddRange(copies.Where(c => c.Status == ReleaseCopies.Draft).Select(c => ("ReleaseCopies", c.Id, Discarding())));
        if (!report.IsStillOn && ids.Count > 0)
            foreach (var (name, column) in CourtOrderGather.Keyed.Where(k => k.Table.StartsWith("ReleaseCopy", StringComparison.Ordinal)))
            {
                var table = _tables[name];
                var of = (await _tables.SearchAsync(table, table.Column(column), null, report.People, cancellationToken)).Select(x => x.Id).Distinct().ToList();
                foreach (var row in await _tables.SelectAsync(table, table.KeyColumns[0], of, [table.Column("CopyId")], cancellationToken))
                    if (ids.Contains(CourtOrderTables.ToGuid(row[^1])))
                        found.Rows.Add((name, CourtOrderTables.ToGuid(row[0])));
            }

        var issued = _tables["IssuedPublicOutputRecords"];
        found.Rows.AddRange((await _tables.SelectAsync(issued, issued.Column("RecordId"), [report.Incident], [], cancellationToken))
            .Select(row => (issued.Name, CourtOrderTables.ToGuid(row[0]))));
    }

    /// <summary>A copy that was being prepared is discarded: it was made of the report as it was. The reason is for anybody who sees the request.</summary>
    private static Dictionary<string, object?> Discarding() => new()
    {
        [nameof(ReleaseCopy.Status)] = ReleaseCopies.Discarded,
        [nameof(ReleaseCopy.DiscardedAtUtc)] = DateTime.UtcNow,
        [nameof(ReleaseCopy.DiscardReason)] = "The report changed. Start a new copy.",
        [nameof(ReleaseCopy.ContentVersion)] = Guid.NewGuid(),
    };

    /// <summary>
    /// The person's own filings in the cases, with what was sent under them (D30 has listed it). One for an arrest that stays is that arrest's,
    /// and nobody can say that the case is rid of the person while it is there.
    /// </summary>
    private async Task TakeFilingsOfPersonAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return; // the journal names those that went
        var cases = _casesCleared.Keys.ToList();
        var own = new List<(string, Guid, Guid)>();
        foreach (var f in await db.CaseFilings.IgnoreQueryFilters().AsNoTracking().Where(f => cases.Contains(f.CaseId))
                     .Select(f => new { f.Id, f.CaseId, f.ArrestId, f.DefendantNameId }).ToListAsync(cancellationToken))
        {
            var (line, people) = _casesCleared[f.CaseId];
            if (_taken.Has("CaseFilings", f.Id) || !people.Contains(f.DefendantNameId))
                continue;
            if (f.ArrestId is { } arrest && !_taken.Has("Arrests", arrest))
                Refuse(line, "A filing against the person is for an arrest that this order leaves, so they cannot be taken out of the case.");
            else
                own.Add(("CaseFilings", f.Id, line));
        }
        await _walk.FollowAsync(_taken, own, null, Follows, cancellationToken);
    }

    /// <summary>
    /// The packets of other filings in the cases, as they were sent, that say who the person is: every person on the report stands in one by the
    /// number of their name record. One that cannot be read may hold them.
    /// </summary>
    private async Task<List<(Guid Id, Guid Line)>> PacketsNamingAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return []; // as the filings
        var cases = _casesCleared.Keys.ToList();
        var people = _casesCleared.Values.SelectMany(c => c.People).Distinct().ToList();
        var numbers = await db.Names.IgnoreQueryFilters().AsNoTracking().Where(n => people.Contains(n.Id)).ToDictionaryAsync(n => n.Id, n => n.RecordNumber, cancellationToken);
        var naming = new List<(Guid, Guid)>();
        foreach (var packet in await db.CaseFilingPackets.IgnoreQueryFilters().AsNoTracking().Where(p => cases.Contains(p.CaseId))
                     .Select(p => new { p.Id, p.CaseId, p.Content }).ToListAsync(cancellationToken))
        {
            var (line, of) = _casesCleared[packet.CaseId];
            if (Names(packet.Content, of.Where(numbers.ContainsKey).Select(id => numbers[id]).ToHashSet()))
                naming.Add((packet.Id, line));
        }
        return naming;

        static bool Names(string content, HashSet<long> person)
        {
            try
            {
                var packet = FilingPacket.Deserialize(content);
                return packet.Persons.Append(packet.Defendant).Any(p => p.NameRecordNumber() is { } number && person.Contains(number));
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException or NullReferenceException or ArgumentNullException)
            {
                return true;
            }
        }
    }

    private Task TakePacketsAsync(List<(Guid Id, Guid Line)> packets, CancellationToken cancellationToken) =>
        _walk.FollowAsync(_taken, packets.Select(p => ("CaseFilingPackets", p.Id, p.Line)), null, Follows, cancellationToken);

    /// <summary>
    /// What was sent holds the texts as they were: once one of the case or of its report is redacted, the packets of the case go, and of every
    /// record whose text changed the files of the copies issued; a copy that was being prepared is discarded.
    /// </summary>
    private async Task TakeCopiesOfTextsAsync(CancellationToken cancellationToken)
    {
        var redacted = _redacted.GroupBy(r => r.Key.Id).ToDictionary(g => g.Key, g => g.First().Value);
        if (redacted.Count == 0)
            return;
        var cases = _casesCleared.Keys.ToList();
        var packets = await (from packet in db.CaseFilingPackets.IgnoreQueryFilters().AsNoTracking()
                             where cases.Contains(packet.CaseId)
                             join filing in db.CaseFilings.IgnoreQueryFilters() on packet.FilingId equals filing.Id
                             select new { packet.Id, packet.CaseId, filing.IncidentId, filing.ArrestId }).ToListAsync(cancellationToken);
        await TakePacketsAsync(packets
            .Where(p => redacted.ContainsKey(p.CaseId) || redacted.ContainsKey(p.IncidentId) || (p.ArrestId is { } arrest && redacted.ContainsKey(arrest)))
            .Select(p => (p.Id, _casesCleared[p.CaseId].Line)).ToList(), cancellationToken);

        var ids = redacted.Keys.ToList();
        foreach (var copy in await db.ReleaseCopies.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.RecordId) && c.Status == ReleaseCopies.Draft)
                     .Select(c => new { c.Id, c.RecordId }).ToListAsync(cancellationToken))
            if (!_taken.Has("ReleaseCopies", copy.Id) && !_edits.Exists(e => e.Table == "ReleaseCopies" && e.Id == copy.Id))
                Edit("ReleaseCopies", copy.Id, redacted[copy.RecordId], Discarding());
        foreach (var file in await FilesOfCopiesAsync(ids, cancellationToken))
            _taken.Add("ReleaseCopyFiles", file.Id, redacted[file.RecordId]);
    }

    private async Task<List<(Guid Id, Guid RecordId)>> FilesOfCopiesAsync(List<Guid> records, CancellationToken cancellationToken) =>
        (await (from copy in db.ReleaseCopies.IgnoreQueryFilters().AsNoTracking()
                where records.Contains(copy.RecordId)
                join file in db.ReleaseCopyFiles.IgnoreQueryFilters() on copy.Id equals file.CopyId
                select new { file.Id, copy.RecordId }).ToListAsync(cancellationToken)).Select(f => (f.Id, f.RecordId)).ToList();

    /// <summary>
    /// Every row of the cleared reports and cases, for the outbox: an event from before the order tells of the person, or of a text as it was,
    /// whichever row it is of.
    /// </summary>
    private async Task FindRowsClearedAsync(CancellationToken cancellationToken)
    {
        var except = new CourtOrderRows();
        foreach (var (type, id) in order.Kept)
            if (FindTableOf(type) is { } table)
                except.Add(table, id, Guid.Empty);
        var rows = new CourtOrderRows();
        await _walk.FollowAsync(rows,
            _reportsCleared.Values.Select(r => ("Incidents", r.Incident, r.Line)).Concat(_casesCleared.Select(c => ("Cases", c.Key, c.Value.Line))),
            except, Follows, cancellationToken);
        foreach (var name in rows.Tables)
            if (CourtOrderStoreCatalog.Find(name) is { Class: not (CourtOrderStoreClass.Copy or CourtOrderStoreClass.Log) })
                foreach (var row in rows.In(name).Values)
                    if (row.Id is { } id)
                        _rowsCleared.TryAdd(id, row.Line);
    }

    /// <summary>
    /// The files on the cleared reports and cases (the specification, <c>Attachments</c>): somebody opens each and says whether it goes, and the
    /// order waits for it as for a text. A file that goes takes its title and its description with it.
    /// </summary>
    private async Task DecideFilesAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return; // the journal names those that went
        var decided = await ReviewsAsync(cancellationToken);
        foreach (var file in await FilesOnClearedAsync(hold: !order.OnlyLook, cancellationToken))
        {
            var review = decided.GetValueOrDefault(CourtOrderTextReview.IdOf(order.OrderId, AttachmentStore, file.Id, FileField));
            var reviewed = review is { Decision: CourtOrderTexts.KeepFile or CourtOrderTexts.DeleteFile } && review.Answers(order.ScopeVersion, file.Digest);
            if (reviewed && review!.Decision == CourtOrderTexts.DeleteFile)
                _taken.Add(AttachmentStore, file.Id, file.Line);
            _fileDecisions.Add(new CourtOrderText(
                file.Line, AttachmentStore, file.Id, FileField, file.Name, file.Digest, MaxLength: null, CanRedact: false, CanDeleteRequest: false,
                [file.Owner], AlsoOn: [], reviewed, IsFile: true));
        }
    }

    private const string AttachmentStore = "Attachments";
    private const string FileField = nameof(Attachment.StorageKey);

    private async Task<List<(Guid Id, Guid Line, (string Table, Guid Id) Owner, string Name, string Digest)>> FilesOnClearedAsync(
        bool hold, CancellationToken cancellationToken)
    {
        var owners = _reportsCleared.Values.Select(r => (Table: "Incidents", Id: r.Incident, r.Line))
            .Concat(_casesCleared.Select(c => (Table: "Cases", Id: c.Key, c.Value.Line))).ToDictionary(o => o.Id);
        var table = _tables[AttachmentStore];
        return (await _tables.SelectAsync(table, table.Column(nameof(Attachment.OwnerId)), owners.Keys,
                [table.Column(nameof(Attachment.OwnerId)), nameof(Attachment.OriginalFileName), nameof(Attachment.Sha256), FileField], cancellationToken, forUpdate: hold))
            .Select(row =>
            {
                var owner = owners[CourtOrderTables.ToGuid(row[^4])];
                return (CourtOrderTables.ToGuid(row[0]), owner.Line, (owner.Table, owner.Id), row[^3] as string ?? string.Empty,
                    CourtOrderTexts.DigestOfFile(row[^1] as string ?? string.Empty, row[^2] as string ?? string.Empty));
            }).ToList();
    }

    /// <summary>
    /// The records whose texts tell of what the cleared ones do (D23): themselves, and what is joined to them, as if they were removed. A
    /// protection order is the court's word about its parties, and says it of whom it says it.
    /// </summary>
    private async Task<List<(string Table, Guid Id, Guid Line)>> JoinedToClearedAsync(CancellationToken cancellationToken)
    {
        var joined = _reportsCleared.Values.Select(r => (Table: "Incidents", Id: r.Incident, r.Line))
            .Concat(_casesCleared.Select(c => (Table: "Cases", Id: c.Key, c.Value.Line))).ToList();
        if (joined.Count == 0)
            return joined;
        var lines = joined.ToDictionary(j => j.Id, j => j.Line);
        foreach (var (name, by, of, to) in new[]
                 {
                     ("IncidentArrestLinks", "IncidentId", "Arrests", "ArrestId"), ("Arrests", "PrimaryIncidentId", "Arrests", null),
                     ("IncidentCitationLinks", "IncidentId", "Citations", "CitationId"),
                     ("Warrants", "IncidentId", "Warrants", null), ("Warrants", "CaseId", "Warrants", null),
                     ("FieldContactLinks", "RecordId", "FieldContacts", "FieldContactId"),
                 })
        {
            var table = _tables[name];
            foreach (var row in await _tables.SelectAsync(table, table.Column(by), lines.Keys, [table.Column(by), table.Column(to ?? table.KeyColumns[0])], cancellationToken))
                joined.Add((of, CourtOrderTables.ToGuid(row[^1]), lines[CourtOrderTables.ToGuid(row[^2])]));
        }
        return joined.Where(j => !_taken.Has(j.Table, j.Id)).DistinctBy(j => (j.Table, j.Id)).ToList();
    }

    /// <summary>Asks again, before the commit, all that says a person is on a cleared report: what it finds now was written while the order was carried out.</summary>
    private async Task<bool> IsPersonThereAsync(CancellationToken cancellationToken)
    {
        foreach (var report in _reportsCleared.Values)
            if ((await FindOnReportAsync(report, cancellationToken)).Any
                || (!order.Again && await StillConcernedAsync(report.Incident, report.People, cancellationToken)))
                return true;
        var prepared = _tables["PreparedPublicOutputs"];
        if ((await _tables.SearchAsync(prepared, prepared.Column(nameof(PreparedPublicOutput.ContentJson)), null, _reportsCleared.Keys, cancellationToken)).Count > 0)
            return true;
        if (order.Again)
            return false;
        var cases = _casesCleared.Keys.ToList();
        var filings = await db.CaseFilings.IgnoreQueryFilters().AsNoTracking().Where(f => cases.Contains(f.CaseId))
            .Select(f => new { f.CaseId, f.DefendantNameId }).ToListAsync(cancellationToken);
        if (filings.Exists(f => _casesCleared[f.CaseId].People.Contains(f.DefendantNameId)) || (await PacketsNamingAsync(cancellationToken)).Count > 0)
            return true;
        var kept = _fileDecisions.Where(f => !_taken.Has(AttachmentStore, f.RowId)).ToDictionary(f => f.RowId, f => f.Digest);
        return (await FilesOnClearedAsync(hold: false, cancellationToken)).Exists(f => kept.GetValueOrDefault(f.Id) != f.Digest);
    }
}
