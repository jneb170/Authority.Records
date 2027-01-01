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
/// Taking one person out of a report or a case that stays (roadmap 1.20 PR 5b, D14; PR 8b, D17, where somebody else may take their place): the entries the line names, what the report says of
/// them as an offender, their filings, and every copy of the report that was made while they were on it. The record itself, the other
/// people on it and what is theirs stay. What the report says of them in prose goes by the review of the texts, which reads all of it.
/// </summary>
internal sealed partial class CourtOrderRemoval
{
    /// <param name="People">Every name record that is the person.</param>
    /// <param name="Left">The person's entries on the report that stay: nobody said that they go, and none is in an offender's role.</param>
    /// <param name="IsStillOn">One of those is there now: the report still lists the person, as its victim or a witness.</param>
    /// <param name="VictimGoes">An entry as a victim goes, and none stays: the report's victim row of the person is that entry's.</param>
    /// <param name="WasOffender">Something says that they are on the report as an offender, or were: an entry, an arrest, a citation or its crime data.</param>
    /// <param name="OnlyDrove">
    /// Nothing says so, and nothing that they were anybody else there: a vehicle on it says that they drove. An offender the report does not name can be them.
    /// </param>
    private sealed record ClearedReport(
        Guid Line, Guid Incident, IReadOnlySet<Guid> People, IReadOnlySet<Guid> Left, bool IsStillOn, bool VictimGoes, bool WasOffender, bool OnlyDrove)
    {
        public bool CanBeAnyOffender => WasOffender || OnlyDrove;
    }

    /// <summary>The reports a person is taken out of, by id. Of a removal repeated, only those that are back as they were.</summary>
    private readonly Dictionary<Guid, ClearedReport> _reportsCleared = [];

    /// <summary>The cases a person is taken out of, each with its line: a report's go with it unless the order keeps them.</summary>
    private readonly Dictionary<Guid, (Guid Line, IReadOnlySet<Guid> People)> _casesCleared = [];

    /// <summary>The rows of those reports and cases, whose events from before the order say of the person what the rows no longer do.</summary>
    private readonly Dictionary<Guid, (string Table, Guid Line)> _rowsCleared = [];

    /// <summary>Again: the records on which a vehicle or an item named somebody whom the order had taken off it, and now names nobody.</summary>
    private readonly Dictionary<Guid, (string Table, Guid Line)> _ownersEmptied = [];

    /// <summary>The files on those reports and cases, as the review lists them.</summary>
    private readonly List<CourtOrderText> _fileDecisions = [];

    /// <summary>What a pass over a cleared report finds of the person: rows that go, and columns that are emptied of them.</summary>
    private sealed class OfPerson
    {
        public List<(string Table, Guid Id)> Rows { get; } = [];
        public List<(string Table, Guid Id, Dictionary<string, object?> Set)> Edits { get; } = [];

        /// <summary>Pointers at the record itself, of a mistaken identity.</summary>
        public List<(string Table, CourtOrderStoreKey Key, Guid Id)> Pointers { get; } = [];
        public bool Any => Rows.Count > 0 || Edits.Count > 0 || Pointers.Count > 0;

        /// <summary>Lines that describe an offender the report does not list: the person, or somebody else. Nothing says which.</summary>
        public int OfNobodyListed { get; set; }

        /// <summary>Offenders and victims the report lists without a name record, while it lists the person as none: any of them can be the person.</summary>
        public int OfNobodyNamed => OffendersOfNobody + VictimsOfNobody;

        /// <summary>The offenders of those. Whoever was none can be put on the report as what they were instead; a victim's row says nothing of the kind.</summary>
        public int OffendersOfNobody { get; set; }
        public int VictimsOfNobody { get; set; }
    }

    /// <returns>Who each line is about, with those that only the journal's rows say.</returns>
    private async Task<ILookup<Guid, Guid>> TakePersonAsync(ILookup<Guid, Guid> personNames, CancellationToken cancellationToken)
    {
        // The arrests and the citations first: a report asks which of those on it this order leaves as they are.
        foreach (var line in _lines.Where(l => l.TakesPersonOut).OrderBy(l => l.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord ? 0 : 1))
        {
            if (_taken.Has(TableOf(line.RecordType), line.RecordId))
            {
                Refuse(line.Id, "The record the person is taken out of goes whole with another record of this order. Take this line off the scope.");
                continue;
            }
            // Again, the order's own word may not be there: the entries the journal names say who the person was, and nothing else of the
            // report is touched when none of them is back, but for the vehicles and the items that the journal says were emptied (EmptyOwnersAgainAsync).
            var people = order.Again ? await JournaledPeopleAsync(line, personNames[line.Id], cancellationToken) : personNames[line.Id].ToHashSet();
            if (people.Count == 0)
            {
                if (!order.Again)
                    Refuse(line.Id, "The line names nobody to take out of the record.");
                continue;
            }
            if (line.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord)
                await FindIdentityAsync(line, people, cancellationToken);
            else if (line.RecordType == CourtOrders.IncidentRecord)
                await ClearReportAsync(line, people, cancellationToken);
            else
                _casesCleared[line.RecordId] = (line.Id, people);
        }
        if (_reportsCleared.Count == 0 && _casesCleared.Count == 0 && _identities.Count == 0)
        {
            await EmptyOwnersAgainAsync(cancellationToken);
            await FindRowsClearedAsync(cancellationToken);
            return personNames;
        }
        if (order.Again)
            personNames = personNames.SelectMany(l => l.Select(name => (Line: l.Key, Name: name)))
                .Concat(_reportsCleared.Values.SelectMany(r => r.People.Select(name => (r.Line, Name: name))))
                .Concat(_casesCleared.Values.SelectMany(c => c.People.Select(name => (c.Line, Name: name))))
                .Concat(_identities.Values.SelectMany(i => i.People.Select(name => (Line: i.Line.Id, Name: name)))).Distinct().ToLookup(x => x.Line, x => x.Name);

        await FindCasesAsync(cancellationToken);
        foreach (var identity in _identities.Values)
            await TakeOffAsync(identity, cancellationToken);
        foreach (var report in _reportsCleared.Values)
        {
            await MoveEntriesAsync(report.Line, InvolvementOwnerTypes.Incident, report.Incident, report.People, id => !report.Left.Contains(id), cancellationToken);
            await MoveSegmentsAsync(report, cancellationToken);
            var found = await FindOnReportAsync(report, cancellationToken);
            await TakeFoundAsync(found, report.Line, cancellationToken);
            if (order.Again)
                TextsToRead += found.OfNobodyListed + found.OfNobodyNamed;
            else
            {
                if (found.OfNobodyListed > 0)
                    Refuse(report.Line, "The report's crime data for the state describes an offender it does not list, who may be this person or somebody else. "
                                        + "List that offender on the report, or clear the description.");
                if (found.OfNobodyNamed > 0)
                    // The last way out is for whoever only drove, and is told of every offender: whoever may not read vehicles reads this too.
                    Refuse(report.Line, "The report's crime data for the state lists somebody and does not say who it is: this person, or somebody else. "
                                        + "Link that entry to their name record, or list this person there as an entry of their own."
                                        + (found.OffendersOfNobody == 0 ? string.Empty
                                            : " If they were never on the report as an offender, and no arrest or citation of theirs is on it (a deleted one "
                                              + "counts), you can put them on it in the role they had instead, and say on the line that they are taken off it."));
            }
            if (!_incidents.TryGetValue(report.Incident, out var lines))
                _incidents[report.Incident] = lines = [];
            lines.Add(report.Line); // its report to the state is cut, and checked again
            MoveVersions(("Incidents", report.Incident), report.Line);
            // The family violence section is saved by its own version: one read before the order must not put back what it took out.
            var section = _tables["IncidentFamilyViolences"];
            foreach (var row in await _tables.SelectAsync(section, section.Column("IncidentId"), [report.Incident], [], cancellationToken))
                if (CourtOrderTables.ToGuid(row[0]) is var id && !_taken.Has(section.Name, id))
                    MoveVersions((section.Name, id), report.Line);
        }
        await TakeFilingsOfPersonAsync(cancellationToken);
        await TakePacketsAsync(await PacketsNamingAsync(cancellationToken), cancellationToken);
        foreach (var (id, of) in _casesCleared)
        {
            await TakeFoundAsync(await FindOnCaseAsync(id, of.Line, of.People, cancellationToken), of.Line, cancellationToken);
            MoveVersions(("Cases", id), of.Line);
        }
        await EmptyOwnersAgainAsync(cancellationToken);
        await FindRowsClearedAsync(cancellationToken);
        await DecideFilesAsync(cancellationToken);
        return personNames;
    }

    /// <summary>
    /// Again: the vehicles and the items that the journal says name nobody since the order, and that name somebody in this backup. Nobody has to know whom:
    /// that they say nobody is how the order left them, and nothing else is taken off the record for it. One that somebody saved since is as they left it.
    /// </summary>
    private async Task EmptyOwnersAgainAsync(CancellationToken cancellationToken)
    {
        if (!order.Again)
            return;
        foreach (var line in _lines.Where(l => l.TakesPersonOut && l.Journaled is not null))
            foreach (var named in await CourtOrderJournaledOwners.AsBeforeAsync(db, line.Journaled!, line.Identity?.SubstituteNameId, cancellationToken))
                if (!_taken.Has(named.Table, named.Id)
                    && !_edits.Exists(e => e.Table == named.Table && e.Id == named.Id && e.Columns.Contains(named.Column)))
                {
                    Edit(named.Table, named.Id, line.Id, new Dictionary<string, object?> { [named.Column] = null });
                    _ownersEmptied.TryAdd(line.RecordId, (TableOf(line.RecordType), line.Id));
                }
        foreach (var (record, of) in _ownersEmptied)
            MoveVersions((of.Table, record), of.Line);
    }

    /// <summary>
    /// Who a line took out of its record: whom the journal's rows are of, for those that are back. A row that was taken off the report and entered
    /// again after the backup was made is there as another one, which the journal does not name: then it is whom the order itself says, where the
    /// backup has it.
    /// </summary>
    /// <param name="registered">
    /// Whom the order's own line names, with every record that stands for them; empty when the backup has no such order, or the line was done already.
    /// </param>
    private async Task<IReadOnlySet<Guid>> JournaledPeopleAsync(CourtOrderSubjectLine line, IEnumerable<Guid> registered, CancellationToken cancellationToken)
    {
        var names = new HashSet<Guid>();
        foreach (var (table, column) in new[]
                 {
                     ("NameInvolvements", "NameId"), ("IncidentOffenders", "NameId"), ("CaseFilings", "DefendantNameId"),
                     ("ArrestNameSnapshots", "SourceNameId"), ("CitationNameSnapshots", "SourceNameId"),
                 })
        {
            var ids = line.Journaled!.Rows.Where(r => r.Table == table && r.Column is null).Select(r => r.Id).ToList();
            foreach (var row in await _tables.SelectAsync(_tables[table], "Id", ids, [_tables[table].Column(column)], cancellationToken))
                // A record's copy goes whoever it is of, theirs too who have the place now.
                if (row[^1] is { } name && (column != nameof(ArrestNameSnapshot.SourceNameId) || CourtOrderTables.ToGuid(name) != line.Identity?.SubstituteNameId))
                    names.Add(CourtOrderTables.ToGuid(name));
        }
        // A row keeps its id when it is made to name somebody else, so in a backup from before that it says another name than the order's own line does.
        if (names.Count == 0 || line.Identity is not null)
            names.UnionWith(registered);
        // Who had no entry of their own was on the report by an arrest or a citation, which the order took too. A vehicle or an item says nothing of who it was:
        // in a backup from before the order it can name whoever was there before them.
        var isByOthers = names.Count == 0 && line.IsNamedByOthers;
        if (names.Count == 0 && line.RecordType == CourtOrders.IncidentRecord)
        {
            var others = (await ConcernedAsync(line.RecordId, null, cancellationToken)).Where(c => !IsLeft(c))
                .SelectMany(c => _identities.TryGetValue(c.RecordId, out var changed) ? changed.People : (IEnumerable<Guid>)[c.Name]).ToList();
            if (isByOthers && await CanBeOfAsync(line, others, cancellationToken))
                names.UnionWith(others);
            else if (others.Count > 0)
                TextsToRead++; // the report can be as it was with them on it, and nothing says who they are: somebody is told
        }
        var people = await CourtOrderInvolvements.PeopleAsync(db, RecordAccess.AllOf(order.AgencyId), names, cancellationToken);
        // Those can be of others too, whom the order took nothing else of: nobody is taken off a report on a guess.
        if (isByOthers && people.Select(p => p.Min()).Distinct().Count() > 1)
        {
            Refuse(line.Id, "The order removed records of more than one person on this report, and nothing says which of them it took out of it.");
            return new HashSet<Guid>();
        }
        if (line.Identity is not null && people.Select(p => p.Min()).Distinct().Count() > 1)
        {
            Refuse(line.Id, "In this backup what the order took off the record is of more than one person, and nothing says which of them it was.");
            return new HashSet<Guid>();
        }
        var all = people.SelectMany(p => p).ToHashSet();
        await CheckWhoIsNamedAsync(line, all, cancellationToken);
        if (line.Identity?.SubstituteNameId is { } to && all.Contains(to))
        {
            Refuse(line.Id, "In this backup whoever took the person's place on the record is the same person.");
            return new HashSet<Guid>();
        }
        return all;
    }

    /// <summary>
    /// Whether whom those arrests and citations are of can be whom the line is about. A line that emptied a vehicle or an item can be about whoever only drove or
    /// owned, of whom an arrest of somebody else on the report says nothing: one of those people has to be whom such a vehicle or item names again. And one whom the
    /// report itself has as an offender in this backup is not it: a line about them would have taken that, and the journal has nothing of the kind.
    /// </summary>
    private async Task<bool> CanBeOfAsync(CourtOrderSubjectLine line, IReadOnlyList<Guid> others, CancellationToken cancellationToken)
    {
        if (!CourtOrderJournaledOwners.In(line.Journaled!.Contents).Any())
            return true;
        var named = (await CourtOrderJournaledOwners.AsBeforeAsync(db, line.Journaled!, substitute: null, cancellationToken)).Select(n => n.NameId).ToHashSet();
        var people = await CourtOrderInvolvements.PeopleAsync(db, RecordAccess.AllOf(order.AgencyId), named, cancellationToken);
        foreach (var person in people.Select(p => p.ToHashSet()).Where(p => p.Overlaps(others)))
            if (!await IsListedAsOffenderAsync(line.RecordId, person, cancellationToken))
                return true;
        return false;
    }

    /// <summary>Whether the report has the person as an offender by an entry, one that ended too, or by its crime data.</summary>
    private async Task<bool> IsListedAsOffenderAsync(Guid incident, IReadOnlySet<Guid> person, CancellationToken cancellationToken)
    {
        var roles = await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == incident && person.Contains(x.NameId))
            .Select(x => x.RoleId).Distinct().ToListAsync(cancellationToken);
        return (await CourtOrderInvolvements.OffenderRolesAsync(db, roles, cancellationToken)).Count > 0
               || await HasRowAsync("IncidentOffenders", incident, person, cancellationToken);
    }

    /// <summary>
    /// Whom an arrest or a citation names again can be the person, or whoever it named before them: nobody is taken off it on a guess, and nobody is left on it.
    /// One whose link the order found on somebody else already, and left there, says nothing.
    /// </summary>
    /// <param name="people">Who the person was, as far as the rows that are back or the order's own line say.</param>
    private async Task CheckWhoIsNamedAsync(CourtOrderSubjectLine line, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        if (line is not { AreRowsBack: true, Identity: { } identity, RecordType: CourtOrders.ArrestRecord or CourtOrders.CitationRecord })
            return;
        var table = TableOf(line.RecordType);
        var link = table == "Arrests" ? nameof(Arrest.NameId) : nameof(Citation.DefendantNameId);
        if (await NamedOnAsync(table, line.RecordId, cancellationToken) is { Linked: { } linked } && linked != identity.SubstituteNameId && !people.Contains(linked)
            && (Journaled(line, _tables[table], link).Contains(line.RecordId) || (people.Count == 0 && !await IsOnlyByThingsAsync(line, linked, cancellationToken))))
            Refuse(line.Id, "The record names somebody again, and nothing says whether it is whom the order took off it.");
    }

    /// <summary>
    /// Whether all that the order took off the record is who drove or owned something on it, and none of those is whom the record itself names: that is
    /// somebody else then, and nobody has to say who the person was. A message that was not delivered yet goes with any change, and says nothing of it.
    /// </summary>
    private async Task<bool> IsOnlyByThingsAsync(CourtOrderSubjectLine line, Guid linked, CancellationToken cancellationToken) =>
        line.Journaled!.Rows.All(r => r.Table == "OutboxMessages")
        && await CourtOrderJournaledOwners.NamedAsync(db, line.Journaled.Contents, cancellationToken) is { Count: > 0 } things && !things.Any(t => t.NameId == linked);

    /// <summary>Settles which of the person's entries on the report go, and refuses the line where that is not what somebody decided.</summary>
    private async Task ClearReportAsync(CourtOrderSubjectLine line, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        var on = await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.OwnerId == line.RecordId && people.Contains(x.NameId))
            .Select(x => new { x.Id, x.RoleId, x.LinkedAtUtc, x.UnlinkedAtUtc, IsLive = x.UnlinkedAtUtc == null && !x.IsDeleted }).ToListAsync(cancellationToken);
        var offenders = await CourtOrderInvolvements.OffenderRolesAsync(db, on.Select(x => x.RoleId).Distinct().ToList(), cancellationToken);
        var named = order.Again
            ? line.Journaled!.Rows.Where(r => r.Table == "NameInvolvements").Select(r => r.Id).ToHashSet()
            : line.Involvements.ToHashSet();
        var concerned = await ConcernedAsync(line.RecordId, people, cancellationToken);
        var wasOffender = on.Any(x => offenders.Contains(x.RoleId)) || concerned.Count > 0 || await HasRowAsync("IncidentOffenders", line.RecordId, people, cancellationToken);
        var onlyDrove = !wasOffender && on.Count == 0
                        && await db.VehicleInvolvements.IgnoreQueryFilters().AsNoTracking().AnyAsync(v => v.OwnerType == InvolvementOwnerTypes.Incident
                            && v.OwnerId == line.RecordId && v.DriverNameId != null && people.Contains(v.DriverNameId.Value), cancellationToken);
        // An entry ends when its role is changed, and another begins: with that done since the scope was confirmed, nobody decided on the person as
        // they are on the report now. One that ended before is history of it, which can be an offender's while the person stays as a witness.
        bool IsSince(DateTime? at) => order.ConfirmedAtUtc is { } confirmed && at > confirmed;
        var isGone = CourtOrderInvolvements.IsGone(on.Where(x => x.IsLive).Select(x => x.Id), named);
        var unnamed = on.Where(x => x.IsLive && !named.Contains(x.Id)).ToList();
        var asOffender = unnamed.Count(x => offenders.Contains(x.RoleId));
        if (order.Again)
            TextsToRead += asOffender; // added since the backup: not what the order took
        else if (named.Except(on.Where(x => x.IsLive || isGone || (offenders.Contains(x.RoleId) && !IsSince(x.UnlinkedAtUtc))).Select(x => x.Id)).Any())
            Refuse(line.Id, "An entry this line takes off the report is not the person's there any more. Say again on the line which of their entries go.");
        else if (asOffender > 0 || unnamed.Exists(x => IsSince(x.LinkedAtUtc)))
            Refuse(line.Id, "The person was put on the report since this line was decided. Say again on the line which of their entries go.");
        else if (named.Count == 0 && unnamed.Count > 0 && !wasOffender)
            Refuse(line.Id, "The line names none of the person's entries on the report, and they have some. Say on the line which of them go.");

        var isStillOn = unnamed.Count > 0;
        // An entry that was taken off the report before is history of it: an offender's goes always, and any other when nothing of the person is left.
        var left = on.Where(x => !named.Contains(x.Id) && (x.IsLive || (isStillOn && !offenders.Contains(x.RoleId)))).Select(x => x.Id).ToHashSet();
        // Again, the journal says it by the victim row that went as well, which can be there as another one: entered again after the backup.
        var victimGoes = ((await RolesOfAsync(named, cancellationToken)).Overlaps(VictimRoles)
                          || (order.Again && line.Journaled!.Rows.Any(r => r.Table == "IncidentVictims")))
                         && !(await RolesOfAsync(on.Where(x => x.IsLive && left.Contains(x.Id)).Select(x => x.Id), cancellationToken)).Overlaps(VictimRoles);
        _reportsCleared[line.RecordId] = new ClearedReport(line.Id, line.RecordId, people, left, isStillOn, victimGoes, wasOffender, onlyDrove);
        // Left on purpose, and said so: the certificate and the notice to the court would otherwise say that nothing of the person is on the report.
        if (isStillOn)
            NotCleared(CourtOrderStoreRules.PeopleOnReports, line.Id, unnamed.Count);
        if (order.Again)
            return;

        if (!isStillOn && !victimGoes && await HasRowAsync("IncidentVictims", line.RecordId, people, cancellationToken))
            Refuse(line.Id, "The report's crime data lists the person as a victim, and no entry of theirs that this line names is as one. Take them off there first.");
        foreach (var c in concerned.Where(IsLeftWithThem))
            Refuse(line.Id, "An arrest or a citation of the person that stays is on this report, so they cannot be taken out of it. Take it off the report, "
                            + "put it on the order, or decide the report another way.", (c.RecordType, c.RecordId));
    }

    /// <summary>Whether the report's crime data lists the person in <paramref name="name"/>, its victims or its offenders.</summary>
    private async Task<bool> HasRowAsync(string name, Guid incident, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        var table = _tables[name];
        return (await _tables.SelectAsync(table, table.Column("IncidentId"), [incident], [table.Column("NameId")], cancellationToken))
            .Exists(row => row[^1] is { } person && people.Contains(CourtOrderTables.ToGuid(person)));
    }

    private static readonly IReadOnlySet<string> VictimRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Victim", "Deceased" };

    private async Task<HashSet<string>> RolesOfAsync(IEnumerable<Guid> involvements, CancellationToken cancellationToken)
    {
        var ids = involvements.ToList();
        return (await db.NameInvolvements.IgnoreQueryFilters().AsNoTracking().Where(x => ids.Contains(x.Id))
            .Join(db.PicklistItems.IgnoreQueryFilters(), x => x.RoleId, p => p.Id, (_, p) => p.Value).ToListAsync(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Whether this order leaves an arrest or a citation of the person with them on it.</summary>
    private bool IsLeft((string RecordType, Guid RecordId, Guid Name) record) =>
        !_taken.Has(TableOf(record.RecordType), record.RecordId) && !_identities.ContainsKey(record.RecordId);

    /// <summary>The same of one it is of: a line of its own that takes somebody else off it, another name record that nobody merged with theirs, leaves them there.</summary>
    private bool IsLeftWithThem((string RecordType, Guid RecordId, Guid Name) record) =>
        IsLeft(record) || (_identities.TryGetValue(record.RecordId, out var changed) && !changed.People.Contains(record.Name));

    /// <summary>The arrests and the citations on the report, each with whom it is of: of <paramref name="people"/>, or of anybody.</summary>
    private async Task<List<(string RecordType, Guid RecordId, Guid Name)>> ConcernedAsync(
        Guid incident, IReadOnlySet<Guid>? people, CancellationToken cancellationToken)
    {
        var arrests = await db.Arrests.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.NameId != null
                        && (a.PrimaryIncidentId == incident || db.IncidentArrestLinks.IgnoreQueryFilters().Any(l => l.ArrestId == a.Id && l.IncidentId == incident)))
            .Select(a => new { a.Id, Name = a.NameId!.Value }).ToListAsync(cancellationToken);
        var citations = await db.Citations.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.DefendantNameId != null && db.IncidentCitationLinks.IgnoreQueryFilters().Any(l => l.CitationId == c.Id && l.IncidentId == incident))
            .Select(c => new { c.Id, Name = c.DefendantNameId!.Value }).ToListAsync(cancellationToken);
        return arrests.Select(a => (CourtOrders.ArrestRecord, a.Id, a.Name)).Concat(citations.Select(c => (CourtOrders.CitationRecord, c.Id, c.Name)))
            .Where(c => people is null || people.Contains(c.Name)).ToList();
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
                    Refuse(report.Line, "The case on this report was set aside from the order and has a filing against the person. Put the case on the order.",
                        (CourtOrders.CaseRecord, c.Id));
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

        await FindOwnedAsync(incident, report.People, always: !report.IsStillOn, found, cancellationToken);

        // What their name record learned from the report, unless they are on it still and it can be from that. Of a mistaken identity it was learned of whoever
        // gave their name (D17), and an organization's contact is the organization's, whose was decided with the other details.
        var byMistake = LineOf(report.Line) is { Identity: not null } line ? line : null;
        if (!report.IsStillOn || byMistake is not null)
            await FindSourcedAsync(incident, report.People, withContacts: byMistake is null, found, cancellationToken);
        if (byMistake is not null)
            await FindPointersAsync(byMistake, "Incidents", incident, report.People, found, cancellationToken);

        await FindInMergesAsync(incident, report.People, report.VictimGoes, found, cancellationToken);
        await FindCopiesAsync(report, found, cancellationToken);
        return found;
    }

    /// <summary>
    /// The items and the vehicles of a record that say the person owned them, or drove. Whom one belongs to is said of a victim as well, so it stays with a person
    /// who is still on the record. Who drove is not.
    /// </summary>
    private async Task FindOwnedAsync(Guid record, IReadOnlySet<Guid> people, bool always, OfPerson found, CancellationToken cancellationToken)
    {
        foreach (var (name, column, ofOffender) in new[]
                 {
                     ("PropertyInvolvements", "OwnerNameId", false), ("VehicleInvolvements", "OwnerNameId", false), ("VehicleInvolvements", "DriverNameId", true),
                 })
            if (ofOffender || always)
                foreach (var row in await _tables.SelectAsync(_tables[name], _tables[name].Column("OwnerId"), [record], [_tables[name].Column(column)], cancellationToken))
                    if (IsOneOf(people, row[^1]))
                        found.Edits.Add((name, CourtOrderTables.ToGuid(row[0]), new Dictionary<string, object?> { [column] = null }));
    }

    /// <summary>Which report a detail was learned from. A past value can have a second one: a merge kept one of two rows, with what either was learned from.</summary>
    private static readonly string[] SourceColumns = ["SourceOwnerId", "AlsoSourceOwnerId"];

    /// <summary>The name record that a detail or a past value stands on.</summary>
    private static readonly string[] NameRecordColumns = ["NameId", "SubjectId"];

    /// <summary>What the person's name records learned from a record.</summary>
    private async Task FindSourcedAsync(Guid record, IReadOnlySet<Guid> people, bool withContacts, OfPerson found, CancellationToken cancellationToken)
    {
        // One typed of them as a contact while their record was merged into somebody else's names that one (roadmap 1.29): no column says whose it is.
        found.Rows.AddRange((await CourtOrderPastValues.TypedAsContactAsync(db, RecordAccess.AllOf(order.AgencyId), record, people, cancellationToken)).Select(id => ("IndexFacts", id)));
        found.Rows.AddRange((await PastOfTheirDetailsAsync(record, people, cancellationToken)).Select(id => ("IndexFacts", id)));
        // A past value of somebody else's record that names them (roadmap 1.29) is theirs, and nobody is asked about it: it goes, whoever the detail names now.
        string[] columns = withContacts ? [.. NameRecordColumns, "RefersToNameId", "ContactNameId"] : [.. NameRecordColumns, "RefersToNameId"];
        foreach (var store in CourtOrderStoreCatalog.All.Where(s => s.Class == CourtOrderStoreClass.SourcedDetail))
        {
            var table = _tables[store.Table];
            foreach (var source in SourceColumns.SelectMany(table.Columns))
            {
                foreach (var row in await _tables.SelectAsync(table, source, [record], columns.SelectMany(table.Columns).Distinct().ToList(), cancellationToken))
                    if (row.Skip(table.KeyColumns.Count).Any(value => IsOneOf(people, value)))
                        found.Rows.Add((store.Table, CourtOrderTables.ToGuid(row[0])));
            }
        }
    }

    /// <summary>
    /// What a detail of the person's said before by a record, where it was written down while their name record was merged, by mistake, into somebody else's (roadmap 1.29):
    /// the value stands on that one's record for good, and the undoing gave them the detail back. So whose it is, is told by the detail.
    /// </summary>
    private async Task<IReadOnlyList<Guid>> PastOfTheirDetailsAsync(Guid record, IReadOnlySet<Guid> people, CancellationToken cancellationToken)
    {
        var facts = _tables["IndexFacts"];
        var said = new List<(Guid Id, Guid Detail)>();
        foreach (var source in SourceColumns)
            said.AddRange((await _tables.SelectAsync(facts, facts.Column(source), [record], [facts.Column("ItemId")], cancellationToken))
                .Where(row => row[1] is not null).Select(row => (CourtOrderTables.ToGuid(row[0]), CourtOrderTables.ToGuid(row[1]))));
        if (said.Count == 0)
            return [];
        var details = said.Select(f => f.Detail).Distinct().ToList();
        var theirs = new HashSet<Guid>();
        foreach (var store in CourtOrderStoreCatalog.All.Where(s => s.Class == CourtOrderStoreClass.SourcedDetail && s.Table != facts.Name))
        {
            var table = _tables[store.Table];
            if (NameRecordColumns.SelectMany(table.Columns).ToList() is { Count: > 0 } owners)
                theirs.UnionWith((await _tables.SelectAsync(table, table.KeyColumns[0], details, owners, cancellationToken))
                    .Where(row => row.Skip(table.KeyColumns.Count).Any(value => IsOneOf(people, value))).Select(row => CourtOrderTables.ToGuid(row[0])));
        }
        return [.. said.Where(f => theirs.Contains(f.Detail)).Select(f => f.Id)];
    }

    private static bool IsOneOf(IReadOnlySet<Guid> people, object? value) => value is not null && people.Contains(CourtOrderTables.ToGuid(value));

    /// <summary>The table of the answers the entry page filled in on a report (4.13 entry by type, E13).</summary>
    private const string FilledAnswers = "IncidentFilledAnswers";

    /// <summary>A victim's relationships, as stored, without those to the offenders of these numbers; null when they name none of them.</summary>
    private static string? WithoutOffenders(string? relationships, IReadOnlySet<int> numbers)
    {
        var all = NibrsCodeRules.Split(relationships).Select(NibrsRelationship.Parse).ToList();
        return all.Exists(r => numbers.Contains(r.OffenderSequenceNumber))
            ? NibrsCodeRules.Join(all.Where(r => !numbers.Contains(r.OffenderSequenceNumber)).Select(r => r.ToString()))
            : null;
    }

    /// <summary>
    /// What the report tells the state of them: their offender rows, with the number that a victim's relationship and a Texas line name them
    /// by; and their victim row, only where the entry as a victim goes too.
    /// </summary>
    private async Task FindSegmentsAsync(ClearedReport report, OfPerson found, CancellationToken cancellationToken)
    {
        async Task<List<(Guid Id, Guid? Name, int Number, string? Relationships, string? Type)>> RowsAsync(string name, params string[] also)
        {
            var table = _tables[name];
            return (await _tables.SelectAsync(table, table.Column("IncidentId"), [report.Incident],
                    [table.Column("NameId"), table.Column("SequenceNumber"), .. also.Select(table.Column)], cancellationToken))
                .Select(r => (CourtOrderTables.ToGuid(r[0]), r[1] is null ? (Guid?)null : CourtOrderTables.ToGuid(r[1]),
                    Convert.ToInt32(r[2], CultureInfo.InvariantCulture), r.ElementAtOrDefault(3) as string, r.ElementAtOrDefault(4) as string)).ToList();
        }

        // Again, the journal names rows, which the backup can hold as they were before somebody said whose they are.
        var offenders = await RowsAsync("IncidentOffenders");
        var gone = offenders.Where(o => (o.Name is { } name && report.People.Contains(name)) || _taken.Has("IncidentOffenders", o.Id)).ToList();
        found.Rows.AddRange(gone.Select(o => ("IncidentOffenders", o.Id)));
        // One that is somebody else now keeps its number, and what a victim was to them.
        var moved = gone.Where(o => _moves.ContainsKey(("IncidentOffenders", o.Id))).Select(o => o.Number).ToHashSet();
        var numbers = gone.Select(o => o.Number).Except(moved).ToHashSet();
        // One that names nobody is the person's when none that does is, or somebody else's. The report's unknown offender is nobody's.
        if (report.CanBeAnyOffender && gone.Count == 0)
            found.OffendersOfNobody += offenders.Count(o => o.Name is null && o.Number != IncidentOffender.UnknownSequenceNumber);

        var victims = await RowsAsync("IncidentVictims", "Relationships", "VictimType");
        var victimsGone = victims.Where(v => (report.VictimGoes && v.Name is { } name && report.People.Contains(name)) || _taken.Has("IncidentVictims", v.Id)).ToList();
        found.Rows.AddRange(victimsGone.Select(v => ("IncidentVictims", v.Id)));
        if (report.VictimGoes && victimsGone.Count == 0)
            found.VictimsOfNobody += victims.Count(v => v.Name is null && NibrsCodes.PersonVictimTypes.Contains(v.Type ?? string.Empty));
        victimsGone.RemoveAll(v => _moves.ContainsKey(("IncidentVictims", v.Id)));
        foreach (var victim in victims.Except(victimsGone))
        {
            if (WithoutOffenders(victim.Relationships, numbers) is not { } left)
                continue;
            if (_moves.TryGetValue(("IncidentVictims", victim.Id), out var move))
            {
                move.Set["Relationships"] = left;
                move.OffendersGone.UnionWith(numbers);
            }
            else
                found.Edits.Add(("IncidentVictims", victim.Id, new Dictionary<string, object?> { ["Relationships"] = left }));
        }
        // The list of what the entry page filled in (4.13 entry by type, E13) holds a victim's relationships too. Nobody chose what is left, so
        // the answer stays listed with that, and where nothing is left the row goes. One of a victim who goes to somebody else goes with them.
        if (numbers.Count > 0)
        {
            var filled = _tables[FilledAnswers];
            foreach (var row in await _tables.SelectAsync(filled, filled.Column("IncidentId"), [report.Incident],
                         [filled.Column(nameof(IncidentFilledAnswer.Answer)), filled.Column(nameof(IncidentFilledAnswer.Value))], cancellationToken))
                if (row[1] as string == FilledAnswerRules.VictimRelationships && WithoutOffenders(row[2] as string, numbers) is { } left)
                {
                    var id = CourtOrderTables.ToGuid(row[0]);
                    if (left.Length == 0)
                        found.Rows.Add((FilledAnswers, id));
                    else
                        found.Edits.Add((FilledAnswers, id, new Dictionary<string, object?> { [nameof(IncidentFilledAnswer.Value)] = left }));
                }
        }

        // What the family violence section says of whoever the suspect was (post-MVP item 7): of the person taken out, or, on a report of
        // several, perhaps of them. Nothing there says whose it is, so it goes with either. That somebody asked for an emergency order is among
        // it: a magistrate issues one against a person who was arrested (Code of Criminal Procedure art. 17.292).
        if (report.WasOffender)
        {
            var section = _tables["IncidentFamilyViolences"];
            string[] ofSuspect =
            [
                nameof(IncidentFamilyViolence.EarlierViolence), nameof(IncidentFamilyViolence.OrderRequestedBy),
                nameof(IncidentFamilyViolence.SuspectMilitary), nameof(IncidentFamilyViolence.MilitaryNoticeAtUtc),
            ];
            foreach (var row in await _tables.SelectAsync(section, section.Column("IncidentId"), [report.Incident], [.. ofSuspect.Select(section.Column)], cancellationToken))
                if (row.Skip(1).Any(v => v is not null))
                    found.Edits.Add((section.Name, CourtOrderTables.ToGuid(row[0]), ofSuspect.ToDictionary(c => c, _ => (object?)null)));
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
            else if (!row.Skip(3).Any(v => v is string { Length: > 0 }))
                continue; // it describes nobody
            else if (numbers.Contains(number))
                found.Edits.Add((texas.Name, id, new Dictionary<string, object?>(offender.ToDictionary(c => c, _ => (object?)null)) { ["OffenderSuspectedOfUsing"] = string.Empty }));
            else if (moved.Contains(number) && offender.SkipLast(1).Any(c => row[3 + 1 + Array.IndexOf(offender, c)] is string { Length: > 0 }))
                found.Edits.Add((texas.Name, id, offender.SkipLast(1).ToDictionary(c => c, _ => (object?)null)));
            // One the report says is unknown is nobody's. A number that no row has can be of an offender taken off it before, this one or another.
            else if (report.CanBeAnyOffender && number != IncidentOffender.UnknownSequenceNumber && !offenders.Exists(o => o.Number == number))
                found.OfNobodyListed++;
        }
    }

    /// <summary>
    /// The copies made of the report while the person was on it: the file of each release copy issued, whose own row stays and says that it left,
    /// and what was decided on one about the person; a copy not issued, which is discarded; and the report's rows of the blotters that carried it
    /// (their contents and what was decided on them: <see cref="TakeBlottersAsync"/>).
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

        await FindIssuedAsync(report.Incident, found, cancellationToken);
    }

    /// <summary>The record's rows of the blotters that carried it.</summary>
    private async Task FindIssuedAsync(Guid record, OfPerson found, CancellationToken cancellationToken)
    {
        var issued = _tables["IssuedPublicOutputRecords"];
        found.Rows.AddRange((await _tables.SelectAsync(issued, issued.Column("RecordId"), [record], [], cancellationToken))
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
    /// and nobody can say that the case is rid of the person while it is there. Where somebody else was arrested, the filing is against them.
    /// </summary>
    private async Task TakeFilingsOfPersonAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return; // the journal names those that went
        var cases = _casesCleared.Keys.ToList();
        var own = new List<(Guid Id, Guid Line, Guid? To)>();
        foreach (var f in await db.CaseFilings.IgnoreQueryFilters().AsNoTracking().Where(f => cases.Contains(f.CaseId))
                     .Select(f => new { f.Id, f.CaseId, f.ArrestId, f.DefendantNameId }).ToListAsync(cancellationToken))
        {
            var (line, people) = _casesCleared[f.CaseId];
            if (_taken.Has("CaseFilings", f.Id) || !people.Contains(f.DefendantNameId))
                continue;
            if (f.ArrestId is { } of && _identities.TryGetValue(of, out var identity) && identity.People.Contains(f.DefendantNameId))
                own.Add((f.Id, identity.Line.Id, SubstituteOn(identity.Line.Id)));
            else if (f.ArrestId is { } arrest && !_taken.Has("Arrests", arrest))
                Refuse(line, "A filing against the person is for an arrest that this order leaves, so they cannot be taken out of the case.",
                    (CourtOrders.CaseRecord, f.CaseId), (CourtOrders.ArrestRecord, arrest));
            else
                own.Add((f.Id, line, SubstituteOn(line)));
        }
        await GiveFilingsAsync(own, cancellationToken);
    }

    /// <summary>
    /// The packets of other filings in the cases, as they were sent, that say who the person is: every person on the report, and on an arrest or a citation it lists, stands in one by the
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
                return packet.NameRecordNumbers().Overlaps(person);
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
    /// What was sent holds the texts as they were: once one of the case or of its report is redacted, the packets of the case go, and those of any
    /// case that were sent a narrative or a file whose text is (an arrest's go with the filings of every case it is on); and of every
    /// record whose text changed the files of the copies issued; a copy that was being prepared is discarded. The stored file of a letter to a
    /// requester goes once anything typed on that letter, or on the estimate it prints, is redacted: it was drawn with the words that were taken out.
    /// </summary>
    private async Task TakeCopiesOfTextsAsync(CancellationToken cancellationToken)
    {
        var letters = RedactedIn("ReleaseLetters");
        if (letters.Count > 0)
        {
            var written = letters.Keys.ToList();
            foreach (var file in await db.ReleaseLetterFiles.IgnoreQueryFilters().AsNoTracking().Where(f => written.Contains(f.LetterId))
                         .Select(f => new { f.Id, f.LetterId }).ToListAsync(cancellationToken))
                _taken.Add("ReleaseLetterFiles", file.Id, letters[file.LetterId]);
        }

        // A statement of estimated charges prints what was typed on its estimate (the less costly way, a line's note): its file goes too.
        var estimates = RedactedIn("ReleaseFeeStatements");
        var lines = RedactedIn("ReleaseFeeLines");
        if (lines.Count > 0)
        {
            var lineIds = lines.Keys.ToList();
            foreach (var line in await db.ReleaseFeeStatements.IgnoreQueryFilters().AsNoTracking().SelectMany(s => s.Lines)
                         .Where(l => lineIds.Contains(l.Id)).Select(l => new { l.Id, l.StatementId }).ToListAsync(cancellationToken))
                estimates.TryAdd(line.StatementId, lines[line.Id]);
        }
        if (estimates.Count > 0)
        {
            var printed = estimates.Keys.ToList();
            foreach (var file in await (from letter in db.ReleaseLetters.IgnoreQueryFilters().AsNoTracking()
                                        where letter.FeeStatementId != null && printed.Contains(letter.FeeStatementId.Value)
                                        join stored in db.ReleaseLetterFiles.IgnoreQueryFilters() on letter.Id equals stored.LetterId
                                        select new { stored.Id, Estimate = letter.FeeStatementId!.Value }).ToListAsync(cancellationToken))
                _taken.Add("ReleaseLetterFiles", file.Id, estimates[file.Estimate]);
        }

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
        await TakePacketsAsync(await PacketsHoldingAsync(RedactedIn("Narratives"), cancellationToken), cancellationToken);
        await TakePacketsAsync(await PacketsListingAsync(RedactedIn(AttachmentStore), cancellationToken), cancellationToken);

        var ids = redacted.Keys.ToList();
        foreach (var copy in await db.ReleaseCopies.IgnoreQueryFilters().AsNoTracking().Where(c => ids.Contains(c.RecordId) && c.Status == ReleaseCopies.Draft)
                     .Select(c => new { c.Id, c.RecordId }).ToListAsync(cancellationToken))
            if (!_taken.Has("ReleaseCopies", copy.Id) && !_edits.Exists(e => e.Table == "ReleaseCopies" && e.Id == copy.Id))
                Edit("ReleaseCopies", copy.Id, redacted[copy.RecordId], Discarding());
        foreach (var file in await FilesOfCopiesAsync(ids, cancellationToken))
            _taken.Add("ReleaseCopyFiles", file.Id, redacted[file.RecordId]);
    }

    /// <summary>
    /// The kept prints of an arrest's affidavits (post-MVP item 12, PR 2) hold the statement and the accused as they were: the prints of one whose
    /// statement is redacted go, and so do all of an arrest that a person is taken off. The affidavit's row stays, sworn or not, without its print.
    /// </summary>
    private async Task TakeAffidavitPrintsAsync(CancellationToken cancellationToken)
    {
        var statements = RedactedIn("Narratives");
        var arrests = _identities.Values.Where(i => i.Table == "Arrests").ToDictionary(i => i.Record, i => i.Line.Id);
        if (statements.Count == 0 && arrests.Count == 0)
            return;
        var (narrativeIds, arrestIds) = (statements.Keys.ToList(), arrests.Keys.ToList());
        var prints = await (from file in db.ArrestAffidavitFiles.IgnoreQueryFilters().AsNoTracking()
                            join affidavit in db.ArrestAffidavits.IgnoreQueryFilters() on file.AffidavitId equals affidavit.Id
                            where narrativeIds.Contains(affidavit.NarrativeId) || arrestIds.Contains(affidavit.ArrestId)
                            select new { file.Id, affidavit.NarrativeId, affidavit.ArrestId }).ToListAsync(cancellationToken);
        foreach (var print in prints.Where(p => !_taken.Has("ArrestAffidavitFiles", p.Id)))
            _taken.Add("ArrestAffidavitFiles", print.Id, statements.TryGetValue(print.NarrativeId, out var line) ? line : arrests[print.ArrestId]);
    }

    private Dictionary<Guid, Guid> RedactedIn(string table) =>
        _edits.Where(e => e.IsRedaction && e.Table == table).GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First().Line);

    /// <summary>The packets, as they were sent, of the disclosures that sent one of <paramref name="narratives"/> (each with its line).</summary>
    private async Task<List<(Guid Id, Guid Line)>> PacketsHoldingAsync(IReadOnlyDictionary<Guid, Guid> narratives, CancellationToken cancellationToken)
    {
        if (narratives.Count == 0)
            return [];
        var ids = narratives.Keys.ToList();
        var sent = await db.CaseFilings.IgnoreQueryFilters().AsNoTracking()
            .SelectMany(f => f.DisclosedItems)
            .Where(i => i.ItemType == CaseFilings.NarrativeItem && ids.Contains(i.ItemId))
            .Select(i => new { i.FilingId, i.DisclosureNumber, i.ItemId }).ToListAsync(cancellationToken);
        var filings = sent.Select(i => i.FilingId).Distinct().ToList();
        return (await db.CaseFilingPackets.IgnoreQueryFilters().AsNoTracking().Where(p => filings.Contains(p.FilingId))
                .Select(p => new { p.Id, p.FilingId, p.DisclosureNumber }).ToListAsync(cancellationToken))
            .Select(p => (p.Id, Item: sent.Find(i => i.FilingId == p.FilingId && i.DisclosureNumber == p.DisclosureNumber)))
            .Where(p => p.Item is not null).Select(p => (p.Id, narratives[p.Item!.ItemId])).ToList();
    }

    private async Task<List<(Guid Id, Guid RecordId)>> FilesOfCopiesAsync(List<Guid> records, CancellationToken cancellationToken) =>
        (await (from copy in db.ReleaseCopies.IgnoreQueryFilters().AsNoTracking()
                where records.Contains(copy.RecordId)
                join file in db.ReleaseCopyFiles.IgnoreQueryFilters() on copy.Id equals file.CopyId
                select new { file.Id, copy.RecordId }).ToListAsync(cancellationToken)).Select(f => (f.Id, f.RecordId)).ToList();

    /// <summary>The records a person is taken out of, each with its line.</summary>
    private IEnumerable<(string Table, Guid Id, Guid Line)> Cleared() =>
        _reportsCleared.Values.Select(r => ("Incidents", r.Incident, r.Line)).Concat(_casesCleared.Select(c => ("Cases", c.Key, c.Value.Line)))
            .Concat(_identities.Values.Select(i => (i.Table, i.Record, i.Line.Id))).Concat(_ownersEmptied.Select(o => (o.Value.Table, o.Key, o.Value.Line)))
            .DistinctBy(c => c.Item2);

    /// <summary>
    /// Every row of the cleared records, for the outbox: an event from before the order tells of the person, or of a text as it was,
    /// whichever row it is of.
    /// </summary>
    private async Task FindRowsClearedAsync(CancellationToken cancellationToken)
    {
        var except = new CourtOrderRows();
        foreach (var (type, id) in order.Kept)
            if (FindTableOf(type) is { } table)
                except.Add(table, id, Guid.Empty);
        foreach (var (id, row) in await CourtOrderTrail.RowsOfAsync(_walk,
                     Cleared(), except, cancellationToken))
            _rowsCleared.TryAdd(id, row);
    }

    /// <summary>
    /// The files on the cleared reports and cases (the specification, <c>Attachments</c>): somebody opens each and says whether it goes, and the
    /// order waits for it as for a text. A file that goes takes its title and its description with it, and, where it was sent to a prosecutor
    /// (roadmap 1.8, D26), what the filing says of it and the packets that list it.
    /// </summary>
    private async Task DecideFilesAsync(CancellationToken cancellationToken)
    {
        if (order.Again)
            return; // the journal names those that went
        var decided = await ReviewsAsync(cancellationToken);
        var going = new Dictionary<Guid, Guid>();
        foreach (var file in await FilesOnClearedAsync(hold: !order.OnlyLook, cancellationToken))
        {
            var review = decided.GetValueOrDefault(CourtOrderTextReview.IdOf(order.OrderId, AttachmentStore, file.Id, FileField));
            var reviewed = review is { Decision: CourtOrderTexts.KeepFile or CourtOrderTexts.DeleteFile } && review.Answers(order.ScopeVersion, file.Digest);
            if (reviewed && review!.Decision == CourtOrderTexts.DeleteFile)
                going[file.Id] = file.Line;
            _fileDecisions.Add(new CourtOrderText(
                file.Line, AttachmentStore, file.Id, FileField, file.Name, file.Digest, MaxLength: null, CanRedact: false, CanDeleteRequest: false,
                [file.Owner], AlsoOn: [], reviewed, IsFile: true, file.IsRemoved));
        }
        await TakePacketsAsync(await PacketsListingAsync(going, cancellationToken), cancellationToken);
        await _walk.FollowAsync(_taken, going.Select(f => (AttachmentStore, f.Key, f.Value)), null, Follows, cancellationToken);
    }

    /// <summary>
    /// The packets, as they were sent, that list one of <paramref name="files"/>, booking photos among them (each with the line it goes with): a packet holds what the file
    /// was called. One that cannot be read may list it. A file is listed only by the packets of a filing that sent it.
    /// </summary>
    private async Task<List<(Guid Id, Guid Line)>> PacketsListingAsync(IReadOnlyDictionary<Guid, Guid> files, CancellationToken cancellationToken)
    {
        if (files.Count == 0)
            return [];
        var ids = files.Keys.ToList();
        var filings = (await db.CaseFilings.IgnoreQueryFilters().AsNoTracking()
                .SelectMany(f => f.DisclosedItems)
                .Where(i => (i.ItemType == CaseFilings.AttachmentItem || i.ItemType == CaseFilings.PhotoItem) && ids.Contains(i.ItemId))
                .Select(i => new { i.FilingId, i.ItemId }).ToListAsync(cancellationToken))
            .GroupBy(i => i.FilingId).ToDictionary(g => g.Key, g => files[g.First().ItemId]);
        var filingIds = filings.Keys.ToList();
        return (await db.CaseFilingPackets.IgnoreQueryFilters().AsNoTracking().Where(p => filingIds.Contains(p.FilingId))
                .Select(p => new { p.Id, p.FilingId, p.Content }).ToListAsync(cancellationToken))
            .Where(p => ReadPacket(p.Content) is not { } packet || packet.Attachments?.Any(a => files.ContainsKey(a.Id)) == true)
            .Select(p => (p.Id, filings[p.FilingId])).ToList();
    }

    /// <summary>A stored packet; null for one that cannot be read, which may then hold anything.</summary>
    private static FilingPacket? ReadPacket(string content)
    {
        try
        {
            return FilingPacket.Deserialize(content);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private const string AttachmentStore = "Attachments";
    private const string FileField = nameof(Attachment.StorageKey);

    private async Task<List<(Guid Id, Guid Line, (string Table, Guid Id) Owner, string Name, string Digest, bool IsRemoved)>> FilesOnClearedAsync(
        bool hold, CancellationToken cancellationToken)
    {
        var owners = Cleared().ToDictionary(o => o.Id);
        var table = _tables[AttachmentStore];
        return (await _tables.SelectAsync(table, table.Column(nameof(Attachment.OwnerId)), owners.Keys,
                [table.Column(nameof(Attachment.OwnerId)), nameof(Attachment.RemovedAtUtc), nameof(Attachment.OriginalFileName), nameof(Attachment.Sha256), FileField], cancellationToken, forUpdate: hold))
            .Select(row =>
            {
                var owner = owners[CourtOrderTables.ToGuid(row[^5])];
                return (CourtOrderTables.ToGuid(row[0]), owner.Line, (owner.Table, owner.Id), row[^3] as string ?? string.Empty,
                    CourtOrderTexts.DigestOfFile(row[^1] as string ?? string.Empty, row[^2] as string ?? string.Empty), row[^4] is not null);
            }).ToList();
    }

    /// <summary>
    /// The records whose texts tell of what the cleared ones do (D23): themselves, and what is joined to them, as if they were removed. A
    /// protection order is the court's word about its parties, and says it of whom it says it: only one that named the wrong person too is read.
    /// </summary>
    private async Task<List<(string Table, Guid Id, Guid Line)>> JoinedToClearedAsync(CancellationToken cancellationToken)
    {
        var joined = Cleared().ToList();
        if (joined.Count == 0)
            return joined;
        var lines = joined.ToDictionary(j => j.Id, j => j.Line);
        foreach (var (filing, line) in _filingsMoved)
            lines.TryAdd(filing, line);
        foreach (var (name, by, of, to) in new[]
                 {
                     ("IncidentArrestLinks", "IncidentId", "Arrests", "ArrestId"), ("Arrests", "PrimaryIncidentId", "Arrests", null),
                     ("IncidentCitationLinks", "IncidentId", "Citations", "CitationId"),
                     ("Warrants", "IncidentId", "Warrants", null), ("Warrants", "CaseId", "Warrants", null),
                     ("FieldContactLinks", "RecordId", "FieldContacts", "FieldContactId"),
                     ("IncidentArrestLinks", "ArrestId", "Incidents", "IncidentId"), ("Arrests", "Id", "Incidents", "PrimaryIncidentId"),
                     ("IncidentCitationLinks", "CitationId", "Incidents", "IncidentId"), ("Warrants", "CitationId", "Warrants", null),
                     ("WarrantServices", "ArrestId", "Warrants", "WarrantId"), ("CaseFilings", "Id", "CaseFilings", null), ("CaseFilings", "Id", "Cases", "CaseId"),
                     // What was learned from the record and typed beside a vehicle or a place (PR 10d).
                     ("VehicleStatusEntries", "SourceOwnerId", "VehicleStatusEntries", null), ("PremiseNotes", "SourceOwnerId", "PremiseNotes", null),
                 })
        {
            var table = _tables[name];
            foreach (var row in await _tables.SelectAsync(table, table.Column(by), lines.Keys, [table.Column(by), table.Column(to ?? table.KeyColumns[0])], cancellationToken))
                if (row[^1] is { } id)
                    joined.Add((of, CourtOrderTables.ToGuid(id), lines[CourtOrderTables.ToGuid(row[^2])]));
        }
        joined.AddRange(_edits.Where(e => e.Table == "ProtectionOrders").Select(e => (e.Table, e.Id, e.Line)));
        return joined.Where(j => !_taken.Has(j.Table, j.Id)).DistinctBy(j => (j.Table, j.Id)).ToList();
    }

    /// <summary>Asks again, before the commit, all that says a person is on a cleared record: what it finds now was written while the order was carried out.</summary>
    private async Task<bool> IsPersonThereAsync(CancellationToken cancellationToken)
    {
        foreach (var report in _reportsCleared.Values)
            if ((await FindOnReportAsync(report, cancellationToken)).Any
                || (!order.Again && (await ConcernedAsync(report.Incident, report.People, cancellationToken)).Exists(IsLeftWithThem)))
                return true;
        if (await IsIdentityThereAsync(cancellationToken))
            return true;
        var prepared = _tables["PreparedPublicOutputs"];
        if ((await _tables.SearchAsync(prepared, prepared.Column(nameof(PreparedPublicOutput.ContentJson)), null,
                _reportsCleared.Keys.Concat(OfAnother().Select(i => i.Record)).ToList(), cancellationToken)).Count > 0)
            return true;
        if (order.Again)
            return false;
        var cases = _casesCleared.Keys.ToList();
        var filings = await db.CaseFilings.IgnoreQueryFilters().AsNoTracking().Where(f => cases.Contains(f.CaseId))
            .Select(f => new { f.CaseId, f.DefendantNameId }).ToListAsync(cancellationToken);
        if (filings.Exists(f => _casesCleared[f.CaseId].People.Contains(f.DefendantNameId)) || (await PacketsNamingAsync(cancellationToken)).Count > 0)
            return true;
        // Nor was one of the files that went sent to a prosecutor meanwhile.
        var went = _fileDecisions.Where(f => _taken.Has(AttachmentStore, f.RowId)).ToDictionary(f => f.RowId, f => f.LineId);
        if ((await PacketsListingAsync(went, cancellationToken)).Exists(p => !_taken.Has("CaseFilingPackets", p.Id)))
            return true;
        var kept = _fileDecisions.Where(f => !_taken.Has(AttachmentStore, f.RowId)).ToDictionary(f => f.RowId, f => f.Digest);
        return (await FilesOnClearedAsync(hold: false, cancellationToken)).Exists(f => kept.GetValueOrDefault(f.Id) != f.Digest);
    }
}
