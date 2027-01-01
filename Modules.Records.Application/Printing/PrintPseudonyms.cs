using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Printing;

/// <summary>
/// The victim pseudonyms in force on incidents, for the 1.7 prints and exports (roadmap 1.19 PR 6, decision D26; Texas:
/// Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1), 58.253(c)(1), which have the agency substitute the pseudonym for the
/// victim's name on all its reports, files and records; for subchapter E, family violence, art. 58.208 does not require it
/// on a record not for the public, and D26 substitutes anyway, which is stricter). The incident, arrest and case prints, the
/// list exports and the daily activity report's files use it: an output that ties a person to an incident on which they
/// have one, whatever role it lists them in (the incident's own
/// persons, a linked arrest's or citation's person, a filing's defendant), prints the pseudonym in place of the name and
/// withholds their date of birth, address and telephone number; its free text has their recorded names, aliases, phones
/// and street line replaced (<see cref="PseudonymText"/>). The pseudonym itself is shown only to a caller who can see the
/// incident it is recorded on, as the screens show it; anyone else gets <see cref="NameWithheld"/> and no notice.
/// </summary>
/// <remarks>
/// A protective check must not get weaker because the caller can see less, so everything here is read through
/// <c>ReadToDecide</c>: a printer who cannot read names or a deleted involvement still has the pseudonym substituted. A
/// person is matched by their name record, resolved through merges (a pseudonym recorded on a name later merged into
/// another protects the survivor, and every name merged into it). The values read decide and are never printed; only the
/// pseudonym, which is public by design, reaches the output. Substitution follows the pseudonym in force: one withdrawn
/// (recorded in error) substitutes nothing.
/// </remarks>
internal sealed class PrintPseudonyms
{
    /// <summary>Nothing to substitute: no incident given, or none with a pseudonym in force.</summary>
    public static readonly PrintPseudonyms None = new(new Dictionary<Guid, Dictionary<Guid, Victim>>(), new Dictionary<Guid, Guid>(),
        Array.Empty<CalledAs>().ToLookup(c => (c.IncidentId, c.Person)), []);

    private readonly IReadOnlyDictionary<Guid, Dictionary<Guid, Victim>> _byIncident;
    private readonly IReadOnlyDictionary<Guid, Guid> _survivorOf;
    private readonly ILookup<(Guid? IncidentId, Guid Person), CalledAs> _called;
    private readonly IReadOnlyList<AskedAbout> _asked;

    private PrintPseudonyms(IReadOnlyDictionary<Guid, Dictionary<Guid, Victim>> byIncident, IReadOnlyDictionary<Guid, Guid> survivorOf,
        ILookup<(Guid? IncidentId, Guid Person), CalledAs> called, IReadOnlyList<AskedAbout> asked)
    {
        _byIncident = byIncident;
        _survivorOf = survivorOf;
        _called = called;
        _asked = asked;
    }

    /// <summary>Somebody the caller asked about (<see cref="LoadAsync"/>), as the name index has them now.</summary>
    /// <param name="Person">The record, or the one it was merged into.</param>
    /// <param name="Last">The surname, or a business's name.</param>
    internal sealed record AskedAbout(Guid Person, string Last, string? First, string? Middle, bool IsBusiness)
    {
        /// <summary>
        /// Their whole name in each form a text writes it; none of a name of one word, a surname or a business's, which can be somebody else's.
        /// </summary>
        public IEnumerable<string> WholeNames => !IsBusiness ? FullForms(Last, First, Middle) : Words(Last).Count() > 1 ? [Last] : [];
    }

    /// <summary>
    /// What a name record is called: in the name index now, or in the copy that an incident, an arrest or a citation on it, or a contact linked to one of
    /// them made of the person.
    /// </summary>
    /// <param name="IncidentId">The incident whose copy it is; null for the record as it is now, which every incident has.</param>
    /// <param name="Person">The record, or the one it was merged into.</param>
    /// <param name="Born">When the record, or the copy, says that they were born; for an entry's copy, the record's date where the copy is not of them.</param>
    /// <param name="BornByCopy">When the copy itself says so.</param>
    private sealed record CalledAs(Guid? IncidentId, Guid Person, string Name, DateTime? Born, DateTime? BornByCopy);

    /// <summary>How a name record, or a copy a report made of one, writes a person's name, and when it says they were born.</summary>
    private sealed record Spelling(string? Last, string? First, string? Middle, DateTime? Born)
    {
        /// <summary>First and last name in the form names are compared in; null without either, since a surname alone names nobody.</summary>
        public (string First, string Last)? Key { get; } =
            string.IsNullOrWhiteSpace(Last) || string.IsNullOrWhiteSpace(First) ? null : (NameKey(First), NameKey(Last));
    }

    /// <summary>
    /// A victim with a pseudonym in force: what a row prints for their name (the pseudonym, or <see cref="NameWithheld"/>
    /// when the caller cannot see the incident it is recorded on), and what the record knows of their name, phone and street.
    /// </summary>
    /// <param name="FullNames">Each whole name they have, as <see cref="NameKey"/> writes it.</param>
    /// <param name="Kept">Everyone else's full names on the record: a word the victim shares with them stays inside them.</param>
    /// <param name="Pseudonym">The pseudonym in force, as recorded.</param>
    /// <param name="PseudonymIds">Every pseudonym record it stands for, on each of its incidents: for the audit trail, and to tell whether any stays.</param>
    /// <param name="Vehicles">The vehicles that lead back to them; their numbers are among <paramref name="Terms"/>.</param>
    internal sealed record Victim(
        Guid Person, string NameCell, bool ShowsPseudonym, IReadOnlyList<ProtectedTerm> Terms,
        IReadOnlySet<Guid> LocationIds, IReadOnlySet<string> Streets, IReadOnlySet<string> Phones, IReadOnlySet<string> FullNames,
        IReadOnlySet<DateTime> Births, IReadOnlySet<string> Kept, string Pseudonym, IReadOnlyList<Guid> PseudonymIds, VictimVehicles Vehicles)
    {
        /// <summary>The whole names that only their records' history has (roadmap 1.29, D17): one since changed, or one that was typed wrong. None is among <see cref="FullNames"/>.</summary>
        public IReadOnlySet<string> EarlierNames { get; init; } = new HashSet<string>();

        /// <summary>The dates of birth that only the history has; none is among <see cref="Births"/>.</summary>
        public IReadOnlySet<DateTime> EarlierBirths { get; init; } = new HashSet<DateTime>();

        /// <summary>A whole name of somebody here born on one of <see cref="EarlierBirths"/>, which is the victim's but for a middle name.</summary>
        public IReadOnlySet<string> NamesBesideEarlierBirths { get; init; } = new HashSet<string>();

        /// <summary>Every whole name they have or had: what a text is looked through for.</summary>
        public IEnumerable<string> AllNames => FullNames.Concat(EarlierNames);

        /// <summary>
        /// Somebody who can be the victim by what the victim's records said before, and by nothing else (<see cref="PerhapsCalled"/>). What a row shows of them is withheld, and
        /// nothing says that they are the victim: no pseudonym stands for them, and nothing that is kept from a reader is shown because they are named.
        /// </summary>
        public bool IsPerhaps { get; private init; }

        /// <summary>This victim as a row shows somebody who can be them (<see cref="IsPerhaps"/>).</summary>
        public Victim Perhaps() => this with { NameCell = NameWithheld, ShowsPseudonym = false, IsPerhaps = true };

        /// <summary>Whether somebody by this whole name (<see cref="NameKey"/>) is the victim, by what their records say now.</summary>
        public bool IsCalled(string key, DateTime? born) => IsNamed(key, born, FullNames, Births);

        /// <summary>Whether they can be, by what the records said before.</summary>
        public bool PerhapsCalled(string key, DateTime? born) =>
            IsPerhapsNamed(key, born, name => FullNames.Contains(name) || NamesBesideEarlierBirths.Contains(name), EarlierNames, Births, EarlierBirths);
    }

    /// <summary>A name the victim has, and no date of birth that shows somebody else.</summary>
    private static bool IsNamed(string key, DateTime? born, IReadOnlySet<string> names, IReadOnlySet<DateTime> births) =>
        names.Contains(key) && (born is not { } day || births.Count == 0 || births.Contains(day.Date));

    /// <summary>
    /// A name the victim had, and no date of birth but one they have; or a name they have, and a date of birth they had. It can be a second record of theirs that nobody merged.
    /// It can also be somebody else who was typed on the victim's record by mistake, the suspect of the same report or a parent of the same name: in place of his name the
    /// pseudonym would say that the victim did it. With a name and a date of birth that are both of before, it is the other.
    /// </summary>
    private static bool IsPerhapsNamed(
        string key, DateTime? born, Func<string, bool> isNameOfNow, IReadOnlySet<string> earlierNames, IReadOnlySet<DateTime> births, IReadOnlySet<DateTime> earlierBirths) =>
        born is not { } day
            ? earlierNames.Contains(key)
            : (earlierNames.Contains(key) && births.Contains(day.Date)) || (earlierBirths.Contains(day.Date) && isNameOfNow(key));

    /// <summary>
    /// What replaces a pseudonym victim's name for a caller who cannot see the incident the pseudonym is recorded on: the
    /// screens show the pseudonym only to readers of that incident (D26), so an output does not either.
    /// </summary>
    public const string NameWithheld = "Name withheld";

    /// <summary>No incident in the set has a pseudonym in force.</summary>
    public bool IsEmpty => _byIncident.Count == 0;

    /// <summary>A person on an incident or on a field contact shown under it, with the copy it keeps of them.</summary>
    /// <param name="Live">The tie stands: neither unlinked nor deleted.</param>
    private sealed record PersonCopy(
        Guid IncidentId, Guid? NameId, bool Live, string? Last, string? First, string? Middle, string? Address, string? Phone, DateTime? Born);

    /// <summary>How many merges are followed back from a victim's name; a longer chain is a data fault and stops there.</summary>
    private const int MaxMerges = 10;

    /// <summary>
    /// Reads the pseudonyms in force on <paramref name="incidentIds"/>. Each victim's name is resolved forward to the name
    /// it was merged into and back to every name merged into that, so a row naming any of them is matched.
    /// </summary>
    /// <param name="asking">
    /// The name records the caller will ask about by the record alone, because what it shows keeps no copy of the person: the owner of an item, the
    /// driver of a vehicle, a victim of the state report, or whose own page is being read. A duplicate of the victim's record is found only when it
    /// is among them, or on the incidents themselves, their arrests, citations and contacts (<see cref="PseudonymSubstitution.VictimOf"/>). What a
    /// text says does not depend on them: a save reads a text again without asking about anybody.
    /// </param>
    public static async Task<PrintPseudonyms> LoadAsync(
        IApplicationDbContext db, IEnumerable<Guid?> incidentIds, CancellationToken cancellationToken, IEnumerable<Guid?>? asking = null)
    {
        var ids = incidentIds.OfType<Guid>().Distinct().ToList();
        if (ids.Count == 0)
            return None;
        var access = db.Access;
        var pseudonyms = await db.VictimPseudonyms.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && ids.Contains(x.OwnerId) && x.WithdrawnAtUtc == null)
            // The first that somebody has on a report is the one printed: always the same, or one person would be printed under two names.
            .OrderBy(x => x.RecordedAtUtc).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.OwnerId, x.InvolvementId, x.NameId, x.Pseudonym, x.JurisdictionId })
            .ToListAsync(cancellationToken);
        if (pseudonyms.Count == 0)
            return None;

        // Every involvement on those incidents, unlinked and deleted ones included: the current name of the victim's
        // involvement, and every copy the report made of the person (the name as reported may differ from the index's).
        var withPseudonyms = pseudonyms.Select(x => x.OwnerId).Distinct().ToList();
        var involvements = await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && withPseudonyms.Contains(x.OwnerId))
            .Select(x => new
            {
                x.Id, x.OwnerId, x.NameId,
                Live = x.UnlinkedAtUtc == null && !x.IsDeleted,
                Last = x.Snapshot == null ? null : x.Snapshot.LastOrBusinessName,
                First = x.Snapshot == null ? null : x.Snapshot.FirstName,
                Middle = x.Snapshot == null ? null : x.Snapshot.MiddleName,
                Address = x.Snapshot == null ? null : x.Snapshot.Address,
                Phone = x.Snapshot == null ? null : x.Snapshot.Phone,
                Born = x.Snapshot == null ? null : x.Snapshot.DateOfBirth,
            })
            .ToListAsync(cancellationToken);

        // The arrests on the incidents, by a link or as their primary one.
        var arrestLinks = await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => withPseudonyms.Contains(l.IncidentId))
            .Select(l => new { l.IncidentId, l.ArrestId })
            .ToListAsync(cancellationToken);
        var linkedArrestIds = arrestLinks.Select(l => l.ArrestId).Distinct().ToList();
        var arrests = await db.Arrests.AsNoTracking().ReadToDecide(access)
            .Where(a => linkedArrestIds.Contains(a.Id) || (a.PrimaryIncidentId != null && withPseudonyms.Contains(a.PrimaryIncidentId.Value)))
            .Select(a => new { a.Id, a.NameId, a.PrimaryIncidentId, a.IsDeleted })
            .ToListAsync(cancellationToken);
        var arrestIds = arrests.Select(a => a.Id).ToList();
        var incidentsOfArrest = arrests.ToDictionary(a => a.Id, a => arrestLinks.Where(l => l.ArrestId == a.Id).Select(l => l.IncidentId)
            .Concat(a.PrimaryIncidentId is { } primary && withPseudonyms.Contains(primary) ? [primary] : []).Distinct().ToList());

        // The citations on the incidents.
        var citationLinks = await db.IncidentCitationLinks.AsNoTracking()
            .Where(l => withPseudonyms.Contains(l.IncidentId))
            .Select(l => new { l.IncidentId, l.CitationId })
            .ToListAsync(cancellationToken);
        var linkedCitationIds = citationLinks.Select(l => l.CitationId).Distinct().ToList();
        var incidentsOfCitation = citationLinks.ToLookup(l => l.CitationId, l => l.IncidentId);

        // Everyone on the field contacts linked to the incidents or to those arrests and citations (roadmap 1.17; IncidentsOfContactsAsync), with the
        // copy each contact keeps, whatever the caller can see: a contact may still name a victim as its officer copied them, and anyone
        // else's name words there are kept out of the victim's single-word terms, as on the incident itself (below).
        var onContacts = await db.FieldContacts.AsNoTracking().ReadToDecide(access)
            .Where(c => c.Links.Any(l => (l.RecordType == InvolvementOwnerTypes.Incident && withPseudonyms.Contains(l.RecordId))
                || (l.RecordType == InvolvementOwnerTypes.Arrest && arrestIds.Contains(l.RecordId))
                || (l.RecordType == InvolvementOwnerTypes.Citation && linkedCitationIds.Contains(l.RecordId))))
            .Select(c => new
            {
                Live = !c.IsDeleted,
                Links = c.Links.Select(l => new { l.RecordType, l.RecordId }).ToList(),
                People = c.Persons.Select(p => new
                {
                    p.NameId,
                    Last = p.Snapshot == null ? null : p.Snapshot.LastOrBusinessName,
                    First = p.Snapshot == null ? null : p.Snapshot.FirstName,
                    Middle = p.Snapshot == null ? null : p.Snapshot.MiddleName,
                    Address = p.Snapshot == null ? null : p.Snapshot.Address,
                    Phone = p.Snapshot == null ? null : p.Snapshot.Phone,
                    Born = p.Snapshot == null ? null : p.Snapshot.DateOfBirth,
                }).ToList(),
            })
            .ToListAsync(cancellationToken);
        // Each incident's people as it, or a contact linked to it or to an arrest or a citation on it, copied them.
        var copies = involvements
            .Select(x => new PersonCopy(x.OwnerId, x.NameId, x.Live, x.Last, x.First, x.Middle, x.Address, x.Phone, x.Born))
            .Concat(onContacts.SelectMany(c => c.Links.SelectMany(l => l.RecordType switch
                {
                    InvolvementOwnerTypes.Incident => [l.RecordId],
                    InvolvementOwnerTypes.Arrest => incidentsOfArrest.GetValueOrDefault(l.RecordId, []),
                    InvolvementOwnerTypes.Citation => incidentsOfCitation[l.RecordId],
                    _ => (IEnumerable<Guid>)[],
                }).Where(withPseudonyms.Contains).Distinct().SelectMany(incident => c.People
                .Select(p => new PersonCopy(incident, p.NameId, c.Live, p.Last, p.First, p.Middle, p.Address, p.Phone, p.Born)))))
            .ToList();

        // The people on the incidents' linked arrests and citations, whatever the caller can see: a victim may be one of
        // them, and anyone else's name words are kept out of the victim's single-word terms (below).
        var citations = await db.Citations.AsNoTracking().ReadToDecide(access)
            .Where(c => linkedCitationIds.Contains(c.Id))
            .Select(c => new { c.Id, c.DefendantNameId, c.IsDeleted })
            .ToListAsync(cancellationToken);
        var arrestSnapshots = await ReleaseDecideReads.ArrestSnapshotsAsync(db, access, arrests.Select(a => a.Id).ToList(), cancellationToken);
        var citationSnapshots = await ReleaseDecideReads.CitationSnapshotsAsync(db, access, citations.Select(c => c.Id).ToList(), cancellationToken);
        // Each incident's linked records' people: (record, name, the record's own copy of the person).
        var onRecords = withPseudonyms.ToDictionary(id => id, _ => new List<(Guid Id, Guid? NameId, ReleaseDecideReads.SnapshotFacts? Copy, bool Live)>());
        foreach (var arrest in arrests)
            foreach (var incidentId in incidentsOfArrest[arrest.Id])
                onRecords[incidentId].Add((arrest.Id, arrest.NameId, arrestSnapshots.GetValueOrDefault(arrest.Id), !arrest.IsDeleted));
        foreach (var link in citationLinks)
            if (citations.FirstOrDefault(c => c.Id == link.CitationId) is { } citation)
                onRecords[link.IncidentId].Add((citation.Id, citation.DefendantNameId, citationSnapshots.GetValueOrDefault(citation.Id), !citation.IsDeleted));

        // The people listed on those arrests and citations, as each copied them.
        var linkedRecordIds = arrestIds.Concat(linkedCitationIds).ToList();
        var listedOnThem = linkedRecordIds.Count == 0 ? [] : await db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            .Where(x => (x.OwnerType == InvolvementOwnerTypes.Arrest || x.OwnerType == InvolvementOwnerTypes.Citation) && linkedRecordIds.Contains(x.OwnerId))
            .Select(x => new
            {
                x.OwnerId, x.NameId,
                Last = x.Snapshot == null ? null : x.Snapshot.LastOrBusinessName,
                First = x.Snapshot == null ? null : x.Snapshot.FirstName,
                Middle = x.Snapshot == null ? null : x.Snapshot.MiddleName,
                Born = x.Snapshot == null ? null : x.Snapshot.DateOfBirth,
            })
            .ToListAsync(cancellationToken);
        var onTheirs = listedOnThem.SelectMany(x => incidentsOfArrest.GetValueOrDefault(x.OwnerId, []).Concat(incidentsOfCitation[x.OwnerId]).Distinct()
            .Select(incident => (IncidentId: incident, x.NameId, Copy: new Spelling(x.Last, x.First, x.Middle, x.Born)))).ToList();

        // Everyone on the incidents, their arrests, citations and contacts, and those whom an arrest's or a citation's copy was made of.
        var allNames = pseudonyms.Select(x => x.NameId).Concat(copies.Select(x => x.NameId).OfType<Guid>())
            .Concat(onRecords.Values.SelectMany(r => r).SelectMany(r => new[] { r.NameId, r.Copy?.SourceNameId }).OfType<Guid>())
            .Concat(onTheirs.Select(x => x.NameId)).Distinct().ToList();
        var (names, forward) = await ReleaseDecideReads.NamesAsync(db, access, allNames, cancellationToken);
        var survivorOf = forward.ToDictionary(x => x.Key, x => x.Value);
        Guid Person(Guid nameId) => survivorOf.GetValueOrDefault(nameId, nameId);

        // Back from each victim's name to every name merged into it, however long ago: a linked arrest, citation or
        // filing may still name one of them, and free text may still spell the person as one of them.
        var victimPeople = pseudonyms.Select(x => Person(x.NameId))
            .Concat(involvements.Where(i => pseudonyms.Any(x => x.InvolvementId == i.Id)).Select(i => Person(i.NameId)))
            .Distinct().ToList();
        var mergedNames = new List<(Guid Person, string Last, string? First, string? Middle)>();
        var followed = victimPeople.ToHashSet();
        var frontier = victimPeople;
        for (var round = 0; round < MaxMerges && frontier.Count > 0; round++)
        {
            var batch = frontier;
            var merged = await db.Names.AsNoTracking().ReadToDecide(access)
                .Where(n => n.MergedIntoNameId != null && batch.Contains(n.MergedIntoNameId.Value))
                .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value, n.LastOrBusinessName, n.FirstName, n.MiddleName })
                .ToListAsync(cancellationToken);
            frontier = [];
            foreach (var name in merged.Where(n => followed.Add(n.Id)))
            {
                survivorOf[name.Id] = Person(name.Into);
                mergedNames.Add((Person(name.Into), name.LastOrBusinessName, name.FirstName, name.MiddleName));
                frontier.Add(name.Id);
            }
        }

        // What the victims' records said of them before, for what follows alone: nobody else's name is looked for by what it once was.
        var earlier = await EarlierDetails.ReadAsync(db,
            survivorOf.Where(x => victimPeople.Contains(x.Value)).Concat(victimPeople.Select(p => KeyValuePair.Create(p, p)))
                .DistinctBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value), cancellationToken);

        // Those asked about who are not on the incidents, read apart from everybody who is: nothing they say may change what is replaced in a text.
        var asked = (asking ?? []).OfType<Guid>().Distinct().ToList();
        var (askedNames, askedForward) = await ReleaseDecideReads.NamesAsync(db, access, asked.Except(allNames).ToList(), cancellationToken);
        foreach (var (id, survivor) in askedForward)
            survivorOf.TryAdd(id, Person(survivor));
        // What a name record says now.
        ReleaseDecideReads.NameFacts? FactsOf(Guid person) => names.GetValueOrDefault(person) ?? askedNames.GetValueOrDefault(person);
        Spelling? Indexed(Guid person) => FactsOf(person) is { } now ? new Spelling(now.LastOrBusinessName, now.FirstName, now.MiddleName, now.DateOfBirth) : null;
        // When whoever an entry on a report or a contact names was born: as its copy says, or as their own record does where the copy does not. By the record as
        // well where neither the name nor the date of the copy is theirs, or a slip of the keys away from it: an entry moved to the right person keeps the copy
        // of the wrong one. What an arrest or a citation copied says whom it was made of, so there is no such doubt.
        DateTime? BornNow(Guid nameId, Spelling copy) => FactsOf(Person(nameId)) is { DateOfBirth: { } born } now
            && (copy.Born is not { } copied
                || (now.OtherDatesOfBirth.Append(born).All(d => DateOfBirthComparer.Compare(d, copied) == DateOfBirthComparison.Different)
                    && now.Aliases.Select(a => new Spelling(a.Last, a.First, null, null)).Append(new Spelling(now.LastOrBusinessName, now.FirstName, null, null)).All(n => n.Key != copy.Key)))
                ? born : copy.Born;

        // Whom the copies were made from, on the arrests and citations that name a victim now and named somebody else before.
        var corrected = await CorrectedCopies.LoadAsync(db, pseudonyms[0].JurisdictionId, victimPeople,
            onRecords.Values.SelectMany(r => r).Where(r => r.NameId is { } id && victimPeople.Contains(Person(id))).Select(r => (r.NameId, r.Copy)), cancellationToken);
        // A record held for a court order or sealed says of nobody that the report has them, nor does an arrest that was taken off it, though it is its first report still.
        var closed = new HashSet<Guid>();
        var onIncident = arrestLinks.Select(l => (l.IncidentId, l.ArrestId)).Concat(citationLinks.Select(l => (l.IncidentId, l.CitationId))).ToHashSet();
        if (!corrected.IsEmpty)
        {
            var recordIds = arrestIds.Concat(citations.Select(c => c.Id)).ToList();
            closed.UnionWith(recordIds.Except(await db.NotHeldForCourtOrderAsync(recordIds, cancellationToken)));
            closed.UnionWith((await ReleaseDecideReads.MarksAsync(db, recordIds, cancellationToken))
                .Where(m => ((RecordRestrictions)m.Value).HasFlag(RecordRestrictions.Sealed)).Select(m => m.Key));
        }

        // The streets the name index records for each victim (their addresses, the former ones too), withheld from free text as the report's copy is.
        var victimLocations = victimPeople.Select(p => names.GetValueOrDefault(p)).OfType<ReleaseDecideReads.NameFacts>()
            .SelectMany(n => n.AddressLocationIds).Concat(earlier.Values.SelectMany(e => e.LocationIds)).Distinct().ToList();
        var streetOf = (await ReleaseDecideReads.StreetLinesAsync(db, access, victimLocations, cancellationToken))
            .ToLookup(x => x.Id, x => x.StreetLine);

        // The vehicles that would say who they are: under every name record that stands for each of them, a duplicate nobody has merged too.
        var recordsOf = survivorOf.Where(x => victimPeople.Contains(x.Value)).Select(x => (x.Key, x.Value))
            .Concat(victimPeople.Select(p => (Key: p, Value: p))).DistinctBy(x => x.Key).ToDictionary(x => x.Key, x => x.Value);
        // By what the reports copied from the victim's own records as well: those may have been corrected since.
        var copiesOf = copies.Where(c => c.NameId is { } id && victimPeople.Contains(Person(id))).ToLookup(c => Person(c.NameId!.Value));
        var knownAs = victimPeople.Select(p => new VictimVehicles.KnownAs(p,
            [.. mergedNames.Where(m => m.Person == p).Select(m => ((string?)m.Last, m.First)), .. copiesOf[p].Select(c => (c.Last, c.First)),
                .. names.GetValueOrDefault(p) is { } n ? n.Aliases.Select(a => ((string?)a.Last, a.First)).Append((n.LastOrBusinessName, n.FirstName)) : []],
            (names.GetValueOrDefault(p) is { } facts ? facts.OtherDatesOfBirth.Select(d => (DateTime?)d).Append(facts.DateOfBirth) : [])
                .Concat(copiesOf[p].Select(c => c.Born)).OfType<DateTime>().Select(d => d.Date).ToHashSet()))
            .ToList();
        // And those that can be by what the records said before (IsPerhapsNamed).
        knownAs.AddRange(knownAs.ToList().SelectMany(k => earlier.GetValueOrDefault(k.Person) is not { } before ? []
            : new[] { k with { Names = [.. before.Names.Select(n => (n.Last, n.First))], IsFormer = true }, k with { Births = before.Births.ToHashSet(), IsFormer = true } }));
        foreach (var (duplicate, person) in await VictimVehicles.DuplicatesAsync(db, knownAs, cancellationToken))
            recordsOf.TryAdd(duplicate, person);
        // One corrected in the index since is still the victim's by what the report copied from it, and is shown there by the pseudonym.
        foreach (var (duplicate, person) in VictimVehicles.DuplicatesAmong(knownAs,
                     copies.Select(c => (c.NameId, c.Last, c.First, c.NameId is { } id ? BornNow(id, new Spelling(c.Last, c.First, c.Middle, c.Born)) : c.Born))
                     .Concat(onRecords.Values.SelectMany(r => r).Select(r => r.Copy).OfType<ReleaseDecideReads.SnapshotFacts>()
                         .Select(c => (c.SourceNameId, (string?)c.LastOrBusinessName, c.FirstName, c.DateOfBirth)))
                     .Concat(onTheirs.Select(x => ((Guid?)x.NameId, x.Copy.Last, x.Copy.First, BornNow(x.NameId, x.Copy))))))
            recordsOf.TryAdd(duplicate, person);
        var vehiclesOf = await VictimVehicles.OfAsync(db, recordsOf, cancellationToken);

        // The pseudonym itself is shown only on an output about an incident the caller can see, as the screens show it.
        var visible = (await db.Incidents.AsNoTracking().WhereVisibleTo(access)
            .Where(i => withPseudonyms.Contains(i.Id)).Select(i => i.Id).ToListAsync(cancellationToken)).ToHashSet();

        var byIncident = new Dictionary<Guid, Dictionary<Guid, Victim>>();
        foreach (var incident in pseudonyms.GroupBy(x => x.OwnerId))
        {
            var shows = visible.Contains(incident.Key);

            // Each victim here: the pseudonym's own name, and the involvement's name today (re-pointed or merged since),
            // both stand for them. First what identifies them (their names as recorded anywhere, and their dates of birth),
            // then, knowing who they are, what is replaced.
            var found = new List<(Guid Person, string Pseudonym, List<Guid> PseudonymIds, List<(string? Last, string? First, string? Middle)> Names, HashSet<DateTime> Births, HashSet<string> FullNames,
                List<Spelling> AlsoWritten, HashSet<string> EarlierNames, HashSet<DateTime> EarlierBirths, HashSet<string> BesideEarlierBirths, List<Spelling> PerhapsWritten)>();
            foreach (var pseudonym in incident)
            {
                var people = new HashSet<Guid> { Person(pseudonym.NameId) };
                if (involvements.FirstOrDefault(x => x.Id == pseudonym.InvolvementId) is { } current)
                    people.Add(Person(current.NameId));
                foreach (var person in people)
                {
                    // Somebody listed twice on a report can have a pseudonym on each entry: the first is printed, and all stand for them.
                    if (found.FindIndex(f => f.Person == person) is var at and >= 0)
                    {
                        found[at].PseudonymIds.Add(pseudonym.Id);
                        continue;
                    }

                    var spelled = new List<(string? Last, string? First, string? Middle)>();
                    var births = new List<DateTime?>();
                    if (names.GetValueOrDefault(person) is { } name)
                    {
                        spelled.Add((name.LastOrBusinessName, name.FirstName, name.MiddleName));
                        spelled.AddRange(name.Aliases.Select(a => ((string?)a.Last, a.First, a.Middle)));
                        births.Add(name.DateOfBirth);
                        births.AddRange(name.OtherDatesOfBirth.Select(d => (DateTime?)d));
                    }
                    spelled.AddRange(mergedNames.Where(m => m.Person == person).Select(m => ((string?)m.Last, m.First, m.Middle)));
                    foreach (var copy in copies.Where(x => x.IncidentId == incident.Key && x.NameId is { } id && Person(id) == person))
                    {
                        spelled.Add((copy.Last, copy.First, copy.Middle));
                        births.Add(copy.Born);
                    }
                    found.Add((person, pseudonym.Pseudonym, [pseudonym.Id], spelled, births.OfType<DateTime>().Select(b => b.Date).ToHashSet(), [], [], [],
                        earlier.GetValueOrDefault(person, EarlierDetails.None).Births.ToHashSet(), [], []));
                }
            }

            // Whom each linked arrest's or citation's copy is of: whoever the record names, unless it was made of somebody else on the report and
            // corrected to the victim since, and the two cannot be one person.
            var onReport = involvements.Where(x => x.OwnerId == incident.Key && x.Live).Select(x => (Guid?)x.NameId)
                .Concat(onRecords[incident.Key].Where(r => r.Live && onIncident.Contains((incident.Key, r.Id)) && !closed.Contains(r.Id)).Select(r => r.NameId)).OfType<Guid>().Select(Person).ToHashSet();
            var ofOthers = corrected.OfOthers(found.Select(v => new CorrectedCopies.ProtectedPerson(v.Person, HasPseudonym: true,
                onRecords[incident.Key].Where(r => r.Copy is not null && r.NameId is { } id && Person(id) == v.Person).Select(r => (r.Id, r.Copy!)).ToList())).ToList(), onReport);
            var ofRecords = new List<(Guid? Of, ReleaseDecideReads.SnapshotFacts Copy, bool IsNamed, bool Live)>();
            foreach (var record in onRecords[incident.Key])
            {
                if (record.Copy is not { } copy)
                    continue;
                var other = ofOthers.GetValueOrDefault(record.Id);
                ofRecords.Add((record.NameId is { } id ? Person(id) : null, other?.LeftToVictim ?? copy, other is null, record.Live));
                if (other is not null)
                    ofRecords.Add((other.Person, copy, true, record.Live));
            }

            // Everyone here as the report, its linked records and its contacts copied them, and as the name index has them now; and those asked about.
            static ILookup<(string First, string Last), Spelling> ByName(IEnumerable<Spelling?> people) =>
                people.OfType<Spelling>().Where(x => x.Key is not null).Distinct().ToLookup(x => x.Key!.Value);
            var theirs = onTheirs.Where(x => x.IncidentId == incident.Key).ToList();
            var written = ByName(copies.Where(x => x.IncidentId == incident.Key).Select(x => new Spelling(x.Last, x.First, x.Middle, x.Born))
                .Concat(onRecords[incident.Key].Select(r => r.Copy).OfType<ReleaseDecideReads.SnapshotFacts>()
                    .Select(c => new Spelling(c.LastOrBusinessName, c.FirstName, c.MiddleName, c.DateOfBirth)))
                .Concat(theirs.Select(x => x.Copy))
                .Concat(copies.Where(x => x.IncidentId == incident.Key).Select(x => x.NameId).Concat(onRecords[incident.Key].Select(r => r.NameId)).OfType<Guid>()
                    .Concat(theirs.Select(x => x.NameId)).Select(Person).Distinct().Select(Indexed)));
            var askedAbout = ByName(asked.Select(Person).Distinct().Select(Indexed));
            foreach (var (person, _, _, spelled, births, fullNames, _, _, earlierBirths, _, _) in found)
            {
                // The victim as a linked arrest or citation copied them (a dual arrest).
                foreach (var (_, copy, isNamed, _) in ofRecords.Where(r => r.Of == person))
                {
                    if (isNamed)
                        spelled.Add((copy.LastOrBusinessName, copy.FirstName, copy.MiddleName));
                    if (copy.DateOfBirth is { } born)
                        births.Add(born.Date);
                }
                foreach (var (last, first, middle) in spelled)
                    foreach (var value in FullForms(last, first, middle))
                        fullNames.Add(NameKey(value));
                earlierBirths.ExceptWith(births);
            }
            // A middle name that only one of the two gives, or gives as an initial, does not tell them apart: with the same first and last name, and no date of
            // birth that shows somebody else, it is the victim, and that is one of their full names too. Not where it is the recorded name of another victim here.
            var recordedNames = found.Select(v => (v.Person, Names: v.FullNames.ToHashSet())).ToList();
            foreach (var (person, _, _, spelled, births, fullNames, alsoWritten, earlierNames, earlierBirths, besideEarlierBirths, perhapsWritten) in found)
            {
                bool IsAnothers(string name) => recordedNames.Any(v => v.Person != person && v.Names.Contains(NameKey(name)));
                IEnumerable<Spelling> AlsoTheirs(
                    ILookup<(string First, string Last), Spelling> people, IEnumerable<(string? Last, string? First, string? Middle)> names, Func<DateTime?, bool> isBorn) => names
                    .Select(n => new Spelling(n.Last, n.First, n.Middle, null)).Where(n => n.Key is not null).GroupBy(n => n.Key!.Value).SelectMany(name => people[name.Key]
                    .Where(x => !string.IsNullOrWhiteSpace(x.Middle) && AgreesOnMiddle(name, x.Middle) && isBorn(x.Born) && !IsAnothers(Full(x.First, x.Middle, x.Last)!)));
                static IEnumerable<string> KeysOf(IEnumerable<Spelling> also) => also.SelectMany(x => FullForms(x.Last, x.First, x.Middle)).Select(NameKey);
                bool IsBorn(DateTime? born) => born is not { } day || births.Count == 0 || births.Contains(day.Date);
                alsoWritten.AddRange(AlsoTheirs(written, spelled, IsBorn));
                fullNames.UnionWith(KeysOf(alsoWritten.Concat(AlsoTheirs(askedAbout, spelled, IsBorn))));

                // And whoever can be the victim by what their records said before (IsPerhapsNamed), which another victim here can be called now.
                bool WasBorn(DateTime? born) => born is { } day && earlierBirths.Contains(day.Date);
                bool IsBornOrUnknown(DateTime? born) => born is not { } day || births.Contains(day.Date);
                var before = earlier.GetValueOrDefault(person, EarlierDetails.None).Names.Select(n => (n.Last, n.First, n.Middle)).ToList();
                var (besideBirths, besideNames) = (AlsoTheirs(written, spelled, WasBorn).ToList(), AlsoTheirs(written, before, IsBornOrUnknown).ToList());
                perhapsWritten.AddRange(besideBirths.Concat(besideNames));
                besideEarlierBirths.UnionWith(KeysOf(besideBirths.Concat(AlsoTheirs(askedAbout, spelled, WasBorn))));
                earlierNames.UnionWith(before.SelectMany(n => FullForms(n.Last, n.First, n.Middle)).Where(value => !IsAnothers(value)).Select(NameKey));
                earlierNames.UnionWith(KeysOf(besideNames.Concat(AlsoTheirs(askedAbout, before, IsBornOrUnknown))));
                earlierNames.ExceptWith(fullNames);
            }

            static bool AgreesOnMiddle(IEnumerable<Spelling> known, string middle)
            {
                var recorded = known.Select(n => n.Middle).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();
                return recorded.Count == 0 || recorded.Any(m => Words(m).Zip(Words(middle)).All(pair => pair.First == pair.Second
                    || (Math.Min(pair.First.Length, pair.Second.Length) == 1 && pair.First[0] == pair.Second[0])));
            }

            // Every word of everyone else's names on the incident and its linked records and contacts, as they stand (not unlinked or
            // deleted), and their full names: a victim's surname or first name alone that someone else carries too is
            // withheld, not replaced by the pseudonym, and stays inside that person's full name ("John Smith struck Mary
            // Smith. Ms. Smith called." gives "John Smith struck [A.B.]. Ms. [Withheld] called."; roadmap 1.27, the
            // owner's ruling on #508). The victim's full names are always replaced. Someone printed with one of them is that victim unless a date of birth
            // shows otherwise (a duplicate name record, a person typed on an arrest); a namesake with another date of birth is someone else. The name of
            // somebody who can be the victim by what their records said before stays nowhere.
            var victimsHere = found.Select(v => v.Person).ToHashSet();
            var others = new HashSet<(string? Last, string? First, string? Middle)>();
            var shared = new HashSet<string>(StringComparer.Ordinal);
            var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Share(string? last, string? first, string? middle, DateTime? born)
            {
                var keys = new[] { Full(first, middle, last), Full(first, null, last) }.OfType<string>().Select(NameKey).ToList();
                if (found.Any(v => keys.Any(key => IsNamed(key, born, v.FullNames, v.Births))))
                    return;
                others.Add((last, first, middle));
                foreach (var part in new[] { last, first, middle })
                    foreach (var word in Words(part))
                        shared.Add(word);
                if (keys.Count > 0 && found.Any(v => IsPerhapsNamed(keys[0], born, key => v.FullNames.Contains(key) || v.BesideEarlierBirths.Contains(key),
                        v.EarlierNames, v.Births, v.EarlierBirths)))
                    return;
                foreach (var value in FullForms(last, first, middle))
                    kept.Add(value);
            }
            foreach (var other in copies.Where(x => x.IncidentId == incident.Key && x.Live && (x.NameId is not { } id || !victimsHere.Contains(Person(id)))))
            {
                Share(other.Last, other.First, other.Middle, other.Born);
                if (other.NameId is { } named && names.GetValueOrDefault(Person(named)) is { } facts)
                {
                    Share(facts.LastOrBusinessName, facts.FirstName, facts.MiddleName, facts.DateOfBirth);
                    foreach (var alias in facts.Aliases)
                        Share(alias.Last, alias.First, alias.Middle, facts.DateOfBirth);
                }
            }
            foreach (var (_, copy, _, _) in ofRecords.Where(r => r.Live && r.IsNamed && (r.Of is not { } of || !victimsHere.Contains(of))))
                Share(copy.LastOrBusinessName, copy.FirstName, copy.MiddleName, copy.DateOfBirth);
            foreach (var person in onRecords[incident.Key].Where(r => r.Live).Select(r => r.NameId).OfType<Guid>().Select(Person).Where(p => !victimsHere.Contains(p)))
                if (names.GetValueOrDefault(person) is { } facts)
                    Share(facts.LastOrBusinessName, facts.FirstName, facts.MiddleName, facts.DateOfBirth);

            var keptNames = kept.Select(NameKey).ToHashSet(StringComparer.Ordinal);
            var victims = new Dictionary<Guid, Victim>();
            foreach (var (person, pseudonym, pseudonymIds, spelled, births, fullNames, alsoWritten, earlierNames, earlierBirths, besideEarlierBirths, perhapsWritten) in found)
            {
                var replacement = shows ? pseudonym : NameWithheld;
                var terms = new List<ProtectedTerm>();
                var locations = new HashSet<Guid>();
                var streets = new HashSet<string>(StringComparer.Ordinal);
                var phones = new HashSet<string>(StringComparer.Ordinal);
                void Street(string street)
                {
                    terms.Add(new ProtectedTerm(street, IsPhone: false, Replacement: null));
                    streets.Add(NormaliseStreet(street));
                }
                void Phone(string? phone)
                {
                    AddPhone(terms, phone);
                    if (PhoneKey(phone) is { } key)
                        phones.Add(key);
                }
                foreach (var (last, first, middle) in spelled)
                    AddName(terms, last, first, middle, replacement, shared);
                foreach (var also in alsoWritten)
                    AddFullNames(terms, also.Last, also.First, also.Middle, replacement);
                foreach (var perhaps in perhapsWritten)
                    AddFullNames(terms, perhaps.Last, perhaps.First, perhaps.Middle, replacement: null);
                var before = earlier.GetValueOrDefault(person, EarlierDetails.None);
                foreach (var former in before.Names)
                {
                    // One that a text can mean somebody else here by gives no pseudonym, in any part, and their own whole name stays. Where it is another victim's, both look
                    // for it, and it is withheld without one too.
                    var isAnothers = others.Any(other => CanMean((former.Last, former.First, former.Middle), other));
                    terms.AddRange(FullForms(former.Last, former.First, former.Middle).Where(value => !keptNames.Contains(NameKey(value)))
                        .Select(value => new ProtectedTerm(value, IsPhone: false, isAnothers ? null : replacement, IsExact: true, IsShared: isAnothers)));
                    AddParts(terms, former.Parts, replacement, isAnothers ? Words($"{former.Last} {former.First} {former.Middle}").ToHashSet(StringComparer.Ordinal) : shared);
                }
                foreach (var phone in before.Phones)
                    Phone(phone);
                locations.UnionWith(before.LocationIds);
                // Where they lived, as the record of the place reads now and as it read when their own was changed.
                foreach (var street in before.LocationIds.SelectMany(location => streetOf[location]).Concat(before.Addresses.SelectMany(AddressLines.Of)))
                    Street(street);
                if (names.GetValueOrDefault(person) is { } name)
                {
                    foreach (var phone in name.Phones)
                        Phone(phone);
                    foreach (var location in name.AddressLocationIds)
                    {
                        locations.Add(location);
                        foreach (var street in streetOf[location])
                            Street(street);
                    }
                }
                foreach (var copy in copies.Where(x => x.IncidentId == incident.Key && x.NameId is { } id && Person(id) == person))
                {
                    Phone(copy.Phone);
                    // The street of the address the report or contact copied ("4418 Larkspur Ln, Austin, TX" → "4418 Larkspur Ln"), and
                    // the name or description it leads with where it has one.
                    foreach (var line in AddressLines.Of(copy.Address))
                        Street(line);
                }
                foreach (var phone in ofRecords.Where(r => r.Of == person).SelectMany(r => r.Copy.Phones))
                    Phone(phone);
                // Each date of birth recorded for the victim, in the forms a narrative writes it (figures or words), matched whole.
                foreach (var birth in births.Concat(earlierBirths))
                    terms.Add(new ProtectedTerm(birth.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        IsPhone: false, Replacement: null, IsDate: true));
                var vehicles = vehiclesOf.GetValueOrDefault(person, VictimVehicles.None);
                terms.AddRange(vehicles.Terms);
                victims.TryAdd(person, new Victim(person, shows ? PseudonymSubstitution.Named(pseudonym) : NameWithheld, shows, terms,
                    locations, streets, phones, fullNames, births, kept, pseudonym, pseudonymIds, vehicles)
                {
                    EarlierNames = earlierNames, EarlierBirths = earlierBirths, NamesBesideEarlierBirths = besideEarlierBirths,
                });
            }
            byIncident[incident.Key] = victims;
        }

        // What everyone on the incidents, and those asked about, are called.
        var called = new List<CalledAs>();
        void Call(Guid? incidentId, Guid nameId, Spelling? by, bool isEntry = false)
        {
            if (by is not null && ScreenSubstitution.PrintedName(by.First, by.Middle, by.Last) is { } name)
                called.Add(new CalledAs(incidentId, Person(nameId), name, isEntry ? BornNow(nameId, by) : by.Born, by.Born));
        }
        foreach (var person in allNames.Concat(asked).Select(Person).Distinct())
            Call(null, person, Indexed(person));
        foreach (var copy in copies)
            if (copy.NameId is { } id)
                Call(copy.IncidentId, id, new Spelling(copy.Last, copy.First, copy.Middle, copy.Born), isEntry: true);
        // An arrest or a citation corrected to somebody else keeps its copy, which is still the first person's.
        foreach (var (incident, people) in onRecords)
            foreach (var copy in people.Select(r => r.Copy).OfType<ReleaseDecideReads.SnapshotFacts>())
                if (copy.SourceNameId is { } id)
                    Call(incident, id, new Spelling(copy.LastOrBusinessName, copy.FirstName, copy.MiddleName, copy.DateOfBirth));
        foreach (var (incident, id, copy) in onTheirs)
            Call(incident, id, copy, isEntry: true);
        var askedNow = asked.Select(Person).Distinct().Select(p => (Person: p, Now: FactsOf(p))).Where(a => a.Now is not null)
            .Select(a => new AskedAbout(a.Person, a.Now!.LastOrBusinessName, a.Now.FirstName, a.Now.MiddleName, a.Now.NameType == NameTypes.Business)).ToList();
        return new PrintPseudonyms(byIncident, survivorOf, called.ToLookup(c => (c.IncidentId, c.Person)), askedNow);
    }

    /// <summary>
    /// The incidents each arrest is linked to, its primary incident included, whatever the caller can see: an output about
    /// the arrest still ties its people to them.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, List<Guid>>> IncidentsOfArrestsAsync(
        IApplicationDbContext db, IEnumerable<Guid> arrestIds, CancellationToken cancellationToken)
    {
        var ids = arrestIds.Distinct().ToList();
        var result = ids.ToDictionary(id => id, _ => new List<Guid>());
        if (ids.Count == 0)
            return result;
        var primaries = await db.Arrests.AsNoTracking().ReadToDecide(db.Access)
            .Where(a => ids.Contains(a.Id) && a.PrimaryIncidentId != null)
            .Select(a => new { a.Id, IncidentId = a.PrimaryIncidentId!.Value })
            .ToListAsync(cancellationToken);
        var links = await db.IncidentArrestLinks.AsNoTracking()
            .Where(l => ids.Contains(l.ArrestId))
            .Select(l => new { Id = l.ArrestId, l.IncidentId })
            .ToListAsync(cancellationToken);
        foreach (var link in primaries.Concat(links))
            result[link.Id].Add(link.IncidentId);
        return result;
    }

    /// <summary>
    /// The incidents each field contact is shown under, whatever the caller can see: those each of its links leads to
    /// (<see cref="IncidentsOfLinksAsync"/>).
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, List<Guid>>> IncidentsOfContactsAsync(
        IApplicationDbContext db, IEnumerable<Guid> contactIds, CancellationToken cancellationToken)
    {
        var ids = contactIds.Distinct().ToList();
        var result = ids.ToDictionary(id => id, _ => new List<Guid>());
        if (ids.Count == 0)
            return result;
        // A two-argument SelectMany keeps the query free of APPLY, which SQLite can't run.
        var links = await db.FieldContacts.AsNoTracking().ReadToDecide(db.Access)
            .Where(c => ids.Contains(c.Id))
            .SelectMany(c => c.Links, (c, l) => l)
            .Select(l => new { l.FieldContactId, l.RecordType, l.RecordId })
            .ToListAsync(cancellationToken);
        var incidentsOf = await IncidentsOfLinksAsync(db, links.Select(l => (l.RecordType, l.RecordId)).ToList(), cancellationToken);
        foreach (var link in links)
            result[link.FieldContactId].AddRange(incidentsOf(link.RecordType, link.RecordId));
        return result;
    }

    /// <summary>
    /// The incidents each of a field contact's links leads to, whatever the caller can see: the incident itself, or those the arrest
    /// (<see cref="IncidentsOfArrestsAsync"/>; the owner's ruling of 23 December 2026) or the citation (<see cref="IncidentsOfCitationsAsync"/>;
    /// his ruling of 24 December) is on, so a contact linked only to that record does not name the victim the incident protects. The citation's
    /// own screens keep the true name (the ruling of 6 December 2026). A warrant's or a protection order's links are read so too, a warrant's to a case
    /// among them: the incident that the case is on (<see cref="TiedPseudonyms"/>).
    /// </summary>
    public static async Task<Func<string, Guid, IReadOnlyList<Guid>>> IncidentsOfLinksAsync(
        IApplicationDbContext db, IReadOnlyCollection<(string RecordType, Guid RecordId)> links, CancellationToken cancellationToken)
    {
        IEnumerable<Guid> To(string recordType) => links.Where(l => l.RecordType == recordType).Select(l => l.RecordId);
        var arrests = await IncidentsOfArrestsAsync(db, To(InvolvementOwnerTypes.Arrest), cancellationToken);
        var citations = await IncidentsOfCitationsAsync(db, To(InvolvementOwnerTypes.Citation), cancellationToken);
        var caseIds = To(AttachmentOwnerTypes.Case).Distinct().ToList();
        var cases = caseIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.Cases.AsNoTracking().ReadToDecide(db.Access).Where(c => caseIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.IncidentId, cancellationToken);
        return (recordType, recordId) => recordType switch
        {
            AttachmentOwnerTypes.Case => cases.TryGetValue(recordId, out var incidentId) ? [incidentId] : [],
            InvolvementOwnerTypes.Incident => [recordId],
            InvolvementOwnerTypes.Arrest => arrests[recordId],
            InvolvementOwnerTypes.Citation => citations[recordId],
            _ => [],
        };
    }

    /// <summary>The incidents each citation is linked to, whatever the caller can see, as <see cref="IncidentsOfArrestsAsync"/> reads them.</summary>
    public static async Task<IReadOnlyDictionary<Guid, List<Guid>>> IncidentsOfCitationsAsync(
        IApplicationDbContext db, IEnumerable<Guid> citationIds, CancellationToken cancellationToken)
    {
        var ids = citationIds.Distinct().ToList();
        var result = ids.ToDictionary(id => id, _ => new List<Guid>());
        if (ids.Count == 0)
            return result;
        var links = await db.IncidentCitationLinks.AsNoTracking()
            .Where(l => ids.Contains(l.CitationId))
            .Select(l => new { Id = l.CitationId, l.IncidentId })
            .ToListAsync(cancellationToken);
        foreach (var link in links)
            result[link.Id].Add(link.IncidentId);
        return result;
    }

    /// <summary>
    /// The whole descriptions an output needs for incident summaries cut short when they were stored (a case keeps the first
    /// <paramref name="maxLength"/> characters), by incident (roadmap 1.27): a cut can fall inside a victim's name, phone or
    /// date of birth, whose part is no longer found, so an incident with a pseudonym in force has its summary substituted
    /// from the whole description and cut after (<see cref="PseudonymSubstitution.Summary"/>). Read as the caller reads the
    /// incident, since the substituted text is shown.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> WholeDescriptionsAsync(
        IApplicationDbContext db, IEnumerable<(Guid IncidentId, string? Summary)> rows, int maxLength, CancellationToken cancellationToken)
    {
        var cut = rows.Where(r => r.Summary is { } summary && summary.Length >= maxLength).Select(r => r.IncidentId).Distinct().ToList();
        if (cut.Count == 0)
            return new Dictionary<Guid, string>();
        var protecting = await db.VictimPseudonyms.AsNoTracking().ReadToDecide(db.Access)
            .Where(x => x.OwnerType == InvolvementOwnerTypes.Incident && x.WithdrawnAtUtc == null && cut.Contains(x.OwnerId))
            .Select(x => x.OwnerId).Distinct().ToListAsync(cancellationToken);
        return protecting.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Incidents.AsNoTracking().WhereVisibleTo(db.Access)
                .Where(i => protecting.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, i => i.Description, cancellationToken);
    }

    /// <summary>What to substitute on an output about <paramref name="incidentIds"/>: every victim with a pseudonym on any of them.</summary>
    public PseudonymSubstitution For(IEnumerable<Guid?> incidentIds)
    {
        if (IsEmpty)
            return PseudonymSubstitution.Nothing;
        var victims = new Dictionary<Guid, Victim>();
        var ids = incidentIds.OfType<Guid>().ToHashSet();
        foreach (var id in ids)
            if (_byIncident.TryGetValue(id, out var onIncident))
                foreach (var (person, victim) in onIncident)
                {
                    // The same person protected on two incidents: the first pseudonym stands, both are audited, and
                    // what either incident knows of them is found in free text.
                    if (victims.TryGetValue(person, out var earlier))
                        victims[person] = earlier with
                        {
                            Terms = [.. earlier.Terms, .. victim.Terms],
                            PseudonymIds = [.. earlier.PseudonymIds, .. victim.PseudonymIds],
                            LocationIds = earlier.LocationIds.Union(victim.LocationIds).ToHashSet(),
                            Streets = earlier.Streets.Union(victim.Streets, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal),
                            Phones = earlier.Phones.Union(victim.Phones, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal),
                            FullNames = earlier.FullNames.Union(victim.FullNames, StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal),
                            Births = earlier.Births.Union(victim.Births).ToHashSet(),
                            // What one of the incidents has of them now is no earlier name: its copy can keep what their record does not.
                            EarlierNames = earlier.EarlierNames.Union(victim.EarlierNames).Except(earlier.FullNames).Except(victim.FullNames).ToHashSet(StringComparer.Ordinal),
                            NamesBesideEarlierBirths = earlier.NamesBesideEarlierBirths.Union(victim.NamesBesideEarlierBirths).ToHashSet(StringComparer.Ordinal),
                            EarlierBirths = earlier.EarlierBirths.Union(victim.EarlierBirths).Except(earlier.Births).Except(victim.Births).ToHashSet(),
                            Kept = earlier.Kept.Union(victim.Kept, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase),
                        };
                    else
                        victims[person] = victim;
                }
        var here = ids.Where(_byIncident.ContainsKey).Select(id => (Guid?)id).Append(null).ToList();
        return victims.Count == 0 ? PseudonymSubstitution.Nothing : new PseudonymSubstitution(victims, _survivorOf,
            person => here.SelectMany(incident => _called[(incident, person)]).Select(c => (c.Name, c.Born, c.BornByCopy)));
    }

    /// <inheritdoc cref="For(IEnumerable{Guid?})"/>
    public PseudonymSubstitution For(Guid? incidentId) => For([incidentId]);

    /// <summary>What the name index calls the person now, of those asked about (<see cref="LoadAsync"/>) or on the incidents; none for anybody else.</summary>
    internal IEnumerable<string> NamesOf(Guid nameId) => _called[(null, _survivorOf.GetValueOrDefault(nameId, nameId))].Select(c => c.Name);

    /// <summary>
    /// What a case's filing packet withholds from the text of a record that is on <paramref name="incidentIds"/> besides the case's own incident (the
    /// owner's rulings of 6 and 24 December 2026): the people protected on another of them, but for anybody protected on the case's own incident, whose
    /// name its prosecutor is given, and the defendant. Each find becomes <see cref="PseudonymText.Withheld"/>, never the pseudonym, which is
    /// the other case's; so what is sent does not depend on what whoever sends it may see. Whoever else the packet names keeps their name beside such
    /// a person who shares a word of it (<see cref="PseudonymSubstitution.Beside"/>). Loaded with the case's incident among those read, and
    /// asking about the defendant and the people on that incident.
    /// </summary>
    /// <param name="onCaseIncident">The people on the case's incident, whom the packet names.</param>
    public PseudonymSubstitution ForFiling(
        IEnumerable<Guid?> incidentIds, Guid caseIncidentId, Guid defendantNameId, IReadOnlyCollection<Guid> onCaseIncident) =>
        ForOthersOn(incidentIds, caseIncidentId, defendantNameId, onCaseIncident).WithoutPseudonyms();

    /// <summary>As <see cref="ForFiling"/>, with each find replaced as the screens replace it.</summary>
    /// <param name="onCaseIncident"><inheritdoc cref="ForFiling" path="/param[@name='onCaseIncident']"/></param>
    public PseudonymSubstitution ForOthersOn(
        IEnumerable<Guid?> incidentIds, Guid caseIncidentId, Guid defendantNameId, IReadOnlyCollection<Guid> onCaseIncident)
    {
        var others = For(incidentIds.Where(id => id != caseIncidentId));
        if (others.IsNothing)
            return others;
        var ownVictims = _byIncident.TryGetValue(caseIncidentId, out var own) ? own.Keys : Enumerable.Empty<Guid>();
        Guid Person(Guid nameId) => _survivorOf.GetValueOrDefault(nameId, nameId);
        // The filings of a case can have been read together, and another's defendant is not named in this one's packet.
        var named = onCaseIncident.Append(defendantNameId).Select(Person).ToHashSet();
        return others.Without(ownVictims.Append(defendantNameId).Select(others.VictimNamedBy).OfType<Guid>().ToHashSet())
            .Beside(_asked.Where(a => named.Contains(a.Person)), Person(defendantNameId));
    }

    /// <summary>
    /// The incidents read on which the person <paramref name="nameId"/> names, resolved through merges, has a pseudonym in
    /// force (roadmap 1.27: a name's own involvements).
    /// </summary>
    public IReadOnlySet<Guid> IncidentsProtecting(Guid nameId)
    {
        var person = _survivorOf.GetValueOrDefault(nameId, nameId);
        return _byIncident.Where(x => x.Value.ContainsKey(person)).Select(x => x.Key).ToHashSet();
    }

    /// <summary>
    /// The victim's full names, first name first and surname first ("Garcia, Maria"), and each part of the name alone; a
    /// part of two or more words ("Garcia Lopez", "Smithson-Jones") also each word of four letters or more that is not a
    /// particle or suffix (<see cref="NotNameWords"/>). A part or word someone else on the record carries
    /// (<paramref name="shared"/>) is a shared term (<see cref="ProtectedTerm.IsShared"/>): withheld, not the pseudonym,
    /// and kept inside that person's full name. Each is matched whole (<see cref="ProtectedTerm.IsExact"/>), so
    /// "Smithson-Jones" never replaces a suspect's "Smithson", and an initial ("J.") is never a term of its own.
    /// </summary>
    private static void AddName(List<ProtectedTerm> terms, string? last, string? first, string? middle, string replacement, IReadOnlySet<string> shared)
    {
        AddFullNames(terms, last, first, middle, replacement);
        AddParts(terms, (last, first, middle), replacement, shared);
    }

    /// <summary>Each part of the name alone, and the words of a compound one.</summary>
    private static void AddParts(
        List<ProtectedTerm> terms, (string? Last, string? First, string? Middle) name, string replacement, IReadOnlySet<string> shared)
    {
        foreach (var part in new[] { name.Last, name.First, name.Middle })
        {
            var words = Words(part).ToList();
            if (string.IsNullOrWhiteSpace(part) || part.Trim().Trim('.').Length < 2)
                continue;
            var partShared = words.All(shared.Contains);
            terms.Add(new ProtectedTerm(part.Trim(), IsPhone: false, partShared ? null : replacement, IsExact: true, IsShared: partShared));
            foreach (var word in WordsWithin(part))
                terms.Add(new ProtectedTerm(word, IsPhone: false, shared.Contains(word) ? null : replacement, IsExact: true,
                    IsShared: shared.Contains(word)));
        }
    }

    /// <summary>The full name alone, first name first and surname first, with the middle name and without.</summary>
    private static void AddFullNames(List<ProtectedTerm> terms, string? last, string? first, string? middle, string? replacement) =>
        terms.AddRange(FullForms(last, first, middle).Select(value => new ProtectedTerm(value, IsPhone: false, replacement, IsExact: true, IsShared: replacement is null)));

    /// <summary>
    /// Whether a text that gives <paramref name="name"/>, which somebody had before (roadmap 1.29, D17), can mean <paramref name="other"/> by it: they have a word of its surname
    /// and another of its first or middle name, in whichever order, with accents or without, whatever else the one has and the other lacks. Their middle names are not compared:
    /// that costs the pseudonym in one place, and a pseudonym in place of somebody else's name would say what they did of the victim.
    /// </summary>
    internal static bool CanMean((string? Last, string? First, string? Middle) name, (string? Last, string? First, string? Middle) other)
    {
        var (lasts, firsts) = (NameWords(name.Last), NameWords(name.First));
        var (theirs, theirFirsts) = (NameWords(other.Last).Concat(NameWords(other.First)).Concat(NameWords(other.Middle)).ToHashSet(StringComparer.Ordinal), NameWords(other.First));
        // "D. Suspectson" of Dale Suspectson, and the other way round.
        var isInitial = firsts.Count > 0 && theirFirsts.Count > 0 && Math.Min(firsts[0].Length, theirFirsts[0].Length) == 1 && firsts[0][0] == theirFirsts[0][0];
        return lasts.Any(last => theirs.Contains(last) && (isInitial || firsts.Concat(NameWords(name.Middle)).Any(given => given != last && given.Length > 1 && theirs.Contains(given))));
    }

    /// <summary>The same where a text names them whole, in whichever order.</summary>
    internal static bool CanMean(string name, string other) =>
        NameWords(name).Where(word => word.Length > 1).Distinct(StringComparer.Ordinal).Intersect(NameWords(other), StringComparer.Ordinal).Count() > 1;

    /// <summary>The words of a name without accents, and without the particles and suffixes that many names have.</summary>
    private static List<string> NameWords(string? value)
    {
        var words = Words(value).ToList();
        var telling = words.Where(word => !NotNameWords.Contains(word)).ToList();
        return (telling.Count > 0 ? telling : words).Select(MatchNormalizer.Name).Where(word => word.Length > 0).ToList();
    }

    /// <summary>A whole name as a text writes it: first name first and surname first, with the middle name and without.</summary>
    internal static IEnumerable<string> FullForms(string? last, string? first, string? middle) =>
        new[] { Full(first, middle, last), Full(first, null, last), Reversed(last, first, middle), Reversed(last, first, null) }.OfType<string>();

    /// <summary>
    /// The words of a compound name part that name the person by themselves ("GARCIA" and "LOPEZ" of "Garcia Lopez"); none of a part of one word.
    /// One of two or three letters is not among them, because in running text it is mostly an ordinary word: see <see cref="AllWordsWithin"/>.
    /// </summary>
    internal static IEnumerable<string> WordsWithin(string? part) => AllWordsWithin(part).Where(w => w.Length >= 4);

    /// <summary>The same with the short ones ("KIM" of "Kim-Nguyen"), for a text as short as a place's name.</summary>
    internal static IEnumerable<string> AllWordsWithin(string? part)
    {
        var words = Words(part).ToList();
        if (words.Count < 2)
            return [];
        // Person is also a surname, which a hyphen joins to another ("Person-Williams"); "Unknown Person" and "Person-1" are nobody's.
        var isSurname = words.Count(PlaceholderWords.Contains) == 1
            && part!.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries).Select(joined => Words(joined).ToList())
                .Any(joined => joined.Contains("PERSON") && joined.Any(IsAnotherName));
        return words.Where(w => w.Length > 1 && !NotNameWords.Contains(w) && (!PlaceholderWords.Contains(w) || (isSurname && w == "PERSON"))
            && !(DescribingWords.Contains(w) && words.Any(PlaceholderWords.Contains)));

        static bool IsAnotherName(string word) => word.Length > 1 && word.All(c => char.IsLetter(c) || c == '\'')
            && !PlaceholderWords.Contains(word) && !DescribingWords.Contains(word) && !NotNameWords.Contains(word);
    }

    /// <summary>
    /// Words of a compound name part that are never a term alone, because they are also ordinary words or name to nobody in
    /// particular: particles ("Van Der", "Del", "De La", "Santa") and suffixes ("Jr", "III"). The short ones are here for a place's
    /// name; in running text no word of fewer than four letters is a term, "Ann" and "Rio" neither.
    /// </summary>
    private static readonly IReadOnlySet<string> NotNameWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "SANTA", "SANTO", "SAINT", "VANDER", "VANDE", "DELLA", "DELLE", "DELLO", "BINTI", "MAC", "JUNIOR", "SENIOR",
        "DE", "DEL", "LA", "LAS", "LE", "LES", "LO", "LOS", "EL", "AL", "SAN", "SAO", "ST", "STE", "VAN", "VON", "DEN", "DER", "TEN", "TER", "TE",
        "DA", "DAS", "DI", "DO", "DOS", "DU", "MC", "AP", "BIN", "IBN", "ABU", "OF", "THE", "AND", "JR", "SR", "II", "III", "IV",
    };

    /// <summary>Words that stand in the place of a name nobody knows yet ("Baby Girl", "Unknown Male").</summary>
    internal static readonly IReadOnlySet<string> PlaceholderWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "BABY", "BOY", "GIRL", "INFANT", "NEWBORN", "CHILD", "JUVENILE", "ADULT", "MALE", "FEMALE", "MAN", "WOMAN", "PERSON", "SUBJECT", "VICTIM",
        "UNKNOWN", "UNIDENTIFIED",
    };

    /// <summary>Words that only describe somebody beside one of those ("White Female", "Missing Person"); alone they can be a name ("White Eagle").</summary>
    internal static readonly IReadOnlySet<string> DescribingWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "WHITE", "BLACK", "HISPANIC", "LATINO", "LATINA", "ASIAN", "MISSING", "WANTED", "DECEASED",
    };

    /// <summary>A name in one form for comparing a row's printed name: its words, upper case, single spaces.</summary>
    internal static string NameKey(string value) => string.Join(' ', Words(value));

    private static string? Reversed(string? last, string? first, string? middle) =>
        string.IsNullOrWhiteSpace(last) || string.IsNullOrWhiteSpace(first)
            ? null
            : $"{last.Trim()}, {string.Join(' ', new[] { first, middle }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()))}";

    /// <summary>
    /// A street line in one form for comparing: upper case, single spaces, no full stops, commas or line breaks. A place given by its coordinates
    /// is compared by the point, so "33.019800, -96.698900" copied from its record before the numbers is still that place.
    /// </summary>
    internal static string NormaliseStreet(string street) =>
        string.Join(' ', (GeoCoordinates.TryRead(street, out var latitude, out var longitude) ? GeoCoordinates.Text(latitude, longitude) : street)
            .ToUpperInvariant().Split([' ', '\t', '\r', '\n', '.', ','], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>A phone number by its last seven digits, for comparing; null for fewer than seven.</summary>
    internal static string? PhoneKey(string? phone)
    {
        var digits = new string((phone ?? "").Where(char.IsAsciiDigit).ToArray());
        return digits.Length >= 7 ? digits[^7..] : null;
    }

    /// <summary>A name's words in one form for comparing: upper case, apostrophes straightened, hyphenated parts apart.</summary>
    internal static IEnumerable<string> Words(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : ReleaseSpanFinder.FoldApostrophes(value).ToUpperInvariant()
                .Split([' ', '\t', ',', '-', '.'], StringSplitOptions.RemoveEmptyEntries);

    private static void AddPhone(List<ProtectedTerm> terms, string? phone)
    {
        if (!string.IsNullOrWhiteSpace(phone))
            terms.Add(new ProtectedTerm(phone.Trim(), IsPhone: true, Replacement: null));
    }

    private static string? Full(string? first, string? middle, string? last) =>
        string.IsNullOrWhiteSpace(last) || string.IsNullOrWhiteSpace(first)
            ? null
            : string.Join(' ', new[] { first, middle, last }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));
}

/// <summary>A record's location as an output prints it.</summary>
/// <param name="Typed">The place's name or description it leads with, which somebody typed and which can name a person (roadmap 1.12).</param>
/// <param name="OneLine">
/// The one-line address of a place that is not found by its street. The text leaves it out, but it can be the only part of the
/// record that gives the street, and so says whose home the place is.
/// </param>
internal readonly record struct PrintedPlace(string Text, string? Typed = null, string? OneLine = null)
{
    public static PrintedPlace Of(LocationDto location)
    {
        var text = LocationAddressFormatter.ShortAddress(location);
        var typed = TypedOf(location.Kind, location.CommonPlaceName, location.PlaceDescription);
        // A description with a name replaced is left out of the line (PlaceWords.InLine), which then leads with nothing that was typed.
        return new(text, location.HidesWords && typed is not null && !text.StartsWith(typed, StringComparison.Ordinal) ? null : typed,
            OneLineOf(location.Kind, location.Address));
    }

    private static string? TypedOf(string kind, string? placeName, string? description) =>
        LocationAddressFormatter.PlaceText(kind, placeName, description, coordinates: null);

    private static string? OneLineOf(string kind, string? address) => kind == LocationKinds.Address ? null : address;

    /// <summary>How to print the locations whose text an output's rows hold without saying what kind of place each is.</summary>
    public static async Task<Func<Guid?, string, PrintedPlace>> ReaderAsync(
        IApplicationDbContext db, IEnumerable<Guid?> locationIds, CancellationToken cancellationToken)
    {
        var ids = locationIds.OfType<Guid>().Distinct().ToList();
        var places = ids.Count == 0
            ? []
            : await db.Locations.AsNoTracking().ReadToDecide(db.Access)
                .Where(l => ids.Contains(l.Id) && l.Kind != LocationKinds.Address)
                .Select(l => new { l.Id, l.Kind, l.Address, l.CommonPlaceName, l.PlaceDescription })
                .ToDictionaryAsync(l => l.Id, l => (Typed: TypedOf(l.Kind, l.CommonPlaceName, l.PlaceDescription), l.Address), cancellationToken);
        return (id, text) => id is { } known && places.TryGetValue(known, out var place)
            ? new PrintedPlace(text, place.Typed, place.Address)
            : new PrintedPlace(text);
    }
}

/// <summary>
/// The substitution one output makes (<see cref="PrintPseudonyms.For(IEnumerable{Guid?})"/>): a person's pseudonym by their
/// name record, and free text with the victims' names replaced.
/// </summary>
internal sealed class PseudonymSubstitution
{
    public static readonly PseudonymSubstitution Nothing = new(new Dictionary<Guid, PrintPseudonyms.Victim>(), new Dictionary<Guid, Guid>());

    private readonly IReadOnlyDictionary<Guid, PrintPseudonyms.Victim> _victims;
    private readonly IReadOnlyDictionary<Guid, Guid> _survivorOf;
    private readonly Func<Guid, IEnumerable<(string Name, DateTime? Born, DateTime? BornByCopy)>>? _called;
    private readonly IReadOnlyList<ProtectedTerm> _terms;
    private readonly IReadOnlyList<string> _kept;
    private readonly IReadOnlySet<Guid> _named;

    /// <param name="called">What a person is called, by the record their others were merged into (<see cref="VictimOf"/>).</param>
    /// <param name="named">Whom the output names whoever they can be (<see cref="Beside"/>).</param>
    internal PseudonymSubstitution(IReadOnlyDictionary<Guid, PrintPseudonyms.Victim> victims, IReadOnlyDictionary<Guid, Guid> survivorOf,
        Func<Guid, IEnumerable<(string Name, DateTime? Born, DateTime? BornByCopy)>>? called = null, IReadOnlySet<Guid>? named = null)
    {
        _victims = victims;
        _survivorOf = survivorOf;
        _called = called;
        _named = named ?? new HashSet<Guid>();
        _terms = victims.Values.SelectMany(v => v.Terms).ToList();
        _kept = victims.Values.SelectMany(v => v.Kept).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The same for a record that names people to every reader (<see cref="ScreenPseudonyms.ForNaming"/>): what its text says of <paramref name="named"/>, the
    /// victims among them, stays as it was typed.
    /// </summary>
    /// <param name="names">
    /// The names of everyone it names, victims or not. A part of a name that is all theirs stays where it is another victim's too, as in
    /// <see cref="TextWithCodes"/>: "Harlowe is armed" on a warrant for Dale Harlowe is about him, and in place of his name the pseudonym, or a mark, would
    /// put it on the victim, or say that she shares it. A victim's whole name never stays.
    /// </param>
    /// <param name="said">
    /// The victims as the reports that the record says it goes with know them. Each is replaced by a pseudonym of theirs there, and anybody else without one.
    /// </param>
    /// <param name="numbers">The numbers of reports that the record does not say it goes with, each withheld: in a text it would say so.</param>
    /// <param name="courtWords">What the record says in words that are never changed. What they say of a victim whom they do not name stays in the text too.</param>
    internal PseudonymSubstitution Naming(
        IReadOnlySet<Guid> named, IReadOnlyCollection<string> names, IReadOnlyDictionary<Guid, PrintPseudonyms.Victim> said, IReadOnlyCollection<string> numbers,
        IReadOnlyCollection<string?> courtWords)
    {
        var stays = names.Concat(_victims.Values.Where(v => named.Contains(v.Person)).SelectMany(v => v.FullNames)).ToHashSet(StringComparer.Ordinal);
        return With(_victims.Values.Where(v => !named.Contains(v.Person)).Select(v => v with
        {
            NameCell = said.GetValueOrDefault(v.Person)?.NameCell ?? PrintPseudonyms.NameWithheld,
            ShowsPseudonym = said.GetValueOrDefault(v.Person)?.ShowsPseudonym ?? false,
            Terms = stays.Aggregate((IReadOnlyCollection<ProtectedTerm>)v.Terms, (terms, name) => TermsBeside(terms, v.FullNames, name))
                .Where(t => t.IsShared || !courtWords.Any(words => Says(words, [t], v.Kept)))
                // A name they had can be the other's whom the record names, by another spelling.
                .Select(t => t.Replacement is null ? t : CanMeanOne(v, t, stays) ? t with { Replacement = null }
                    : IsSaid(v.Person, t.Replacement) ? t : t with { Replacement = Said(v.Person) }).ToList(),
        }).Concat(numbers.Count == 0 ? [] : [OfNumbers(numbers)]));

        bool IsSaid(Guid person, string replacement) => said.TryGetValue(person, out var there) && there.Terms.Any(t => t.Replacement == replacement);
        string Said(Guid person) => said.GetValueOrDefault(person) is { ShowsPseudonym: true, Pseudonym: var pseudonym } ? pseudonym : PrintPseudonyms.NameWithheld;
    }

    /// <summary>The term is a whole name that the victim had before, and a text can mean one of <paramref name="names"/> by it.</summary>
    private static bool CanMeanOne(PrintPseudonyms.Victim victim, ProtectedTerm term, IReadOnlyCollection<string> names) =>
        term.IsExact && victim.EarlierNames.Contains(PrintPseudonyms.NameKey(term.Text)) && names.Any(name => PrintPseudonyms.CanMean(term.Text, name));

    /// <summary>Only the numbers replaced.</summary>
    internal static PseudonymSubstitution Withholding(IReadOnlyCollection<string> numbers) =>
        numbers.Count == 0 ? Nothing : Nothing.With([OfNumbers(numbers)]);

    /// <summary>Nobody, whose terms are the numbers, each found by its letters and digits, whatever is typed between them.</summary>
    private static PrintPseudonyms.Victim OfNumbers(IEnumerable<string> numbers) => new(
        Guid.Empty, PrintPseudonyms.NameWithheld, ShowsPseudonym: false,
        numbers.Select(n => new ProtectedTerm(n, IsPhone: false, Replacement: null, IsVehicleNumber: true)).ToList(),
        new HashSet<Guid>(), new HashSet<string>(), new HashSet<string>(), new HashSet<string>(), new HashSet<DateTime>(), new HashSet<string>(),
        string.Empty, [], VictimVehicles.None);

    /// <summary>
    /// The same, but the victims' addresses stay: for a text that tells an officer where somebody wanted may be, where a street taken out would send
    /// them there without the warning, or not at all.
    /// </summary>
    internal PseudonymSubstitution KeepingStreets() => _victims.Count == 0 ? this : With(_victims.Values.Select(v => v with
    {
        Terms = v.Terms.Where(t => t.IsExact || t.IsPhone || t.IsDate || t.IsVehicleNumber).ToList(),
        LocationIds = new HashSet<Guid>(),
        Streets = new HashSet<string>(),
    }));

    /// <summary>The text says something of the victim that nobody else here shares: their name, or a phone, a street line, a date of birth or a vehicle of theirs.</summary>
    internal static bool Tells(PrintPseudonyms.Victim victim, string? text) => Says(text, victim.Terms.Where(t => !t.IsShared).ToList(), victim.Kept);

    /// <summary>The text gives the victim's whole name, in either order.</summary>
    internal static bool Names(PrintPseudonyms.Victim victim, string? text) =>
        Says(text, victim.Terms.Where(t => t.IsExact && victim.FullNames.Contains(PrintPseudonyms.NameKey(t.Text))).ToList(), victim.Kept);

    private static bool Says(string? text, IReadOnlyCollection<ProtectedTerm> terms, IReadOnlySet<string> kept) =>
        !string.IsNullOrEmpty(text) && PseudonymText.Substitute(text, terms, kept) != text;

    private PseudonymSubstitution With(IEnumerable<PrintPseudonyms.Victim> victims, IReadOnlySet<Guid>? named = null) =>
        new(victims.ToDictionary(v => v.Person), _survivorOf, _called, named ?? _named);

    /// <summary>What a row prints for a pseudonym victim's date of birth, address or telephone number.</summary>
    public const string WithheldCell = "Withheld";

    /// <summary>A pseudonym as a row prints it in place of the name, marked so nobody takes it for the name.</summary>
    public static string Named(string pseudonym) => $"{pseudonym} (pseudonym)";

    /// <summary>
    /// A pseudonym the caller may see replaced a victim's name on the output, so a print carries the pseudonym notice. An
    /// output whose only protected victims are on incidents hidden from the caller says nothing of a pseudonym.
    /// </summary>
    public bool ShowsPseudonym => _victims.Values.Any(v => v.ShowsPseudonym);

    /// <summary>
    /// What a row prints in place of a person's name when they are a victim here, matched as <see cref="VictimOf"/> matches: their pseudonym, marked,
    /// or <see cref="PrintPseudonyms.NameWithheld"/>. Null otherwise.
    /// </summary>
    public string? NameCell(Guid? nameId, string? printedName, DateTime? dateOfBirth) => VictimOf(nameId, printedName, dateOfBirth)?.NameCell;

    /// <summary>
    /// The victim a row names; null when none. By the name record, resolved through merges; or, where the record is not the victim's (a duplicate
    /// nobody has merged, or a person typed on an arrest), when a name is one of the victim's full names, in either order, and the date of birth
    /// beside it does not show another person (a namesake born on another day is someone else). So is one written here with a middle name that the
    /// victim's records do not give, or with its initial; one with another middle name is somebody else.
    /// Any name goes that the row gives (<paramref name="printedName"/>), that the record has now or that these reports copied from it, so that a row
    /// which keeps an earlier copy of the person says no more than one which keeps none. The copy an entry keeps does not go where the record has another
    /// name and another date of birth: an entry that was moved from the victim to somebody else keeps the victim's (but see <see cref="VictimListedAs"/>).
    /// A record that is not on these reports is known only where the pseudonyms were loaded to be asked about it (<see cref="PrintPseudonyms.LoadAsync"/>).
    /// <para>
    /// Whoever can be the victim only by what the victim's records said before (roadmap 1.29, D17) is given as <see cref="PrintPseudonyms.Victim.IsPerhaps"/>: withheld, and never
    /// as the victim. Who asks whether a name may be told because it is the victim's asks <see cref="VictimNamedBy"/>.
    /// </para>
    /// </summary>
    public PrintPseudonyms.Victim? VictimOf(Guid? nameId, string? printedName = null, DateTime? dateOfBirth = null)
    {
        if (_victims.Count == 0)
            return null;
        Guid? person = nameId is { } id ? _survivorOf.GetValueOrDefault(id, id) : null;
        if (person is { } own && _victims.TryGetValue(own, out var victim))
            return victim;
        var called = CalledBy(person);
        if (!string.IsNullOrWhiteSpace(printedName) && Called(printedName, dateOfBirth) is { } printed)
            return printed;
        if (called.Select(c => Called(c.Name, c.Born)).FirstOrDefault(v => v is not null) is { } recorded)
            return recorded;
        if (person is { } known && _named.Contains(known))
            return null;
        // A row that gives no date of birth says nothing for a former name where the person's record does say when they were born.
        var born = dateOfBirth ?? called.Select(c => c.Born).FirstOrDefault(b => b is not null);
        return (string.IsNullOrWhiteSpace(printedName) ? null : PerhapsCalled(printedName, born))
            ?? called.Select(c => PerhapsCalled(c.Name, c.Born ?? born)).FirstOrDefault(v => v is not null);
    }

    /// <summary>The victim that somebody is by what is recorded of both now: whoever names them names the victim. Null for one who only can be the victim.</summary>
    public Guid? VictimNamedBy(Guid nameId) => VictimOf(nameId) is { IsPerhaps: false } victim ? victim.Person : null;

    /// <summary>
    /// As <see cref="VictimOf"/> of the record alone, for what the record's own page tells of these reports: also the victim by whose name an entry here lists
    /// the record, whoever its own name and date of birth say that it is. That entry shows the pseudonym, so naming the report beside the record's name would
    /// say whom it stands for.
    /// </summary>
    public PrintPseudonyms.Victim? VictimListedAs(Guid nameId)
    {
        var known = VictimOf(nameId);
        if (known is { IsPerhaps: false })
            return known;
        var called = CalledBy(_survivorOf.GetValueOrDefault(nameId, nameId));
        return called.Select(c => Called(c.Name, c.BornByCopy)).FirstOrDefault(v => v is not null)
            ?? known ?? called.Select(c => PerhapsCalled(c.Name, c.BornByCopy ?? c.Born)).FirstOrDefault(v => v is not null);
    }

    private List<(string Name, DateTime? Born, DateTime? BornByCopy)> CalledBy(Guid? person) =>
        person is { } record && _called is not null ? _called(record).ToList() : [];

    /// <summary>The victim one of whose full names it is, where the date of birth beside it does not show another person.</summary>
    private PrintPseudonyms.Victim? Called(string name, DateTime? born)
    {
        var key = PrintPseudonyms.NameKey(name);
        return _victims.Values.FirstOrDefault(v => v.IsCalled(key, born));
    }

    /// <summary>The victim whom somebody by this name can be by what the victim's records said before, as a row shows them.</summary>
    private PrintPseudonyms.Victim? PerhapsCalled(string name, DateTime? born)
    {
        var key = PrintPseudonyms.NameKey(name);
        return _victims.Values.FirstOrDefault(v => v.PerhapsCalled(key, born))?.Perhaps();
    }

    /// <summary>No victim here.</summary>
    public bool IsNothing => _victims.Count == 0;

    /// <summary>The same for everybody here but <paramref name="people"/>, by <see cref="PrintPseudonyms.Victim.Person"/>.</summary>
    internal PseudonymSubstitution Without(IReadOnlySet<Guid> people) =>
        people.Count == 0 ? this : With(_victims.Values.Where(v => !people.Contains(v.Person)));

    /// <summary>
    /// The same for a text in a packet that names other people itself, <paramref name="named"/>, and is about one of them, <paramref name="subject"/>. Their
    /// own records can be on none of the incidents here, so nothing kept their names apart from a victim's who shares a word of one:
    /// <list type="bullet">
    /// <item>the whole name of each stays, and the shared word alone is withheld without the pseudonym, as beside anybody on the victim's own
    /// report (<see cref="ProtectedTerm.IsShared"/>; the owner's ruling on #508);</item>
    /// <item>the subject's surname and first name stay by themselves too. The text is about them, so a mark where the reader expects their name would say
    /// that a victim is called that, as in a case's name (<see cref="TextWithCodes"/>).</item>
    /// </list>
    /// A victim's whole name never stays, but for one they had before that is now one of these people's (roadmap 1.29, D17), nor does anything for one of
    /// <paramref name="named"/> who is the victim. Who only can be the victim is named by the packet all the same, and no row of theirs is withheld.
    /// </summary>
    internal PseudonymSubstitution Beside(IEnumerable<PrintPseudonyms.AskedAbout> named, Guid subject)
    {
        var others = IsNothing ? [] : named.Where(n => VictimNamedBy(n.Person) is null).ToList();
        if (others.Count == 0)
            return this;
        var words = others.SelectMany(n => new[] { n.Last, n.First, n.Middle }).SelectMany(PrintPseudonyms.Words).ToHashSet(StringComparer.Ordinal);
        var kept = others.SelectMany(n => n.WholeNames).ToList();
        var called = others.Where(n => n.Person == subject).Select(n => $"{n.First} {n.Last}").FirstOrDefault();
        return With(_victims.Values.Select(v => v with
        {
            Terms = TermsBeside(v.Terms, v.FullNames, called)
                .Select(t => (t.IsExact && !v.FullNames.Contains(PrintPseudonyms.NameKey(t.Text)) && PrintPseudonyms.Words(t.Text).All(words.Contains)) || CanMeanOne(v, t, kept)
                    ? t with { Replacement = null, IsShared = true } : t).ToList(),
            Kept = v.Kept.Union(kept, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase),
        }), others.Select(n => n.Person).ToHashSet());
    }

    /// <summary>The same with <see cref="PseudonymText.Withheld"/> in a text wherever a pseudonym, or that a name is withheld, would stand.</summary>
    internal PseudonymSubstitution WithoutPseudonyms() => With(_victims.Values.Select(v => v with
    {
        NameCell = PrintPseudonyms.NameWithheld,
        ShowsPseudonym = false,
        Terms = v.Terms.Select(t => t with { Replacement = null }).ToList(),
    }));

    /// <summary>The victims here.</summary>
    public IEnumerable<PrintPseudonyms.Victim> Victims => _victims.Values;

    /// <summary>
    /// The location or address is one recorded for a victim here (by location record, or by its street line or the name or
    /// description it leads with): a print withholds it, even as the incident's or the arrest's location or as someone
    /// else's address.
    /// </summary>
    public bool IsVictimAddress(Guid? locationId, string? address) => VictimsAtAddress(locationId, address).Count > 0;

    /// <summary>
    /// A record's location as an output prints it: withheld at a victim's address, and with the victims' names replaced in what
    /// somebody typed about the place (roadmap 1.12: "Trailer behind Rhea Complainanta's house"). In the street and the city behind
    /// that, a word of the name is theirs, as in <see cref="Address"/>. Null stays null.
    /// </summary>
    public string? PlaceCell(Guid? locationId, PrintedPlace? place) =>
        IsVictimAddress(locationId, place?.Text) || IsVictimAddress(null, place?.OneLine)
            ? WithheldCell
            : place is { Typed: { } typed, Text: var text } && _terms.Count > 0 ? TypedPlace(text, typed) : place?.Text;

    private string? TypedPlace(string text, string typed) => text.StartsWith(typed, StringComparison.Ordinal)
        ? Text(typed) + AddressWithout(text[typed.Length..], _terms, _kept, AllNames(), plain: [(0, text.Length - typed.Length)])
        : Text(text);

    /// <summary>
    /// As <see cref="PlaceCell"/>, for an address a report copied, which does not say what kind of place it was
    /// (<see cref="Address"/>).
    /// </summary>
    public string? AddressCell(Guid? locationId, string? address) => IsVictimAddress(locationId, address) ? WithheldCell : Address(address);

    /// <summary>
    /// An address that is not a victim's, with what it tells of one replaced: their full name wherever it is, and as
    /// <see cref="Text"/> except where the address is plainly a street, a unit or the city
    /// (<see cref="AddressLines.PlainStretches"/>). There a word of the name is the street's ("12 Oak St"), and a pseudonym in its
    /// place would say that the victim is called Oak.
    /// </summary>
    public string? Address(string? address) =>
        address is null || _terms.Count == 0 ? address : AddressWithout(address, _terms, _kept, AllNames(), AddressLines.PlainStretches(address));

    /// <summary>As <see cref="Address"/>, for the terms of one victim.</summary>
    internal static string AddressWithout(PrintPseudonyms.Victim victim, string address) =>
        AddressWithout(address, victim.Terms, victim.Kept, victim.AllNames.ToHashSet(), AddressLines.PlainStretches(address));

    private static string AddressWithout(string address, IReadOnlyCollection<ProtectedTerm> terms, IReadOnlyCollection<string> kept,
        IReadOnlySet<string> fullNames, IReadOnlyList<(int Start, int End)> plain) =>
        PseudonymText.Substitute(address, terms, kept, (term, start, end) =>
            plain.FirstOrDefault(p => p.Start <= start && end <= p.End) is { End: > 0 } stretch
            // A name, or the victim's own street without the number: "Larkspur Ln" in somebody else's "4521 Larkspur Ln". With its
            // number it is the victim's wherever it stands ("4416-4418 Larkspur Ln").
            && (term.IsExact
                ? !fullNames.Contains(PrintPseudonyms.NameKey(term.Text))
                : start != stretch.Start && !char.IsAsciiDigit(term.Text.TrimStart().FirstOrDefault())));

    private HashSet<string> AllNames() => _victims.Values.SelectMany(v => v.AllNames).ToHashSet();

    /// <summary>The phone number is one recorded for a victim here (by its last seven digits).</summary>
    public bool IsVictimPhone(string? phone) => VictimsWithPhone(phone).Count > 0;

    /// <summary>The victims here whose recorded phones <paramref name="phone"/> is.</summary>
    public IReadOnlyList<PrintPseudonyms.Victim> VictimsWithPhone(string? phone) =>
        _victims.Count == 0 || PrintPseudonyms.PhoneKey(phone) is not { } key ? [] : _victims.Values.Where(v => v.Phones.Contains(key)).ToList();

    /// <summary>The victims here whose recorded address the location or address is (<see cref="IsVictimAddress"/>).</summary>
    public IReadOnlyList<PrintPseudonyms.Victim> VictimsAtAddress(Guid? locationId, string? address)
    {
        if (_victims.Count == 0)
            return [];
        var lines = AddressLines.Leads(address).Select(PrintPseudonyms.NormaliseStreet).ToHashSet(StringComparer.Ordinal);
        return _victims.Values.Where(v => (locationId is { } id && v.LocationIds.Contains(id)) || v.Streets.Overlaps(lines)).ToList();
    }

    /// <summary>
    /// The victims here whose vehicle it is, by its record or else by its plate or VIN (<see cref="VictimVehicles"/>): its record and
    /// numbers would say who they are.
    /// </summary>
    public IReadOnlyList<PrintPseudonyms.Victim> VictimsWithVehicle(Guid? vehicleId, string? plate = null, string? vin = null) =>
        _victims.Values.Where(v => v.Vehicles.Holds(vehicleId, plate, vin)).ToList();

    /// <summary>The vehicle is a victim's here: a print gives no record, plate, VIN or owner-applied number of it.</summary>
    public bool IsVictimVehicle(Guid? vehicleId, string? plate = null, string? vin = null) => VictimsWithVehicle(vehicleId, plate, vin).Count > 0;

    /// <summary>The text with the victims' names, phones, street lines, dates of birth and vehicles' numbers replaced; null stays null.</summary>
    public string? Text(string? text) =>
        text is null || _terms.Count == 0 ? text : PseudonymText.Substitute(text, (IReadOnlyCollection<ProtectedTerm>)_terms, (IReadOnlyCollection<string>)_kept);

    /// <summary>
    /// The same for text that is, or may quote, an id another system gave: one that holds a victim's details, a name run together included, is
    /// withheld whole (<see cref="PseudonymCodes"/>).
    /// </summary>
    /// <param name="calledAfter">
    /// The surname, or the business name, of somebody else, shown beside the text, whom the text is called after, as a case is after its defendant ("State v. Harlowe").
    /// It stays where it is a victim's too: a mark where the reader expects it would say so. A victim's whole name never does.
    /// </param>
    public string? TextWithCodes(string? text, string? calledAfter = null)
    {
        if (text is null || _terms.Count == 0)
            return text;
        var terms = TermsBeside(_terms, AllNames(), calledAfter);
        return PseudonymText.Substitute(PseudonymCodes.Substitute(text, terms), terms, (IReadOnlyCollection<string>)_kept);
    }

    /// <summary>The terms without the parts of a name, a whole one never, that have no word but those of <paramref name="surname"/>.</summary>
    internal static IReadOnlyCollection<ProtectedTerm> TermsBeside(IReadOnlyCollection<ProtectedTerm> terms, IReadOnlySet<string> fullNames, string? surname)
    {
        var words = PrintPseudonyms.Words(surname).ToHashSet(StringComparer.Ordinal);
        return words.Count == 0 ? terms : terms
            .Where(t => !t.IsExact || fullNames.Contains(PrintPseudonyms.NameKey(t.Text)) || !PrintPseudonyms.Words(t.Text).All(words.Contains)).ToList();
    }

    /// <summary>
    /// An incident summary cut short at <paramref name="maxLength"/> when it was stored, as an output prints it: substituted
    /// from <paramref name="whole"/> description and cut after, where it was read (<see cref="PrintPseudonyms.WholeDescriptionsAsync"/>);
    /// otherwise, when there is a victim here and the summary was cut, with its cut word dropped first, since part of a name
    /// is not found.
    /// </summary>
    public string? Summary(string? summary, string? whole, int maxLength)
    {
        if (whole is not null && Text(whole) is { } text)
            return text.Length > maxLength ? text[..maxLength] : text;
        if (summary is null || IsNothing || summary.Length < maxLength)
            return Text(summary);
        var cut = summary.LastIndexOfAny([' ', '\n', '\r', '\t']);
        return Text((cut > 0 ? summary[..cut] : string.Empty) + "\u2026");
    }

    /// <summary>
    /// As <see cref="Text"/>, but a word of a victim's name that someone else on the record carries too (<see
    /// cref="ProtectedTerm.IsShared"/>) stays as written: the correction a holder saves into the record (roadmap 1.27), which
    /// must not delete another person's name. So does a vehicle's plate or VIN: it is a fact of the case, which the screens go on
    /// withholding from a user who may not see the victim's name.
    /// </summary>
    public string? Corrected(string? text) =>
        text is null || _terms.Count == 0
            ? text
            : PseudonymText.Substitute(text, _terms.Where(t => t is { IsShared: false, IsVehicleNumber: false }).ToList(), (IReadOnlyCollection<string>)_kept);

    /// <summary>
    /// The text with what <see cref="Text"/> replaces masked character for character (<see cref="PseudonymText.Mask"/>), so
    /// offsets into it are offsets into the text; null stays null.
    /// </summary>
    public string? Masked(string? text) =>
        text is null || _terms.Count == 0 ? text : PseudonymText.Mask(text, (IReadOnlyCollection<ProtectedTerm>)_terms, (IReadOnlyCollection<string>)_kept);
}
