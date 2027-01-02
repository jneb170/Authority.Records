using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Involvements.Queries.GetReportPersons;
using Modules.Records.Application.Printing;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Reports.Outputs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>How somebody on the records of an inspection order stands on the copy for a person who is not a criminal justice agency (3.3, B12 (2)).</summary>
internal enum PrivateCopyStanding
{
    /// <summary>Not on the paper at all, neither listed nor counted, and withheld wherever a text names them.</summary>
    LeftOut = 0,

    /// <summary>A victim the law keeps from the public without their asking: "Victim", and no name.</summary>
    Victim,

    /// <summary>A victim under a pseudonym, which stands for their name.</summary>
    Pseudonym,

    /// <summary>An adult: the role and the name, and nothing else.</summary>
    Named,

    /// <summary>Whose record it is.</summary>
    Subject,
}

/// <summary>A person on a report as the paper gives them: the role, and a name, a pseudonym or nothing.</summary>
internal sealed record PrivateCopyPerson(string Role, string? Name);

/// <summary>
/// Who may be named on the copy of a sealed record for somebody who is not a criminal justice agency (roadmap 1.20 PR 7c-2; 3.3 D19, B12 (2)), and what is withheld of
/// everybody else in its texts. Decided once for the whole order, since a text can be on two of its records: every line is about the same person, and somebody who
/// is left out of one record is left out of all. Read to decide, whatever the custodian can open: from the records on the order, every report they are on or were
/// made on, the other arrests, citations and field contacts of those reports, and whatever else shares a narrative with one; deleted, closed and taken off
/// ones too, because a text still names who was on them.
/// </summary>
internal sealed partial class CourtOrderPrivateCopyPeople
{
    /// <summary>What a victim whom the law keeps from the public is called, in a table and in a text.</summary>
    public const string VictimLabel = "Victim";

    /// <summary>What somebody is called whose role is one that the agency added.</summary>
    private const string AnyRoleLabel = "Person";

    /// <summary>The role of a child's relative: who the child is follows from them.</summary>
    private const string ParentRole = "ParentGuardian";

    private readonly IReadOnlyDictionary<Guid, Guid> _survivorOf;
    private readonly IReadOnlyDictionary<Guid, PrivateCopyStanding> _standings;
    private readonly IReadOnlyDictionary<Guid, string> _pseudonyms;
    private readonly IReadOnlyDictionary<Guid, ReleaseDecideReads.NameFacts> _names;
    private readonly ILookup<Guid, (Guid Person, string? Role, string Label)> _onRecord;
    private readonly IReadOnlyList<DateTime?> _births;
    private readonly ILookup<Guid, (DateTime? On, int? Low, int? High)> _subjectOn;
    private readonly ILookup<Guid, string?> _subjectAges;

    private CourtOrderPrivateCopyPeople(
        Guid subject, ReleaseProtections protections, IReadOnlyDictionary<Guid, Guid> survivorOf, IReadOnlyDictionary<Guid, PrivateCopyStanding> standings,
        IReadOnlyDictionary<Guid, string> pseudonyms, IReadOnlyDictionary<Guid, ReleaseDecideReads.NameFacts> names,
        ILookup<Guid, (Guid Person, string? Role, string Label)> onRecord, IReadOnlyList<DateTime?> births, ILookup<Guid, (DateTime? On, int? Low, int? High)> subjectOn,
        ILookup<Guid, string?> subjectAges)
    {
        (Subject, Protections, _survivorOf, _standings, _pseudonyms, _names, _onRecord) = (subject, protections, survivorOf, standings, pseudonyms, names, onRecord);
        (_births, _subjectOn, _subjectAges) = (births, subjectOn, subjectAges);
    }

    /// <summary>The name record of the person every line is about, after merges.</summary>
    public Guid Subject { get; }

    /// <summary>The person's name as their name record has it now, which is how a custodian picked them.</summary>
    public string? SubjectName => PrintedName(_names[Subject]);

    public DateTime? SubjectBirth => _names[Subject].DateOfBirth;

    /// <summary>
    /// Whether the person was, or can have been, under <paramref name="age"/> on one of their own records, by every date of birth there is of them and by the age that was
    /// entered on it for the crime report, and where there is no birth by how old they looked on it. It marks the paper as a juvenile's, for them and for nobody else on the record.
    /// </summary>
    /// <param name="on">The days the record says it was. One that is not known settles nothing.</param>
    public bool SubjectMayBeUnder(int age, Guid recordId, IReadOnlyCollection<DateTime?> on)
    {
        if (_subjectAges[recordId].Any(said => ExportJuveniles.ReportedAgeUnder(said, age)))
            return true;
        var seen = _subjectOn[recordId].ToList();
        var days = on.Concat(seen.Where(x => x.On is not null).Select(x => x.On)).ToList();
        return _births.Any(b => b is not null) || seen.Count == 0
            ? !ReleaseProtections.WasOfAge(_births, days, null, null, age)
            : seen.Any(x => !ReleaseProtections.WasOfAge(_births, days, x.Low, x.High, age));
    }

    /// <summary>What a text withholds, whoever answered what of it.</summary>
    public ReleaseProtections Protections { get; }

    public PrivateCopyStanding StandingOf(Guid nameId) => _standings.GetValueOrDefault(PersonOf(nameId));

    private Guid PersonOf(Guid nameId) => _survivorOf.GetValueOrDefault(nameId, nameId);

    /// <summary>
    /// The people on a report now, by role and then by name: nothing says that somebody is missing, and the order they were put on it in does not either. A victim whose
    /// name is withheld, or who has a pseudonym, is there as a victim alone, whatever else they are on the report. One whose name is withheld is one line however
    /// many such roles they have: with no name to tie them together, two lines would read as two people.
    /// </summary>
    public IReadOnlyList<PrivateCopyPerson> On(Guid recordId) => _onRecord[recordId]
        .DistinctBy(x => (x.Person, StandingOf(x.Person) == PrivateCopyStanding.Victim && IsVictimsRole(x.Role) ? VictimLabel : x.Label))
        .Select(x => StandingOf(x.Person) switch
        {
            PrivateCopyStanding.Subject or PrivateCopyStanding.Named when _names.GetValueOrDefault(x.Person) is { } name && PrintedName(name) is { } printed =>
                new PrivateCopyPerson(x.Label, printed),
            PrivateCopyStanding.Pseudonym when IsVictimsRole(x.Role) => new PrivateCopyPerson(x.Label, _pseudonyms.GetValueOrDefault(x.Person)),
            PrivateCopyStanding.Victim when IsVictimsRole(x.Role) => new PrivateCopyPerson(VictimLabel, null),
            _ => null,
        })
        .OfType<PrivateCopyPerson>().OrderBy(x => x.Role, StringComparer.Ordinal).ThenBy(x => x.Name, StringComparer.Ordinal).ToList();

    /// <summary>
    /// A name for the paper, without what somebody typed beside it: a note in brackets ("Maria (mother of the victim)"), a telephone number, a date or an e-mail address.
    /// Null where that was all there was. A business is called what it is called.
    /// </summary>
    private static string? PrintedName(ReleaseDecideReads.NameFacts name)
    {
        if (name.NameType == NameTypes.Business)
            return name.LastOrBusinessName;
        var (last, first, middle) = (NameAlone(name.LastOrBusinessName), NameAlone(name.FirstName), NameAlone(name.MiddleName));
        return last.Length > 0 ? GetReportPersonsHandler.DisplayName(name.NameType, last, first, middle) : first.Length > 0 ? first : null;
    }

    private static string NameAlone(string? part) => string.Join(' ', InBrackets().Replace(part ?? string.Empty, " ")
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(word => !word.Contains('@') && word.Count(char.IsDigit) < 2)).Trim(' ', ',', ';', '-');

    [GeneratedRegex(@"\([^)]*\)?|\[[^\]]*\]?")]
    private static partial Regex InBrackets();

    /// <summary>
    /// A role that says somebody was a victim, or that can: a dead or a missing person of such an offense is one, and what a role an agency added says is not known.
    /// </summary>
    private static bool IsVictimsRole(string? role) =>
        role is null || SaysVictim(role) || !(VictimPseudonyms.NonOffenderRoles.Contains(role) || FamilyViolenceCall.IsSuspectRole(role));

    /// <summary>A role that says that they were the victim. "Involved", or one an agency added, leaves open who was.</summary>
    private static bool SaysVictim(string? role) => FamilyViolenceCall.IsVictimRole(role) || role is "Deceased" or "MissingPerson";

    /// <summary>Somebody on one of the records: when they were on it, and how old somebody thought they were.</summary>
    private sealed record Appearance(Guid NameId, IReadOnlyList<DateTime?> On, int? EstimatedLow, int? EstimatedHigh);

    /// <summary>What one of the records says of somebody by itself, beside their name record: the copy it made of them, or what was typed.</summary>
    /// <param name="NameId">Whose it is; null where nothing says so.</param>
    /// <param name="IsCertain">
    /// The name record is the one it was made from. Otherwise it is whomever the record names now, and moving the record to another person leaves it as it was.
    /// </param>
    /// <param name="Said">When they were on that record, and how old somebody thought they were.</param>
    private sealed record Description(Guid? NameId, bool IsCertain, Guid RecordId, ReleaseProtections.PersonFacts Facts, Appearance? Said = null);

    /// <summary>Reads who is on the order's records and decides each of them, or refuses the copy.</summary>
    /// <param name="records">Of <see cref="LinesOf"/> the order.</param>
    /// <exception cref="DomainException">
    /// <see cref="CourtOrders.InspectionPersonCode"/> until every line is said to be the same person's and is theirs; <see cref="CourtOrders.InspectionProtectedCode"/>
    /// where nobody can say whom the law keeps out of the paper.
    /// </exception>
    public static async Task<CourtOrderPrivateCopyPeople> ReadAsync(
        IApplicationDbContext db, CourtOrder order, CourtOrderPrivateCopyRecords records, CourtOrderSettings settings, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var lines = LinesOf(order);
        if (lines.Count == 0)
            throw new DomainException(CourtOrders.InspectionPersonCode, "No record is left on this order.");
        if (lines.Any(l => l.PersonNameId is null))
            throw new DomainException(CourtOrders.InspectionPersonCode,
                "Say whose record each line is. A copy for somebody who is not a criminal justice agency leaves out every other juvenile, so it has to be known who "
                + "the record is about.");

        // ---- Everybody a record names, or named ----
        var (all, contacts) = (records.All.ToList(), records.Contacts.ToList());
        var entries = await db.NameInvolvements.AsNoTracking().ReadToDecide(access).Where(x => all.Contains(x.OwnerId))
            .Select(x => new
            {
                x.Id, x.OwnerId, x.NameId, x.RoleId, x.InvolvedOn, x.EstimatedAgeLow, x.EstimatedAgeHigh, x.Snapshot,
                IsOn = x.UnlinkedAtUtc == null && !x.IsDeleted,
            }).ToListAsync(cancellationToken);
        var seen = await db.FieldContacts.AsNoTracking().ReadToDecide(access).Where(c => contacts.Contains(c.Id))
            .SelectMany(c => c.Persons, (c, person) => new { c.Id, Person = person })
            .Select(x => new { x.Id, x.Person.NameId, x.Person.EstimatedAgeLow, x.Person.EstimatedAgeHigh, x.Person.Snapshot })
            .ToListAsync(cancellationToken);
        var roleIds = entries.Select(x => x.RoleId).Distinct().ToList();
        // Reference data: a deleted role still says which it was.
        var roles = await db.PicklistItems.AsNoTracking().IgnoreQueryFilters([QueryFilterNames.SoftDelete]).Where(x => roleIds.Contains(x.Id))
            .Select(x => new { x.Id, x.Value }).ToDictionaryAsync(x => x.Id, cancellationToken);
        string? RoleOf(Guid roleId) => roles.GetValueOrDefault(roleId)?.Value;
        // What an agency calls a role can say whose relative somebody is ("Foster parent"), and so that a child is on the report: one that it added, and one of the built-in
        // ones that it renamed. So the built-in word is printed, and never the agency's.
        var builtIn = PicklistDefaults.For(PicklistTypes.NameInvolvementRole, settings.State).ToDictionary(x => x.Value, x => x.Label, StringComparer.Ordinal);
        string LabelOf(Guid roleId) => builtIn.GetValueOrDefault(RoleOf(roleId) ?? string.Empty) ?? AnyRoleLabel;

        var reportIds = records.Reports.Keys.ToList();
        var arrestIds = records.Arrests.Keys.ToList();
        var citationIds = records.Citations.Keys.ToList();
        var copies = (await ReleaseDecideReads.ArrestSnapshotsAsync(db, access, arrestIds, cancellationToken))
            .Concat(await ReleaseDecideReads.CitationSnapshotsAsync(db, access, citationIds, cancellationToken)).ToDictionary(x => x.Key, x => x.Value);
        // The victims and offenders of the crime report, a filing's defendant, and whoever drove or owned a vehicle or an item: each by its own link.
        var linked = await CourtOrderNameFieldReading.NamesOnAsync(db, all, cancellationToken);
        foreach (var (recordId, nameId, _) in records.NamedBeside)
            if (linked.TryGetValue(recordId, out var there))
                there.Add(nameId);
        var pseudonyms = await db.VictimPseudonyms.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && reportIds.Contains(x.OwnerId) && x.WithdrawnAtUtc == null)
            .Select(x => new { x.InvolvementId, x.NameId, x.Pseudonym }).ToListAsync(cancellationToken);
        // The number of the name record that the copy on an entry was made from.
        var madeFrom = entries.Select(x => x.Snapshot).Concat(seen.Select(x => x.Snapshot)).OfType<ReportPersonSnapshot>().Select(s => s.SourceNameRecordNumber)
            .Where(number => number != 0).Distinct().ToList();
        var sources = await db.Names.AsNoTracking().ReadToDecide(access).Where(n => madeFrom.Contains(n.RecordNumber)).Select(n => new { n.RecordNumber, n.Id })
            .ToDictionaryAsync(n => n.RecordNumber, n => n.Id, cancellationToken);
        var (hidden, nobodyKnows) = await HiddenByOrdersAsync(db, access, order, records, cancellationToken);
        if (nobodyKnows)
            throw new DomainException(CourtOrders.InspectionProtectedCode,
                "A report linked to these records is under an order of nondisclosure that no longer says whom it protects, so no copy can be made for somebody "
                + "who is not a criminal justice agency.");

        var nameIds = entries.Select(x => x.NameId).Concat(seen.Select(x => x.NameId).OfType<Guid>()).Concat(linked.Values.SelectMany(x => x))
            .Concat(copies.Values.Select(c => c.SourceNameId).OfType<Guid>()).Concat(records.NamedOnRecords)
            .Concat(pseudonyms.Select(x => x.NameId)).Concat(hidden).Concat(sources.Values).Concat(records.OnPapers.Select(x => x.NameId))
            .Concat(lines.Select(l => l.PersonNameId!.Value)).Distinct().ToList();
        var (names, survivorOf) = await ReleaseDecideReads.NamesAsync(db, access, nameIds, cancellationToken);
        Guid Person(Guid nameId) => survivorOf.GetValueOrDefault(nameId, nameId);

        // ---- Whose the records are ----
        var said = lines.Select(l => Person(l.PersonNameId!.Value)).Distinct().ToList();
        if (said.Count > 1)
            throw new DomainException(CourtOrders.InspectionPersonCode,
                "The lines of this order are about different people. A copy for somebody who is not a criminal justice agency is about one: what is the one's own "
                + "is another juvenile's to the other. Log an order for each of them.");
        var subject = said[0];
        if (names.GetValueOrDefault(subject) is not { } own || own.NameType == NameTypes.Business)
            throw NotTheirs();
        foreach (var line in lines)
            if (!records.PeopleOf(line, entries.Where(x => x.IsOn).Select(x => (x.OwnerId, x.NameId)).ToList()).Select(Person).Contains(subject))
                throw NotTheirs();

        // ---- What the records themselves say of somebody ----
        var copyOf = copies.ToDictionary(c => c.Key, c => c.Value.SourceNameId ?? records.NameOn(c.Key));
        Description Copied(ReportPersonSnapshot s, Guid? linkedTo, Guid recordId, Appearance said)
        {
            var isCertain = sources.TryGetValue(s.SourceNameRecordNumber, out var source);
            return new Description(isCertain ? source : linkedTo, isCertain, recordId, new ReleaseProtections.PersonFacts(
                [(s.NameType, s.LastOrBusinessName, s.FirstName, s.MiddleName)], [s.DateOfBirth], [s.Phone], s.Address is { } address ? [address] : [], []), said);
        }
        var descriptions = entries.Where(x => x.Snapshot is not null)
            .Select(x => Copied(x.Snapshot!, x.NameId, x.OwnerId,
                new Appearance(x.NameId, [x.InvolvedOn?.Date, .. records.DatesOf(x.OwnerId)], x.EstimatedAgeLow, x.EstimatedAgeHigh)))
            .Concat(seen.Where(x => x.Snapshot is not null)
                .Select(x => Copied(x.Snapshot!, x.NameId, x.Id, new Appearance(x.NameId ?? Guid.Empty, records.DatesOf(x.Id), x.EstimatedAgeLow, x.EstimatedAgeHigh))))
            .Concat(copies.Select(c => new Description(copyOf[c.Key], c.Value.SourceNameId is not null, c.Key, new ReleaseProtections.PersonFacts(
                [(c.Value.NameType, c.Value.LastOrBusinessName, c.Value.FirstName, c.Value.MiddleName)], [c.Value.DateOfBirth], [.. c.Value.Phones], c.Value.Addresses,
                c.Value.LocationIds))))
            .Concat(records.OnPapers.Select(x => new Description(
                x.NameId, true, x.RecordId, new ReleaseProtections.PersonFacts(x.As is { } name ? [name] : [], [x.Born], x.Phones, x.Places, []))))
            .ToList();
        // What an entry gave of somebody who was on file already waits for whoever looks after the names: the number of a licence that an officer typed is in no name record till
        // then, and can be in the narrative. A birth or a first name that was turned down is not theirs.
        var allNames = names.Keys.ToList();
        var waiting = (await db.NameProposedUpdates.AsNoTracking().Where(x => allNames.Contains(x.NameId)).Select(x => new { x.NameId, x.Status, x.Values })
            .ToListAsync(cancellationToken)).ToLookup(x => Person(x.NameId));
        ReleaseProtections.PersonFacts Waiting(Guid person)
        {
            var open = waiting[person].Where(x => x.Status == NameProposedUpdateStatuses.Pending).Select(x => x.Values).ToList();
            return new ReleaseProtections.PersonFacts(
                open.Where(v => v.FirstName is not null || v.MiddleName is not null).Select(v => ((string?)names[person].NameType, (string?)names[person].LastOrBusinessName,
                    v.FirstName ?? names[person].FirstName, v.MiddleName ?? names[person].MiddleName)).ToList(),
                open.Select(v => v.DateOfBirth).ToList(), waiting[person].SelectMany(x => new[] { x.Values.PrimaryPhone, x.Values.WorkPhone, x.Values.OtherPhone }).ToList(), [], []);
        }
        static ReleaseProtections.PersonFacts Recorded(ReleaseDecideReads.NameFacts name) => new(
            [(name.NameType, name.LastOrBusinessName, name.FirstName, name.MiddleName), .. name.Aliases.Select(a => ((string?)name.NameType, (string?)a.Last, a.First, a.Middle))],
            [name.DateOfBirth, .. name.OtherDatesOfBirth.Select(d => (DateTime?)d)], name.Phones, [], name.AddressLocationIds);
        // By whose it is; under no id, what nobody can say that of.
        var theirs = descriptions.ToLookup(d =>
            d.NameId is { } id && names.TryGetValue(Person(id), out var name) && (d.IsCertain || Recorded(name).CanBe(d.Facts)) ? Person(id) : Guid.Empty);
        var facts = names.Keys.Select(Person).Distinct().Where(names.ContainsKey).ToDictionary(person => person, person =>
            theirs[person].Aggregate(Recorded(names[person]).And(Waiting(person)), (all, more) => all.And(more.Facts)));

        // ---- When each of them was on a record, and how old they were ----
        var appearances = new List<Appearance>();
        appearances.AddRange(entries.Select(x => new Appearance(x.NameId, [x.InvolvedOn?.Date, .. records.DatesOf(x.OwnerId)], x.EstimatedAgeLow, x.EstimatedAgeHigh)));
        appearances.AddRange(seen.Where(x => x.NameId is not null)
            .Select(x => new Appearance(x.NameId!.Value, records.DatesOf(x.Id), x.EstimatedAgeLow, x.EstimatedAgeHigh)));
        // Somebody whom an entry lists on the record is judged by it: it can give a day that the record does not.
        var listed = entries.Select(x => (x.OwnerId, Person(x.NameId))).ToHashSet();
        appearances.AddRange(linked.SelectMany(on => on.Value.Where(name => !listed.Contains((on.Key, Person(name))))
            .Select(name => new Appearance(name, records.DatesOf(on.Key), null, null))));
        appearances.AddRange(theirs.Where(of => of.Key != Guid.Empty).SelectMany(of => of.Where(d => !listed.Contains((d.RecordId, of.Key)))
            .Select(d => new Appearance(of.Key, d.Said?.On ?? records.DatesOf(d.RecordId), null, null))));
        var appearancesOf = appearances.ToLookup(x => Person(x.NameId));

        // ---- Each of them ----
        var adultAge = Math.Max(settings.State.ChildVictimAge, settings.AdultCriminalAge);
        // On a record now. What was taken off one is still withheld where a text says it, and shows on none.
        var isOn = entries.Where(x => x.IsOn).Select(x => x.NameId).Concat(seen.Select(x => x.NameId).OfType<Guid>()).Concat(records.NamedOnRecords)
            .Select(Person).ToHashSet();
        var parents = entries.Where(x => RoleOf(x.RoleId) == ParentRole).Select(x => Person(x.NameId)).ToHashSet();
        var (closed, closedRecords) = await ClosedPeopleAsync(db, records, copyOf, names.Keys.ToList(), cancellationToken);
        closed.UnionWith(hidden);
        var closedPeople = closed.Select(Person).ToHashSet();
        var saidUnderAge = records.SaidUnder(adultAge).Select(Person).ToHashSet();
        bool IsBusiness(Guid person) => ReleaseProtections.IsBusinessOnly(null, names[person]) && facts[person].Names.All(n => n.NameType == NameTypes.Business);
        bool WasAdult(Guid person) => !saidUnderAge.Contains(person) && WasOfAge(facts[person].Births, appearancesOf[person].ToList(), adultAge);

        // Whoever only took a piece of evidence away and is somebody the records know is judged as them; of anybody else nothing is known, their age neither.
        var relatives = records.Relatives;
        var tookEvidence = records.TookEvidence.Select(x => x.Person).Where(p => !facts.Values.Any(p.IsNameOf)).ToList();
        // Left out for what they are, and not only for being on none of the records now: whoever is like them leads to them.
        bool IsKept(Guid person) => closedPeople.Contains(person) || parents.Contains(person) || relatives.Any(r => r.IsNameOf(facts[person]))
            || (!IsBusiness(person) && !WasAdult(person));
        var kept = facts.Keys.Where(person => person != subject && IsKept(person)).ToHashSet();
        var standings = facts.Keys.ToDictionary(person => person, person =>
            person == subject ? PrivateCopyStanding.Subject : !isOn.Contains(person) || kept.Contains(person) ? PrivateCopyStanding.LeftOut : PrivateCopyStanding.Named);

        // Whoever is no name record's: a relative who was only typed, whoever an arrest, a citation or a contact names without one, and whoever a copy was made of that the
        // record no longer names. Withheld in every text, and leading to whoever is like them as anybody left out does, but for somebody who was of age on a record that is open.
        // The person's own name, typed again, is theirs.
        var nameless = theirs[Guid.Empty].Where(d => d.Facts.Names.All(n => n.NameType != NameTypes.Business)).ToList();
        var leading = relatives.Concat(tookEvidence).Where(r => !r.Facts.HasNameOf(facts[subject])).Select(r => (r.Family, r.Facts))
            .Concat(nameless.Where(d => closedRecords.Contains(d.RecordId)
                    || !WasOfAge(d.Facts.Births, [d.Said ?? new Appearance(Guid.Empty, records.DatesOf(d.RecordId), null, null)], adultAge))
                .Select(d => (d.Facts, d.Facts)).Where(f => !f.Item1.HasNameOf(facts[subject])))
            .ToList();
        await LeaveOutWhoLeadsToThemAsync(db, standings, facts, kept, leading, subject, IsBusiness, cancellationToken);

        var pseudonymsOf = pseudonyms.SelectMany(x => new[] { (Guid?)x.NameId, entries.FirstOrDefault(e => e.Id == x.InvolvementId)?.NameId }.OfType<Guid>()
                .Select(id => (Person: Person(id), x.Pseudonym))).Distinct().ToLookup(x => x.Person, x => x.Pseudonym);
        if (pseudonymsOf.Contains(subject))
            throw new DomainException(CourtOrders.InspectionProtectedCode,
                "The person whose record this is has a victim's pseudonym on a report linked to it, so no copy in their name can be made for somebody who is not a "
                + "criminal justice agency.");
        var roleOn = entries.Select(x => (RecordId: x.OwnerId, Person: Person(x.NameId), Role: RoleOf(x.RoleId), x.IsOn)).ToList();
        var victims = records.ConcealedVictims(
            roleOn.Where(x => IsVictimsRole(x.Role)).Select(x => (x.RecordId, x.Person, IsCertain: x.IsOn && SaysVictim(x.Role))).ToList(),
            roleOn.Where(x => !FamilyViolenceCall.IsSuspectRole(x.Role)).Select(x => (x.RecordId, x.Person)),
            linked.SelectMany(on => on.Value.Select(name => (on.Key, Person(name)))),
            roleOn.Where(x => x.IsOn && FamilyViolenceCall.IsSuspectRole(x.Role)).Select(x => (x.RecordId, x.Person)), Person).ToHashSet();
        foreach (var person in standings.Where(s => s.Value == PrivateCopyStanding.Named).Select(s => s.Key).ToList())
            // Two pseudonyms, on two reports, would tell that they are one person.
            standings[person] = pseudonymsOf[person].Take(2).Count() == 1 ? PrivateCopyStanding.Pseudonym
                : pseudonymsOf.Contains(person) || victims.Contains(person) ? PrivateCopyStanding.Victim
                : PrivateCopyStanding.Named;
        var pseudonymOf = standings.Where(s => s.Value == PrivateCopyStanding.Pseudonym).ToDictionary(s => s.Key, s => pseudonymsOf[s.Key].First());

        // ---- What the texts are looked through for ----
        // What their records said before too (roadmap 1.29, D17), for the texts alone: whose a record is and how old anybody was is decided above without it.
        var earlier = await EarlierDetails.ReadAsync(
            db, await EarlierDetails.RecordsOfAsync(db, facts.Keys.Where(person => person != subject), cancellationToken), cancellationToken);
        ReleaseProtections.PersonFacts WithBefore(Guid person) => facts[person] with { Before = earlier.GetValueOrDefault(person, EarlierDetails.None) };
        var withheld = standings.Where(s => s.Value is not (PrivateCopyStanding.Subject or PrivateCopyStanding.Named)).Select(s => WithBefore(s.Key) with
        {
            Shown = s.Value == PrivateCopyStanding.Victim ? VictimLabel : pseudonymOf.GetValueOrDefault(s.Key),
        }).ToList();
        withheld.AddRange(relatives.Concat(tookEvidence).Select(r => r.Facts).Concat(theirs[Guid.Empty].Select(d => d.Facts)).Select(f => f.HasNameOf(facts[subject]) ? f with { Names = [] } : f));
        // The copy of a report lists its people, and no other kind of record's does.
        var given = entries.Where(x => x.IsOn && lines.Any(l => l.RecordType == CourtOrders.IncidentRecord && l.RecordId == x.OwnerId)).Select(x => Person(x.NameId)).ToHashSet();
        var protections = await ReleaseProtections.ForPersonAsync(
            db, withheld, standings.Where(s => s.Value == PrivateCopyStanding.Named).Select(s => (WithBefore(s.Key), given.Contains(s.Key))).ToList(), facts[subject],
            await records.OfficersAsync(db, cancellationToken),
            await records.NumbersAsync(db, access, order.Id, names.Values.SelectMany(n => n.Numbers.Append(n.DriversLicenseNumber).Append(n.SocialSecurityNumber).Concat(n.Identifiers))
                .Concat(waiting.SelectMany(x => x).SelectMany(x => new[] { x.Values.DriversLicenseNumber, x.Values.SocialSecurityNumber, x.Values.LocalNumber }))
                .Concat(copies.Values.SelectMany(c => c.Numbers.Append(c.DriversLicenseNumber).Append(c.SocialSecurityNumber))).OfType<string>(), cancellationToken),
            cancellationToken);

        return new CourtOrderPrivateCopyPeople(subject, protections, survivorOf, standings, pseudonymOf, names,
            entries.Where(x => x.IsOn).ToLookup(x => x.OwnerId, x => (Person(x.NameId), RoleOf(x.RoleId), LabelOf(x.RoleId))),
            facts[subject].Births, entries.Where(x => x.IsOn && Person(x.NameId) == subject).ToLookup(x => x.OwnerId, x => (x.InvolvedOn?.Date, x.EstimatedAgeLow, x.EstimatedAgeHigh)),
            records.AgesSaid.Where(x => Person(x.NameId) == subject).ToLookup(x => x.RecordId, x => x.Age));
    }

    /// <summary>The lines whose record can still be printed: another order can have removed one since, or taken the person out of it.</summary>
    public static IReadOnlyList<CourtOrderScopeLine> LinesOf(CourtOrder order) => order.ScopeLines.Where(l => !l.IsEndedAsRemoved && !l.IsPersonOut).ToList();

    /// <summary>
    /// Of each line, whose record it can be, by name: whoever is on it now and is a person. The custodian picks one of them (<see cref="NameInspectionLinePersonCommand"/>).
    /// </summary>
    public static async Task<ILookup<Guid, InspectionCopyPersonDto>> ChoicesAsync(
        IApplicationDbContext db, IReadOnlyList<CourtOrderScopeLine> lines, CourtOrderPrivateCopyRecords records, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var reports = records.Reports.Keys.ToList();
        var entries = (await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
                .Where(x => reports.Contains(x.OwnerId) && x.UnlinkedAtUtc == null && !x.IsDeleted).Select(x => new { x.OwnerId, x.NameId }).ToListAsync(cancellationToken))
            .Select(x => (x.OwnerId, x.NameId)).ToList();
        var onLines = lines.SelectMany(l => records.PeopleOf(l, entries).Select(name => (LineId: l.Id, NameId: name))).Distinct().ToList();
        var (names, survivorOf) = await ReleaseDecideReads.NamesAsync(db, access, onLines.Select(x => x.NameId).Distinct().ToList(), cancellationToken);
        return onLines.Select(x => (x.LineId, Person: survivorOf.GetValueOrDefault(x.NameId, x.NameId))).Distinct()
            .Where(x => names.GetValueOrDefault(x.Person) is { } name && name.NameType != NameTypes.Business)
            .Select(x => (x.LineId, Person: new InspectionCopyPersonDto(x.Person,
                GetReportPersonsHandler.DisplayName(names[x.Person].NameType, names[x.Person].LastOrBusinessName, names[x.Person].FirstName, names[x.Person].MiddleName),
                names[x.Person].DateOfBirth is { } born ? DateOnly.FromDateTime(born) : null)))
            .OrderBy(x => x.Person.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Person.NameId).ToLookup(x => x.LineId, x => x.Person);
    }

    internal static DomainException NotTheirs() => new(CourtOrders.InspectionPersonCode,
        "A line's record is not one of the person it is said to be about: an arrest or a citation is of whoever was arrested or cited, and a report or a case has to have them "
        + "on it now. Say whose record it is, or take the line off the order.");

    /// <summary>
    /// Whoever would lead to somebody who is left out is left out too: who has a last name, a telephone number or an address of theirs, and then who has one of those of
    /// that person. A last name of theirs can be a maiden name in the middle, or in a note typed after a first name: the paper would print it. A business is left out
    /// for a number or an address, or a last name in its name, and leads to nobody.
    /// </summary>
    /// <param name="kept">Who is left out for what they are.</param>
    /// <param name="leading">
    /// The same of people who have no name record: by every last name they can have, and by the one they most likely have. Only the latter is looked for among the given
    /// names of others: the Marie of "Anna Marie Reyes" is in the names of many.
    /// </param>
    private static async Task LeaveOutWhoLeadsToThemAsync(
        IApplicationDbContext db, Dictionary<Guid, PrivateCopyStanding> standings, IReadOnlyDictionary<Guid, ReleaseProtections.PersonFacts> facts,
        IReadOnlySet<Guid> kept, IReadOnlyList<(ReleaseProtections.PersonFacts As, ReleaseProtections.PersonFacts Likely)> leading, Guid subject,
        Func<Guid, bool> isBusiness, CancellationToken cancellationToken)
    {
        var streets = (await ReleaseDecideReads.StreetLinesAsync(
                db, db.Access, facts.Values.Concat(leading.Select(l => l.As)).SelectMany(f => f.LocationIds).Distinct().ToList(), cancellationToken))
            .ToLookup(l => l.Id, l => PrintPseudonyms.NormaliseStreet(l.StreetLine));
        (HashSet<string> Names, HashSet<string> Ways) MarksOf(ReleaseProtections.PersonFacts of, bool business)
        {
            var last = of.Names.Select(n => ReleaseProtections.FoldAccents(n.Last)).ToList();
            return ((business ? last.SelectMany(PrintPseudonyms.Words) : last.SelectMany(n => PrintPseudonyms.AllWordsWithin(n).Append(PrintPseudonyms.NameKey(n ?? string.Empty))
                        .Append((ReleaseProtections.InOneWord(n) ?? string.Empty).ToUpperInvariant())))
                    .Where(w => w.Length > 1).ToHashSet(),
                of.Phones.Select(PrintPseudonyms.PhoneKey).OfType<string>().Select(phone => $"phone {phone}")
                    .Concat(of.LocationIds.Select(id => $"place {id:N}")).Concat(of.LocationIds.SelectMany(id => streets[id]).Select(line => $"street {line}"))
                    .Concat(of.Addresses.SelectMany(AddressLines.Of).Select(line => $"street {PrintPseudonyms.NormaliseStreet(line)}")).ToHashSet());
        }
        // A first name by itself leads to nobody: a Taylor is no relative of the Taylors for it.
        static IEnumerable<string> GivenWords(ReleaseProtections.PersonFacts of) => of.Names.Where(n => n.NameType != NameTypes.Business)
            .Select(n => (First: ReleaseProtections.FoldAccents(n.First), Middle: ReleaseProtections.FoldAccents(n.Middle)))
            .SelectMany(n => WordsTyped(n.First).Skip(1).Concat(WordsTyped(n.Middle)).Append((ReleaseProtections.InOneWord(n.Middle) ?? string.Empty).ToUpperInvariant()))
            .SelectMany(word => word.EndsWith("'S", StringComparison.Ordinal) ? new[] { word, word[..^2] } : [word]);
        static IEnumerable<string> WordsTyped(string? typed) =>
            PrintPseudonyms.Words(string.Concat((typed ?? string.Empty).Select(c => char.IsLetterOrDigit(c) || c is '\'' or '\u2019' ? c : ' ')));
        var marks = facts.Where(f => f.Key != subject).ToDictionary(f => f.Key, f => MarksOf(f.Value, isBusiness(f.Key)));
        var given = marks.Keys.ToDictionary(person => person, person => GivenWords(facts[person]).ToHashSet());
        (HashSet<string> Names, HashSet<string> Ways, HashSet<string> Likely) LeadsBy(Guid person) => (marks[person].Names, marks[person].Ways, marks[person].Names);
        var leftOut = new Queue<(HashSet<string> Names, HashSet<string> Ways, HashSet<string> Likely)>(kept.Where(person => !isBusiness(person)).Select(LeadsBy)
            .Concat(leading.Select(l => (MarksOf(l.As, business: false), Likely: MarksOf(l.Likely, business: false).Names)).Select(l => (l.Item1.Names, l.Item1.Ways, l.Likely))));
        while (leftOut.TryDequeue(out var one))
            foreach (var (other, _) in standings.Where(s => s.Value == PrivateCopyStanding.Named).ToList())
                if (marks[other].Names.Overlaps(one.Names) || given[other].Overlaps(one.Likely) || marks[other].Ways.Overlaps(one.Ways))
                {
                    standings[other] = PrivateCopyStanding.LeftOut;
                    if (!isBusiness(other))
                        leftOut.Enqueue(LeadsBy(other));
                }
    }

    /// <summary>
    /// Whether somebody was certainly of <paramref name="age"/> on every day of every record they are on, by every date of birth there is. Where there is none, by what
    /// the estimates say together: whoever looked at least nineteen in 2021 can have been sixteen in 2018. A record without a day settles nothing.
    /// </summary>
    private static bool WasOfAge(IReadOnlyCollection<DateTime?> births, IReadOnlyList<Appearance> times, int age)
    {
        if (times.Count == 0)
            return false;
        if (births.Any(b => b is not null))
            return times.All(t => ReleaseProtections.WasOfAge(births, t.On, null, null, age));
        // The last day they can have been born on, by each estimate: the least age, at the latest day it can have been made of.
        var bornBy = times.Where(t => t.EstimatedLow is not null && t.On.Any(day => day is not null)).Select(t => t.On.Max()!.Value.AddYears(-t.EstimatedLow!.Value)).ToList();
        return bornBy.Count > 0
            && times.All(t => !(t.EstimatedHigh < age) && t.On.Any(day => day is not null) && t.On.All(day => day is null || bornBy.Max().AddYears(age) <= day));
    }

    /// <summary>
    /// Whose own matter is closed (B12 (2)): the person of a sealed, held or restricted arrest or citation beside the record, by what it says now and by the copy it made, and
    /// whoever's name record is closed itself.
    /// </summary>
    private static async Task<(HashSet<Guid> People, HashSet<Guid> Records)> ClosedPeopleAsync(
        IApplicationDbContext db, CourtOrderPrivateCopyRecords records, IReadOnlyDictionary<Guid, Guid?> copyOf, IReadOnlyList<Guid> nameIds, CancellationToken cancellationToken)
    {
        const int Closing = (int)(RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder | RecordRestrictions.Nondisclosed | RecordRestrictions.Juvenile);
        var beside = records.Arrests.Keys.Concat(records.Citations.Keys).Where(id => !records.Listed.Contains(id)).ToList();
        var marks = await ReleaseDecideReads.MarksAsync(db, beside, cancellationToken);
        var closed = marks.Where(m => (m.Value & Closing) != 0).Select(m => m.Key).ToHashSet();
        var people = closed.SelectMany(id => new[] { records.NameOn(id), copyOf.GetValueOrDefault(id) }).OfType<Guid>().ToHashSet();
        // Asked of name records on purpose: whatever closed the last record that names somebody closed their name.
        people.UnionWith(await db.RestrictedRecords.AsNoTracking()
            .Where(r => r.RecordType == CourtOrders.NameRecord && nameIds.Contains(r.RecordId) && (r.Restrictions & Closing) != 0)
            .Select(r => r.RecordId).ToListAsync(cancellationToken));
        return (people, closed);
    }

    /// <summary>
    /// Whom the agency's other orders in force are about, on these records and their cases: a seal, a record kept closed, an order of nondisclosure. An inspection order
    /// hides nobody. <c>NobodyKnows</c>: a report's order of nondisclosure names nobody any more (<see cref="ReleaseDecideReads.NondisclosedNamesAsync"/>).
    /// </summary>
    private static async Task<(HashSet<Guid> People, bool NobodyKnows)> HiddenByOrdersAsync(
        IApplicationDbContext db, RecordAccess access, CourtOrder order, CourtOrderPrivateCopyRecords records, CancellationToken cancellationToken)
    {
        var reports = records.Reports.Keys.ToList();
        var asked = records.All.Concat(records.TheirCases).ToList();
        var people = (await db.CourtOrders.AsNoTracking().ReadToDecide(access).WhereNotLifted().Where(o => o.Id != order.Id && o.Effect != CourtOrders.Inspect)
            .SelectMany(o => o.ScopeLines).Where(l => l.DoneAtUtc != null && l.EndedAs == null && l.PersonNameId != null && asked.Contains(l.RecordId))
            .Select(l => l.PersonNameId!.Value).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var nobodyKnows = false;
        foreach (var report in reports)
            foreach (var (nameId, _) in await ReleaseDecideReads.NondisclosedNamesAsync(db, access, report, cancellationToken))
                if (nameId == Guid.Empty)
                    nobodyKnows = true;
                else
                    people.Add(nameId);
        return (people, nobodyKnows);
    }
}
