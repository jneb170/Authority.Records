using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Release.Pseudonyms;

internal sealed partial class ScreenPseudonyms
{
    /// <summary>
    /// What a search of the location index by a place's name shows this caller (roadmap 1.12 PR 4), decided as a search of the name
    /// index is (<see cref="ForNameSearchAsync"/>): a home known as "Littlewren residence" would answer who lives there to a caller
    /// who typed the protected name. Which names are hidden is decided as the screens decide it (<see cref="ForPlacesAsync"/>), so that a
    /// name the caller is shown finds its place and one that finds nothing is not shown.
    /// </summary>
    /// <param name="settings">The agency's settings when the caller has read them already.</param>
    public static async Task<PlaceNameScreen> ForPlaceNameSearchAsync(
        IApplicationDbContext db, ICurrentUserContext user, CancellationToken cancellationToken, AgencySettings? settings = null) =>
        await ForPlaceNameSearchAsync(db, await ForNameSearchAsync(db, user, cancellationToken, settings), cancellationToken);

    /// <summary>The same, for a caller that has the name search's answer already.</summary>
    public static async Task<PlaceNameScreen> ForPlaceNameSearchAsync(
        IApplicationDbContext db, NameSearchScreen names, CancellationToken cancellationToken) =>
        names.ListsNoName
            ? PlaceNameScreen.NoPlaceName
            : new PlaceNameScreen(
                await NamesOfTheirsAsync(db, names.LeftOut, cancellationToken),
                await NamesOfTheirsAsync(db, names.ShownToHolder, cancellationToken),
                names);

    /// <summary>
    /// What the screens show this caller of what somebody typed about <paramref name="places"/> (roadmap 1.12, 1.27): a name a place has
    /// for a protected person whose name the caller may not see is left out, and in its description, comments and one-line address that
    /// person's name is replaced. A place nobody typed anything about costs no read.
    /// </summary>
    /// <param name="names">What a name search shows the caller, when it has been read already.</param>
    public static async Task<PlaceWords> ForPlacesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<PlaceTyped> places, CancellationToken cancellationToken,
        NameSearchScreen? names = null)
    {
        var typed = places.Where(p => p.MayNameSomebody).ToList();
        if (typed.Count == 0)
            return PlaceWords.AsRecorded;
        if (names is null)
        {
            // Most agencies protect few people, and many nobody: one read says so.
            if (db.Access.AgencyId != Guid.Empty && !await InForce(db).AnyAsync(cancellationToken))
                return PlaceWords.AsRecorded;
            names = await ForNameSearchAsync(db, user, cancellationToken);
        }
        if (names.ListsNoName)
            return PlaceWords.NoneShown;

        var ids = typed.Select(p => p.Id).Distinct().ToList();
        var hidden = await PeopleAtAsync(db, names.LeftOut, ids, cancellationToken);
        var shown = await PeopleAtAsync(db, names.ShownToHolder, ids, cancellationToken);
        if (hidden.Count == 0 && shown.Count == 0)
            return PlaceWords.AsRecorded;
        var pseudonyms = shown.Count == 0
            ? new Dictionary<Guid, IReadOnlyList<(Guid PseudonymId, Guid IncidentId)>>()
            : await PseudonymsProtectingAsync(db, shown.SelectMany(g => g).Select(p => p.NameId).Distinct().ToList(), cancellationToken);

        // Every name of a place that has one hidden: the next is shown first, and an address can begin with any of them.
        var named = hidden.Select(g => g.Key).ToList();
        var others = named.Count == 0
            ? []
            : await db.LocationPlaceNames.AsNoTracking()
                .Where(n => named.Contains(n.LocationId))
                .Select(n => new { n.LocationId, n.SortOrder, n.Name }).ToListAsync(cancellationToken);
        var typedAt = typed.DistinctBy(p => p.Id).ToDictionary(p => p.Id);
        return new PlaceWords(hidden.Select(g => g.Key).Union(shown.Select(g => g.Key)).ToDictionary(id => id, id => new PlaceWords.Place(
            LocationPlaceName.List(typedAt[id].FirstName, others.Where(o => o.LocationId == id).Select(o => (o.SortOrder, o.Name))),
            hidden[id].Select(p => NamesOf(p.Facts)).ToList(),
            shown[id].Select(p => (NamesOf(p.Facts),
                (IReadOnlyList<Guid>)pseudonyms.GetValueOrDefault(p.NameId, []).Select(x => x.PseudonymId).ToList())).ToList(),
            typedAt[id].Street, typedAt[id].City)));
    }

    /// <inheritdoc cref="ForPlacesAsync(IApplicationDbContext, ICurrentUserContext, IEnumerable{PlaceTyped}, CancellationToken, NameSearchScreen?)"/>
    public static Task<PlaceWords> ForPlacesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<LocationReadModel> places, CancellationToken cancellationToken,
        NameSearchScreen? names = null) =>
        ForPlacesAsync(db, user, places.Select(PlaceTyped.Of), cancellationToken, names);

    /// <inheritdoc cref="ForPlacesAsync(IApplicationDbContext, ICurrentUserContext, IEnumerable{PlaceTyped}, CancellationToken, NameSearchScreen?)"/>
    public static Task<PlaceWords> ForPlacesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<Location> places, CancellationToken cancellationToken) =>
        ForPlacesAsync(db, user, places.Select(PlaceTyped.Of), cancellationToken);

    /// <summary>
    /// The places a file's rows give. The file has replaced the names that each row's own record protects (<see cref="PseudonymSubstitution.PlaceCell"/>);
    /// a place can also name somebody protected by another record, whom the file then shows this caller no more than the screen does.
    /// </summary>
    /// <returns>For a location, its text as recorded and that text as the row's own record leaves it: what the file says.</returns>
    public static async Task<Func<Guid?, string, string?, string?>> ForPlaceCellsAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<Guid?> locationIds, CancellationToken cancellationToken)
    {
        var ids = locationIds.OfType<Guid>().Distinct().ToList();
        var places = ids.Count == 0
            ? []
            : await db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id)).ToDictionaryAsync(l => l.Id, cancellationToken);
        var words = await ForPlacesAsync(db, user, places.Values, cancellationToken);
        return (at, recorded, cell) => at is not { } id || cell is null ? cell
            // Hidden from the caller since the row was read.
            : !places.TryGetValue(id, out var place) ? PseudonymSubstitution.WithheldCell
            : cell == recorded ? LocationAddressText.Format(place, words)
            : words.Address(id, cell);
    }

    /// <summary>
    /// The addresses a report's or a field contact's copies of people hold, as this caller is shown them. A copy begins with the name of the
    /// place, and somebody else can live in the home of a person protected on another report: whoever's copy it is, that person's name is
    /// left out as the place's own screen leaves it out. Decided by the places the person's name record has as an address, now or before.
    /// </summary>
    /// <param name="copies">Each copy's person and the address it holds.</param>
    /// <returns>What a copy of the person's address shows, or any other text of it.</returns>
    public static async Task<Func<Guid, string?, string?>> ForCopiedAddressesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<(Guid NameId, string? Address)> copies, CancellationToken cancellationToken)
    {
        var typed = copies.Where(c => AddressLines.MayHoldAPlaceName(c.Address)).ToList();
        if (typed.Count == 0)
            return (_, address) => address;
        // Read to decide: whether the caller can open the person's record or their place's changes nothing about whose home it is.
        var nameIds = typed.Select(c => c.NameId).Distinct().ToList();
        var primary = await db.Names.AsNoTracking().ReadToDecide(db.Access)
            .Where(n => nameIds.Contains(n.Id) && n.PrimaryLocationId != null)
            .Select(n => new { NameId = n.Id, LocationId = n.PrimaryLocationId!.Value }).ToListAsync(cancellationToken);
        var addresses = await (
            from n in db.Names.AsNoTracking().ReadToDecide(db.Access)
            from a in n.Addresses
            where nameIds.Contains(n.Id)
            select new { NameId = n.Id, a.LocationId }).ToListAsync(cancellationToken);
        var homes = primary.Concat(addresses).Distinct().ToLookup(h => h.NameId, h => h.LocationId);
        var ids = homes.SelectMany(h => h).Distinct().ToList();
        var places = await db.Locations.AsNoTracking().ReadToDecide(db.Access).Where(l => ids.Contains(l.Id))
            .Select(l => new { l.Id, l.CommonPlaceName, l.StreetAddress, l.City }).ToDictionaryAsync(l => l.Id, cancellationToken);
        var words = await ForPlacesAsync(db, user,
            typed.SelectMany(c => homes[c.NameId].Select(places.GetValueOrDefault).Where(l => l is not null)
                .Select(l => new PlaceTyped(l!.Id, l.CommonPlaceName, null, null, c.Address, l.StreetAddress, l.City))), cancellationToken);
        return (nameId, address) => homes[nameId].Aggregate(address, (shown, home) => words.Address(home, shown));
    }

    /// <summary>
    /// The names that the protected people's own places (<see cref="PeopleAtAsync"/>) have for them: each holds a part of their name.
    /// The place's other names are not theirs, nor is another place with the same word in its name ("Park Elementary").
    /// </summary>
    private static async Task<PlaceNameScreen.Theirs> NamesOfTheirsAsync(
        IApplicationDbContext db, ProtectedNames? people, CancellationToken cancellationToken)
    {
        var peopleAt = await PeopleAtAsync(db, people, among: null, cancellationToken);
        if (peopleAt.Count == 0)
            return PlaceNameScreen.Theirs.None;
        var locations = peopleAt.Select(g => g.Key).ToList();
        var namesAt = peopleAt.ToDictionary(g => g.Key, g => g.SelectMany(p => NamesOf(p.Facts)).Distinct().ToList());
        bool IsTheirs(Guid location, string name) => Holds(name, namesAt[location]);

        var first = await db.LocationReadModels.AsNoTracking()
            .Where(l => locations.Contains(l.Id) && l.CommonPlaceName != null)
            .Select(l => new { l.Id, Name = l.CommonPlaceName! })
            .ToListAsync(cancellationToken);
        var rows = await db.LocationPlaceNames.AsNoTracking()
            .Where(n => locations.Contains(n.LocationId)).OrderBy(n => n.SortOrder)
            .Select(n => new { n.Id, n.LocationId, n.SortOrder, n.Name })
            .ToListAsync(cancellationToken);
        var theirRows = rows.Where(r => IsTheirs(r.LocationId, r.Name)).ToList();
        return new PlaceNameScreen.Theirs(
            first.Where(l => IsTheirs(l.Id, l.Name)).ToDictionary(
                l => l.Id, l => rows.FirstOrDefault(r => r.LocationId == l.Id && r.SortOrder > 0 && !theirRows.Contains(r))?.Name),
            theirRows.Select(r => r.Id).ToHashSet(),
            theirRows.Select(r => r.LocationId).ToHashSet());
    }

    /// <summary>
    /// The protected people's own places, each with those whose it is: a location their name records give as an address, now or before,
    /// or that a record of theirs is at (<see cref="PlacesOfAsync"/>). Read to decide: the names, their addresses and where those
    /// records are, whatever the caller can read.
    /// </summary>
    /// <param name="among">Only these locations; null for all of them.</param>
    private static async Task<ILookup<Guid, (Guid NameId, ReleaseDecideReads.NameFacts Facts)>> PeopleAtAsync(
        IApplicationDbContext db, ProtectedNames? people, IReadOnlyCollection<Guid>? among, CancellationToken cancellationToken)
    {
        var none = Array.Empty<(Guid Location, Guid NameId, ReleaseDecideReads.NameFacts Facts)>();
        if (people is null || people.Ids.Count == 0)
            return none.ToLookup(x => x.Location, x => (x.NameId, x.Facts));

        // A record merged into one of theirs keeps the address and the name it had: the home can be known by either.
        var mergedInto = await MergedIntoAsync(db, people.Ids, cancellationToken);
        var ids = people.Ids.Union(mergedInto.Keys).ToList();
        var places = await PlacesOfAsync(db, ids, among, cancellationToken);
        if (places.Count == 0)
            return none.ToLookup(x => x.Location, x => (x.NameId, x.Facts));

        // Of those people only, every record that stands for them.
        Guid Survivor(Guid id)
        {
            for (var hops = 0; hops < 2 * MaxMerges && mergedInto.TryGetValue(id, out var into); hops++)
                id = into;
            return id;
        }
        var tied = places.Select(p => Survivor(p.NameId)).ToHashSet();
        var (facts, survivorOf) = await ReleaseDecideReads.NamesAsync(
            db, db.Access, ids.Where(id => tied.Contains(Survivor(id))).ToList(), cancellationToken);
        // The surviving record answers for the names of every one merged into it.
        return places.SelectMany(x => new[] { x.NameId, survivorOf.GetValueOrDefault(x.NameId, x.NameId) }.Distinct()
                .Where(facts.ContainsKey).Select(id => (x.Location, NameId: id, Facts: facts[id])))
            .DistinctBy(x => (x.Location, x.NameId))
            .ToLookup(x => x.Location, x => (x.NameId, x.Facts));
    }

    /// <summary>
    /// Every record merged into one of the names, at any link of a chain, with the one it went into: <see cref="VictimNamesAsync"/>
    /// follows merges to the record that survives, and this back to those that did not.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, Guid>> MergedIntoAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var links = new Dictionary<Guid, Guid>();
        var batch = nameIds.ToList();
        for (var hops = 0; batch.Count > 0 && hops < 2 * MaxMerges; hops++)
        {
            var into = batch;
            batch = (await db.Names.AsNoTracking().ReadToDecide(db.Access)
                    .Where(n => n.MergedIntoNameId != null && into.Contains(n.MergedIntoNameId.Value))
                    .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                    .ToListAsync(cancellationToken))
                .Where(n => links.TryAdd(n.Id, n.Into)).Select(n => n.Id).ToList();
        }
        return links;
    }

    /// <summary>
    /// Where the agency's records put these people: the addresses on their name records, removed ones too, the incidents that protect
    /// them (by the name the pseudonym was given for, which a relink leaves behind) or that they are a person on, the arrests, citations
    /// and field contacts linked to an incident that protects them, whose screens name them by the pseudonym, their own arrests and
    /// citations, and the field contacts they were stopped in. A home is often recorded only as the place of a report.
    /// </summary>
    private static async Task<IReadOnlyList<(Guid Location, Guid NameId)>> PlacesOfAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> nameIds, IReadOnlyCollection<Guid>? among, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var inForce = InForce(db).Where(p => nameIds.Contains(p.NameId));
        var protecting =
            from p in inForce
            join i in db.Incidents.AsNoTracking().ReadToDecide(access) on p.OwnerId equals i.Id
            where i.LocationId != null
            select new { LocationId = i.LocationId!.Value, p.NameId };
        var personOn =
            from v in db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            join i in db.Incidents.AsNoTracking().ReadToDecide(access) on v.OwnerId equals i.Id
            where v.OwnerType == InvolvementOwnerTypes.Incident && i.LocationId != null && nameIds.Contains(v.NameId)
            select new { LocationId = i.LocationId!.Value, v.NameId };
        var arrests = db.Arrests.AsNoTracking().ReadToDecide(access)
            .Where(a => a.LocationId != null && a.NameId != null && nameIds.Contains(a.NameId.Value))
            .Select(a => new { LocationId = a.LocationId!.Value, NameId = a.NameId!.Value });
        var citations = db.Citations.AsNoTracking().ReadToDecide(access)
            .Where(c => c.LocationId != null && c.DefendantNameId != null && nameIds.Contains(c.DefendantNameId.Value))
            .Select(c => new { LocationId = c.LocationId!.Value, NameId = c.DefendantNameId!.Value });
        var contacts =
            from c in db.FieldContacts.AsNoTracking().ReadToDecide(access)
            from p in c.Persons
            where c.LocationId != null && p.NameId != null && nameIds.Contains(p.NameId.Value)
            select new { LocationId = c.LocationId!.Value, NameId = p.NameId!.Value };
        var linkedArrests =
            from p in inForce
            join l in db.IncidentArrestLinks.AsNoTracking() on p.OwnerId equals l.IncidentId
            join a in db.Arrests.AsNoTracking().ReadToDecide(access) on l.ArrestId equals a.Id
            where a.LocationId != null
            select new { LocationId = a.LocationId!.Value, p.NameId };
        var linkedCitations =
            from p in inForce
            join l in db.IncidentCitationLinks.AsNoTracking() on p.OwnerId equals l.IncidentId
            join c in db.Citations.AsNoTracking().ReadToDecide(access) on l.CitationId equals c.Id
            where c.LocationId != null
            select new { LocationId = c.LocationId!.Value, p.NameId };
        var linkedContacts =
            from c in db.FieldContacts.AsNoTracking().ReadToDecide(access)
            from l in c.Links
            join p in inForce on l.RecordId equals p.OwnerId
            where c.LocationId != null && l.RecordType == InvolvementOwnerTypes.Incident
            select new { LocationId = c.LocationId!.Value, p.NameId };
        var addresses =
            from n in db.Names.AsNoTracking().ReadToDecide(access)
            from a in n.Addresses
            where nameIds.Contains(n.Id)
            select new { a.LocationId, NameId = n.Id };
        var primary = db.Names.AsNoTracking().ReadToDecide(access)
            .Where(n => nameIds.Contains(n.Id) && n.PrimaryLocationId != null)
            .Select(n => new { LocationId = n.PrimaryLocationId!.Value, NameId = n.Id });
        var secondary = db.Names.AsNoTracking().ReadToDecide(access)
            .Where(n => nameIds.Contains(n.Id) && n.SecondaryLocationId != null)
            .Select(n => new { LocationId = n.SecondaryLocationId!.Value, NameId = n.Id });

        var places = protecting.Concat(personOn).Concat(arrests).Concat(citations).Concat(contacts)
            .Concat(linkedArrests).Concat(linkedCitations).Concat(linkedContacts)
            .Concat(addresses).Concat(primary).Concat(secondary);
        if (among is not null)
            places = places.Where(x => among.Contains(x.LocationId));
        return (await places.Distinct().ToListAsync(cancellationToken)).Select(x => (x.LocationId, x.NameId)).ToList();
    }

    /// <summary>
    /// Whether the place's name holds one of the person's names, or a word that names them by itself. One of four letters or more counts
    /// inside a longer word and however it is spaced ("The Joneses", "VanDyke's" for Van Dyke), as the search would find it there; a
    /// shorter one only whole or as a plural, since "Lee" is in "Fleet St Diner" too.
    /// </summary>
    internal static bool IsNamedFor(string placeName, ReleaseDecideReads.NameFacts person) => Holds(placeName, NamesOf(person));

    /// <summary>The person's names and aliases and the words that name them by themselves, as match keys write them, for <see cref="Holds"/>.</summary>
    internal static IReadOnlyList<string> NamesOf(ReleaseDecideReads.NameFacts person) =>
        person.Aliases.Append((Last: person.LastOrBusinessName, First: person.FirstName, Middle: person.MiddleName))
            .SelectMany(n => new[] { n.Last, n.First, n.Middle })
            .SelectMany(part => PrintPseudonyms.WordsWithin(part).Prepend(part))
            .Select(LocationMatchKeyBuilder.Text).OfType<string>()
            // An initial names nobody.
            .Where(name => name.Length > 1).Distinct().ToList();

    /// <summary><see cref="IsNamedFor"/> for a text of any kind.</summary>
    internal static bool Holds(string? text, IReadOnlyList<string> names)
    {
        // Not the match key, which is cut: a comment can name the person at its end.
        if (LocationMatchKeyBuilder.WholeText(text) is not { } place)
            return false;
        var (words, run) = ($" {place} ", place.Replace(" ", "", StringComparison.Ordinal));
        return names.Any(name => name.Replace(" ", "", StringComparison.Ordinal) is { Length: >= 4 } spelled
            ? run.Contains(spelled, StringComparison.Ordinal)
            : new[] { name, name + "S", name + "ES" }.Any(n => words.Contains($" {n} ", StringComparison.Ordinal)));
    }
}

/// <summary>
/// What a search by a place's name shows its caller (<see cref="ScreenPseudonyms.ForPlaceNameSearchAsync(IApplicationDbContext, ICurrentUserContext, CancellationToken, AgencySettings?)"/>).
/// The search passes the part of its query that matches the first name through <see cref="ByFirstName"/> and the names it compares through
/// <see cref="Names"/>, before counting and paging, and the rows it returns to <see cref="Shown"/>. The place is still found by its other names
/// and its street, as the index is open to everyone who reads locations.
/// </summary>
internal sealed class PlaceNameScreen
{
    /// <summary>No place by its name: the caller works in no agency, whose pseudonyms decide.</summary>
    public static readonly PlaceNameScreen NoPlaceName = new(Theirs.None, Theirs.None, null);

    private readonly Theirs _leftOut;
    private readonly IReadOnlySet<Guid> _shownToHolder;

    /// <param name="leftOut">The names that find nothing for this caller.</param>
    /// <param name="shownToHolder">For a holder of <see cref="Permissions.RecordsPseudonym"/>: those a protected person's places have for them.</param>
    /// <param name="people">What a name search shows the caller; null for one who finds no place by its name.</param>
    internal PlaceNameScreen(Theirs leftOut, Theirs shownToHolder, NameSearchScreen? people)
    {
        _leftOut = leftOut;
        _shownToHolder = shownToHolder.First.Keys.Concat(shownToHolder.RowsAt).ToHashSet();
        People = people;
    }

    /// <summary>What a name search shows the caller, for the words of the places found (<see cref="ScreenPseudonyms.ForPlacesAsync(IApplicationDbContext, ICurrentUserContext, IEnumerable{PlaceTyped}, CancellationToken, NameSearchScreen?)"/>).</summary>
    public NameSearchScreen? People { get; }

    /// <summary>
    /// <paramref name="named"/>, a test of a location's first name, as it holds for this caller. Where that name is hidden,
    /// <paramref name="holds"/> tests the one shown first instead; left out by a search that tests every name (<see cref="Names"/>) as well.
    /// </summary>
    public Expression<Func<LocationReadModel, bool>> ByFirstName(Expression<Func<LocationReadModel, bool>> named, Func<string, bool>? holds = null)
    {
        if (People is null)
            return _ => false;
        if (_leftOut.First.Count == 0)
            return named;
        var hidden = _leftOut.First.Keys.ToArray();
        var shown = SearchPredicates.Both(named, l => !hidden.Contains(l.Id));
        if (holds is null)
            return shown;
        var instead = _leftOut.First.Where(f => f.Value is { } next && holds(next)).Select(f => f.Key).ToArray();
        return instead.Length == 0 ? shown : SearchPredicates.Any([shown, l => instead.Contains(l.Id)]);
    }

    /// <summary>The places' names a search compares, as this caller is shown them.</summary>
    public IQueryable<LocationPlaceName> Names(IApplicationDbContext db)
    {
        var names = db.LocationPlaceNames.AsNoTracking();
        if (People is null)
            return names.Where(_ => false);
        if (_leftOut.Rows.Count == 0)
            return names;
        var hidden = _leftOut.Rows.ToArray();
        return names.Where(n => !hidden.Contains(n.Id));
    }

    /// <summary>What a list ordered by the places' names orders by, the first name shown; null when the caller is shown none.</summary>
    public Expression<Func<LocationReadModel, string?>>? Order(IApplicationDbContext db)
    {
        if (People is null)
            return null;
        if (_leftOut.First.Count == 0)
            return l => l.CommonPlaceName;
        var hidden = _leftOut.First.Keys.ToArray();
        var names = Names(db);
        return l => hidden.Contains(l.Id)
            ? names.Where(n => n.LocationId == l.Id && n.SortOrder > 0).OrderBy(n => n.SortOrder).Select(n => n.Name).FirstOrDefault()
            : l.CommonPlaceName;
    }

    /// <summary>
    /// The locations a response shows. Where one is named for a protected person, what a holder typed can be that name, so the
    /// request's audit row keeps it only as its token, as a name search's does (<see cref="AuditScope.WithholdTypedCriteria"/>).
    /// </summary>
    public void Shown(IEnumerable<Guid> locationIds)
    {
        if (_shownToHolder.Count > 0 && locationIds.Any(_shownToHolder.Contains))
            AuditScope.Current?.WithholdTypedCriteria();
    }

    /// <summary>The same for a search that shows what is at the places found and not the places.</summary>
    public async Task FoundAsync(IQueryable<LocationReadModel> places, CancellationToken cancellationToken)
    {
        if (_shownToHolder.Count == 0)
            return;
        var ids = _shownToHolder.ToArray();
        Shown(await places.Where(l => ids.Contains(l.Id)).Select(l => l.Id).ToListAsync(cancellationToken));
    }

    /// <summary>The names some places have for protected people.</summary>
    /// <param name="First">The locations whose first name is one, each with the name shown first instead, if it has another.</param>
    /// <param name="Rows">The rows of <c>LocationPlaceNames</c> that are one, the first name's included.</param>
    /// <param name="RowsAt">The locations of those rows.</param>
    internal sealed record Theirs(IReadOnlyDictionary<Guid, string?> First, IReadOnlySet<Guid> Rows, IReadOnlySet<Guid> RowsAt)
    {
        public static readonly Theirs None = new(new Dictionary<Guid, string?>(), new HashSet<Guid>(), new HashSet<Guid>());
    }
}
