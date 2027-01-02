using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.DTOs;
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
        return names.ListsNoName ? PlaceWords.NoneShown(typed) : await WordsAsync(db, typed, names.LeftOut, names.ShownToHolder, cancellationToken);
    }

    /// <summary>
    /// What the packet that a case is filed with may say of some places, whoever files it (roadmap 1.12; the owner's ruling of 24 December 2026): the name of a
    /// person protected on the case's own incident stays, and nobody's does who is protected on another. Whether the screens show pseudonyms does not matter, as on a print.
    /// </summary>
    /// <param name="incidentId">The case's incident.</param>
    public static async Task<PlaceWords> ForFilingAsync(
        IApplicationDbContext db, Guid incidentId, IEnumerable<Location> places, CancellationToken cancellationToken)
    {
        var typed = places.Select(PlaceTyped.Of).Where(p => p.MayNameSomebody).ToList();
        if (typed.Count == 0)
            return PlaceWords.AsRecorded;
        var others = await VictimNamesAsync(db, InForce(db).Where(p => p.OwnerId != incidentId), cancellationToken);
        if (others.Ids.Count == 0)
            return PlaceWords.AsRecorded;
        var own = await VictimNamesAsync(db, InForce(db).Where(p => p.OwnerId == incidentId), cancellationToken);
        // The other incident can name them by a record that was merged with the one this case has.
        var theirs = await WithMergedIntoAsync(db, own.Ids, cancellationToken);
        return await WordsAsync(db, typed, new ProtectedNames(others.Ids.Where(id => !theirs.ContainsKey(id)).ToHashSet()), shownToHolder: null, cancellationToken);
    }

    /// <summary>The places' words without the names of <paramref name="leftOut"/>, and with those of <paramref name="shownToHolder"/> recorded where they are shown.</summary>
    private static async Task<PlaceWords> WordsAsync(
        IApplicationDbContext db, IReadOnlyCollection<PlaceTyped> typed, ProtectedNames? leftOut, ProtectedNames? shownToHolder, CancellationToken cancellationToken)
    {
        var ids = typed.Select(p => p.Id).Distinct().ToList();
        var hidden = await PeopleAtAsync(db, leftOut, ids, cancellationToken);
        var shown = await PeopleAtAsync(db, shownToHolder, ids, cancellationToken);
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
            hidden[id].Select(p => p.Names).ToList(),
            shown[id].Select(p => (p.Names,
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
    /// The addresses a report's or a field contact's copies of people hold, as this caller is shown them (<see cref="CopiedAddressWords"/>). These copies do not
    /// say which location they were taken from.
    /// </summary>
    /// <param name="copies">Each copy's person, if it names one, and the address it holds.</param>
    /// <returns>For a copy's person and its address as recorded, what is shown of that address, or of what the record's own pseudonyms leave of it.</returns>
    public static async Task<Func<Guid?, string?, string?, string?>> ForCopiedAddressesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<(Guid? NameId, string? Address)> copies, CancellationToken cancellationToken)
    {
        var words = await ForCopiedAddressesAsync(
            db, user, copies.Select(c => new CopiedAddress(c.NameId, LocationId: null, c.Address)), cancellationToken);
        return (nameId, recorded, left) => words.Address(new CopiedAddress(nameId, LocationId: null, recorded), left);
    }

    /// <summary>The addresses on arrests' and citations' copies of their people, as this caller is shown them.</summary>
    public static Task<CopiedAddressWords> ForCopiedAddressesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<NameSnapshotDto?> copies, CancellationToken cancellationToken) =>
        ForCopiedAddressesAsync(db, user, copies.OfType<NameSnapshotDto>().SelectMany(copy =>
            new[] { copy.PrimaryAddress, copy.SecondaryAddress }.OfType<NameSnapshotAddressDto>()
                .Select(a => new CopiedAddress(copy.SourceNameId, a.LocationId, a.Address))), cancellationToken);

    /// <summary>What this caller is shown of the names in addresses that records copied with their people (<see cref="CopiedAddressWords"/>).</summary>
    public static async Task<CopiedAddressWords> ForCopiedAddressesAsync(
        IApplicationDbContext db, ICurrentUserContext user, IEnumerable<CopiedAddress> copies, CancellationToken cancellationToken)
    {
        // Of a copy's city nothing is recorded, so most addresses ask: where nobody is protected, one read answers.
        var typed = copies.Where(c => AddressLines.MayHoldAPlaceName(c.Text, city: null)).Distinct().ToList();
        if (typed.Count == 0 || (db.Access.AgencyId != Guid.Empty && !await InForce(db).AnyAsync(cancellationToken)))
            return CopiedAddressWords.AsRecorded;
        // Read to decide: whether the caller can open the person's record or their place's changes nothing about whose home it is.
        var unplaced = typed.Where(c => c.LocationId is null).ToList();
        var homes = await AddressesOfAsync(db, unplaced.Select(c => c.NameId).OfType<Guid>().Distinct().ToList(), cancellationToken);
        var said = await PlacesSaidAsync(db, typed.Select(c => c.Text!).Distinct().ToList(), cancellationToken);
        var placesOf = typed.SelectMany(c => (c is { LocationId: null, NameId: { } person } ? homes[person] : []).Union(said[c.Text!]).Select(at => (Copy: c, At: at)))
            .ToLookup(x => x.Copy, x => x.At);
        var ids = placesOf.SelectMany(p => p).Concat(typed.Select(c => c.LocationId).OfType<Guid>()).Distinct().ToList();
        var places = await db.Locations.AsNoTracking().ReadToDecide(db.Access).Where(l => ids.Contains(l.Id))
            .Select(l => new { l.Id, l.CommonPlaceName, l.StreetAddress, l.City }).ToDictionaryAsync(l => l.Id, cancellationToken);
        var words = await ForPlacesAsync(db, user,
            typed.SelectMany(c => (c.LocationId is { } location ? placesOf[c].Prepend(location) : placesOf[c]).Select(places.GetValueOrDefault).Where(l => l is not null)
                .Select(l => new PlaceTyped(l!.Id, l.CommonPlaceName, null, null, c.Text, l.StreetAddress, l.City))), cancellationToken);
        return new CopiedAddressWords(words, placesOf);
    }

    /// <summary>
    /// The locations that each address plainly is: those on a street that it says with the house number, and those that have a name it says. So what it hides does not depend on
    /// whose copy it is, on where that person's name record says they live now, or on the location that the page kept beside an address typed over with another one.
    /// </summary>
    private static async Task<ILookup<string, Guid>> PlacesSaidAsync(
        IApplicationDbContext db, IReadOnlyCollection<string> addresses, CancellationToken cancellationToken)
    {
        var streets = addresses.SelectMany(address => AddressLines.StreetsWithNumber(address).Select(street => (Address: address, Street: street)))
            .Select(x => (x.Address, Number: LocationMatchKeyBuilder.StreetNumberValue(x.Street), Key: LocationMatchKeyBuilder.Street(null, x.Street, null, null)))
            .Where(x => x.Number is not null).ToList();
        // A name can hold a comma, and an address begins with it.
        var names = addresses.SelectMany(address => AddressLines.Parts(address).SelectMany(p => new[] { address[p.Start..p.End], address[..p.End] })
                .Select(LocationMatchKeyBuilder.Text).OfType<string>().Distinct().Select(key => (Address: address, Key: key))).ToList();
        if (names.Count == 0)
            return Array.Empty<string>().ToLookup(a => a, _ => Guid.Empty);

        var numbers = streets.Select(s => s.Number!.Value).Distinct().ToList();
        var numbered = numbers.Count == 0
            ? []
            : await db.Locations.AsNoTracking().ReadToDecide(db.Access)
                .Where(l => l.StreetNumberValue != null && numbers.Contains(l.StreetNumberValue.Value))
                .Select(l => new { l.Id, Number = l.StreetNumberValue!.Value, l.StreetAddress }).ToListAsync(cancellationToken);
        var keys = names.Select(n => n.Key).Distinct().ToList();
        var named = await db.LocationPlaceNames.AsNoTracking()
            .Where(n => n.NameKey != null && keys.Contains(n.NameKey))
            .Select(n => new { n.LocationId, n.NameKey }).ToListAsync(cancellationToken);

        return (from s in streets
                join l in numbered on s.Number equals l.Number
                where PlaceWords.IsOnStreet(s.Key, l.StreetAddress)
                select (s.Address, At: l.Id))
            .Concat(from n in names join l in named on n.Key equals l.NameKey select (n.Address, At: l.LocationId))
            .Distinct().ToLookup(x => x.Address, x => x.At);
    }

    /// <summary>The locations that each person's name record has as an address, now or before.</summary>
    private static async Task<ILookup<Guid, Guid>> AddressesOfAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        if (nameIds.Count == 0)
            return Array.Empty<Guid>().ToLookup(id => id);
        var current = await db.Names.AsNoTracking().ReadToDecide(db.Access)
            .Where(n => nameIds.Contains(n.Id) && (n.PrimaryLocationId != null || n.SecondaryLocationId != null))
            .Select(n => new { n.Id, n.PrimaryLocationId, n.SecondaryLocationId }).ToListAsync(cancellationToken);
        var addresses = await (
            from n in db.Names.AsNoTracking().ReadToDecide(db.Access)
            from a in n.Addresses
            where nameIds.Contains(n.Id)
            select new { NameId = n.Id, a.LocationId }).ToListAsync(cancellationToken);
        var former = await EarlierDetails.HomesAsync(db, nameIds, cancellationToken);
        return current.SelectMany(n => new[] { n.PrimaryLocationId, n.SecondaryLocationId }.OfType<Guid>().Select(at => new { NameId = n.Id, LocationId = at }))
            .Concat(addresses).Concat(former.Select(h => new { h.NameId, h.LocationId })).Distinct().ToLookup(h => h.NameId, h => h.LocationId);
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
        bool IsTheirs(Guid location, string name) => peopleAt[location].Any(p => p.Names.AreIn(name));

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
    /// The protected people's own places, each with the names of those whose it is: a location that is an address of theirs or that a record of
    /// theirs is at (<see cref="PlacesOfAsync"/>). Read to decide: the names, their addresses and where those records are, whatever the caller
    /// can read.
    /// </summary>
    /// <param name="among">Only these locations; null for all of them that have a name.</param>
    private static async Task<ILookup<Guid, (Guid NameId, NamesAtPlace Names)>> PeopleAtAsync(
        IApplicationDbContext db, ProtectedNames? people, IReadOnlyCollection<Guid>? among, CancellationToken cancellationToken)
    {
        var none = Array.Empty<(Guid Location, Guid NameId, NamesAtPlace Names)>().ToLookup(x => x.Location, x => (x.NameId, x.Names));
        if (people is null || people.Ids.Count == 0)
            return none;

        // A record merged into one of theirs keeps the address and the name it had: the home can be known by either.
        var mergedInto = await WithMergedIntoAsync(db, people.Ids, cancellationToken);
        var places = await PlacesOfAsync(db, mergedInto.Keys.ToList(), among, cancellationToken);
        if (places.Count == 0)
            return none;

        // Few of an agency's protected people have such a place, so only their records are read, each with all that were merged with it.
        var persons = places.Select(p => Survivor(p.NameId)).ToHashSet();
        var (facts, survivorOf) = await ReleaseDecideReads.NamesAsync(
            db, db.Access, mergedInto.Keys.Where(id => persons.Contains(Survivor(id))).ToList(), cancellationToken);
        // A home can be known by a name that they had before, or that was typed wrong (roadmap 1.29, D17).
        var earlier = await EarlierDetails.ReadAsync(
            db, mergedInto.Keys.Select(id => (Id: id, Person: Survivor(id))).Where(x => persons.Contains(x.Person)).ToDictionary(x => x.Id, x => x.Person), cancellationToken);
        // The surviving record answers for the names of every one merged into it.
        return places.SelectMany(x => new[] { x.NameId, survivorOf.GetValueOrDefault(x.NameId, x.NameId) }.Distinct()
                .Where(facts.ContainsKey).Select(id => (x.Location, NameId: id, x.IsAddress)))
            .GroupBy(x => (x.Location, x.NameId), x => x.IsAddress)
            .ToLookup(g => g.Key.Location, g => (g.Key.NameId, new NamesAtPlace(
                [.. NamesOf(facts[g.Key.NameId]).Union(WordsOf(earlier.GetValueOrDefault(g.Key.NameId, EarlierDetails.None).Names.Select(n => n.Parts)))],
                IsAddress: g.Any(isAddress => isAddress))));

        Guid Survivor(Guid id)
        {
            for (var hop = 0; hop < 2 * MaxMerges && mergedInto.GetValueOrDefault(id) is { } into; hop++)
                id = into;
            return id;
        }
    }

    /// <summary>
    /// The names and every record merged into one of them, at any link of a chain, each with the record it was merged into:
    /// <see cref="VictimNamesAsync"/> follows merges to the record that survives, and this back to those that did not.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, Guid?>> WithMergedIntoAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var names = nameIds.ToDictionary(id => id, _ => (Guid?)null);
        var batch = names.Keys.ToList();
        for (var hops = 0; batch.Count > 0 && hops < 2 * MaxMerges; hops++)
        {
            var into = batch;
            batch = [];
            foreach (var link in await db.Names.AsNoTracking().ReadToDecide(db.Access)
                         .Where(n => n.MergedIntoNameId != null && into.Contains(n.MergedIntoNameId.Value))
                         .Select(n => new { n.Id, Into = n.MergedIntoNameId!.Value })
                         .ToListAsync(cancellationToken))
            {
                if (!names.ContainsKey(link.Id))
                    batch.Add(link.Id);
                names[link.Id] = link.Into;
            }
        }
        return names;
    }

    /// <summary>
    /// Where the agency's records put these people. Their addresses: those on their name records, removed and changed ones too, and those their arrests
    /// and citations were made with, which stay when the name's own is changed. And where their records are: the incidents that protect them
    /// (by the name the pseudonym was given for, which a relink leaves behind) or that they are a person on, the arrests, citations and field
    /// contacts linked to an incident that protects them, whose screens name them by the pseudonym, their own arrests and citations, and the
    /// field contacts they were stopped in. A home is often recorded only as the place of a report.
    /// </summary>
    /// <param name="among">Only these locations; null for those that have a name.</param>
    private static async Task<IReadOnlyList<(Guid Location, Guid NameId, bool IsAddress)>> PlacesOfAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> nameIds, IReadOnlyCollection<Guid>? among, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var names = db.Names.AsNoTracking().ReadToDecide(access).Where(n => nameIds.Contains(n.Id))
            .Select(n => new { n.Id, n.PrimaryLocationId, n.SecondaryLocationId });
        var rows =
            from n in db.Names.AsNoTracking().ReadToDecide(access)
            from a in n.Addresses
            where nameIds.Contains(n.Id)
            select new { LocationId = (Guid?)a.LocationId, NameId = n.Id, IsAddress = true };
        var arrests =
            from a in db.Arrests.AsNoTracking().ReadToDecide(access)
            where a.NameId != null && nameIds.Contains(a.NameId.Value)
            select new { a.Id, a.LocationId, NameId = a.NameId!.Value };
        var citations =
            from c in db.Citations.AsNoTracking().ReadToDecide(access)
            where c.DefendantNameId != null && nameIds.Contains(c.DefendantNameId.Value)
            select new { c.Id, c.LocationId, NameId = c.DefendantNameId!.Value };
        var arrested =
            from a in arrests
            join s in db.ArrestNameSnapshots.AsNoTracking().ReadToDecide(access) on a.Id equals s.ArrestId
            select new { a.NameId, s.PrimaryLocationId, s.SecondaryLocationId };
        var cited =
            from c in citations
            join s in db.CitationNameSnapshots.AsNoTracking().ReadToDecide(access) on c.Id equals s.CitationId
            select new { c.NameId, s.PrimaryLocationId, s.SecondaryLocationId };
        var addresses = rows
            .Concat(names.Select(n => new { LocationId = n.PrimaryLocationId, NameId = n.Id, IsAddress = true }))
            .Concat(names.Select(n => new { LocationId = n.SecondaryLocationId, NameId = n.Id, IsAddress = true }))
            .Concat(arrested.Select(x => new { LocationId = x.PrimaryLocationId, x.NameId, IsAddress = true }))
            .Concat(arrested.Select(x => new { LocationId = x.SecondaryLocationId, x.NameId, IsAddress = true }))
            .Concat(cited.Select(x => new { LocationId = x.PrimaryLocationId, x.NameId, IsAddress = true }))
            .Concat(cited.Select(x => new { LocationId = x.SecondaryLocationId, x.NameId, IsAddress = true }));
        var inForce = InForce(db).Where(p => nameIds.Contains(p.NameId));
        var protecting =
            from p in inForce
            join i in db.Incidents.AsNoTracking().ReadToDecide(access) on p.OwnerId equals i.Id
            select new { i.LocationId, p.NameId, IsAddress = false };
        var linkedArrests =
            from p in inForce
            join l in db.IncidentArrestLinks.AsNoTracking() on p.OwnerId equals l.IncidentId
            join a in db.Arrests.AsNoTracking().ReadToDecide(access) on l.ArrestId equals a.Id
            select new { a.LocationId, p.NameId, IsAddress = false };
        var linkedCitations =
            from p in inForce
            join l in db.IncidentCitationLinks.AsNoTracking() on p.OwnerId equals l.IncidentId
            join c in db.Citations.AsNoTracking().ReadToDecide(access) on l.CitationId equals c.Id
            select new { c.LocationId, p.NameId, IsAddress = false };
        var linkedContacts =
            from c in db.FieldContacts.AsNoTracking().ReadToDecide(access)
            from l in c.Links
            join p in inForce on l.RecordId equals p.OwnerId
            where l.RecordType == InvolvementOwnerTypes.Incident
            select new { c.LocationId, p.NameId, IsAddress = false };
        var personOn =
            from v in db.NameInvolvements.AsNoTracking().ReadToDecide(access)
            join i in db.Incidents.AsNoTracking().ReadToDecide(access) on v.OwnerId equals i.Id
            where v.OwnerType == InvolvementOwnerTypes.Incident && nameIds.Contains(v.NameId)
            select new { i.LocationId, v.NameId, IsAddress = false };
        var contacts =
            from c in db.FieldContacts.AsNoTracking().ReadToDecide(access)
            from p in c.Persons
            where p.NameId != null && nameIds.Contains(p.NameId.Value)
            select new { c.LocationId, NameId = p.NameId!.Value, IsAddress = false };

        var places = addresses.Concat(protecting).Concat(personOn).Concat(contacts)
            .Concat(linkedArrests).Concat(linkedCitations).Concat(linkedContacts)
            .Concat(arrests.Select(a => new { a.LocationId, a.NameId, IsAddress = false }))
            .Concat(citations.Select(c => new { c.LocationId, c.NameId, IsAddress = false }));
        places = among is null
            ? places.Where(x => db.LocationReadModels.Any(l => l.Id == x.LocationId && l.CommonPlaceName != null)
                                || db.LocationPlaceNames.Any(n => n.LocationId == x.LocationId))
            : places.Where(x => x.LocationId != null && among.Contains(x.LocationId.Value));
        var found = (await places.Distinct().ToListAsync(cancellationToken)).Select(x => (Location: x.LocationId!.Value, x.NameId, x.IsAddress)).ToList();

        // And the homes that only a past value of their records names (roadmap 1.29, D17).
        var former = (await EarlierDetails.HomesAsync(db, nameIds, cancellationToken)).Where(h => among is null || among.Contains(h.LocationId)).ToList();
        if (former.Count == 0)
            return found;
        var homes = former.Select(h => h.LocationId).Distinct().ToList();
        var withNames = among is not null ? homes.ToHashSet()
            : (await db.LocationReadModels.AsNoTracking().Where(l => homes.Contains(l.Id) && l.CommonPlaceName != null).Select(l => l.Id)
                .Union(db.LocationPlaceNames.Where(n => homes.Contains(n.LocationId)).Select(n => n.LocationId)).ToListAsync(cancellationToken)).ToHashSet();
        return found.Union(former.Where(h => withNames.Contains(h.LocationId)).Select(h => (Location: h.LocationId, h.NameId, IsAddress: true))).ToList();
    }

    /// <summary>The first of the East Asian scripts (Unicode's CJK radicals), whose names stand in a text without spaces.</summary>
    private const char FirstUnspaced = '\u2e80';

    /// <summary><see cref="NamesAtPlace.AreIn"/> for the name of a place.</summary>
    internal static bool IsNamedFor(string placeName, ReleaseDecideReads.NameFacts person, bool isAddress) =>
        new NamesAtPlace(NamesOf(person), isAddress).AreIn(placeName);

    /// <summary>The person's names and aliases and each word of a compound one ("Kim" of "Kim-Nguyen"), in capitals and without the spaces.</summary>
    internal static IReadOnlyList<string> NamesOf(ReleaseDecideReads.NameFacts person) =>
        WordsOf(person.Aliases.Select(a => ((string?)a.Last, a.First, a.Middle)).Append((person.LastOrBusinessName, person.FirstName, person.MiddleName)));

    private static IReadOnlyList<string> WordsOf(IEnumerable<(string? Last, string? First, string? Middle)> names) =>
        names.SelectMany(n => new[] { n.Last, n.First, n.Middle })
            .SelectMany(part => PrintPseudonyms.AllWordsWithin(part).Prepend(part))
            .Select(name => string.Concat(LocationMatchKeyBuilder.Words(name)))
            // An initial names nobody; a surname of one character does.
            .Where(name => name.Length > 0 && !(name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])))
            .Distinct().ToList();

    /// <summary>A protected person's names at a place of theirs: the one rule for what names them there, in its names and in its other words.</summary>
    /// <param name="Names"><see cref="NamesOf"/>, and the same of the names they had before (<see cref="EarlierDetails"/>).</param>
    /// <param name="IsAddress">The place is an address of theirs, and not only where a record of theirs is.</param>
    internal sealed record NamesAtPlace(IReadOnlyList<string> Names, bool IsAddress)
    {
        /// <summary>
        /// Whether the text holds one of the names: as a word of its own, its plural or possessive, however it is spaced ("The Joneses",
        /// "VanDyke's" for Van Dyke). At an address of theirs, one of four letters or more, or one in a script that does not part its words, also
        /// counts inside a longer word ("The Quellingerhaus"), as the search would find it there. Where only a record of theirs is, it does
        /// not: a shop named Goodwill is no place of Will's because he once reported a theft there.
        /// </summary>
        public bool AreIn(string? text)
        {
            // A match key joins what a full stop stands between ("N.W."); here it can also part two sentences ("Dog in yard.Garcia lives here").
            var words = LocationMatchKeyBuilder.Words(text?.Replace('.', ' '));
            var run = string.Concat(words);
            var (starts, ends) = (new HashSet<int>(), new HashSet<int>());
            var at = 0;
            foreach (var word in words)
            {
                starts.Add(at);
                ends.Add(at += word.Length);
            }

            return Names.Any(name => Written(name).Any(IsWhole)
                || (IsAddress && (name[0] >= FirstUnspaced
                    ? run.Contains(name, StringComparison.Ordinal)
                    // Inside one word, and not across two: "Normal maintenance" is not Alma's.
                    : name.Length >= 4 && words.Any(word => word.Contains(name, StringComparison.Ordinal)))));

            bool IsWhole(string name)
            {
                for (var i = run.IndexOf(name, StringComparison.Ordinal); i >= 0; i = run.IndexOf(name, i + 1, StringComparison.Ordinal))
                    if (starts.Contains(i) && ends.Contains(i + name.Length))
                        return true;
                return false;
            }
        }

        /// <summary>The text is one of the names and no more.</summary>
        public bool Are(string? text) => string.Concat(LocationMatchKeyBuilder.Words(text)) is { Length: > 0 } run && Names.Any(name => Written(name).Contains(run));

        private static string[] Written(string name) => [name, name + "S", name + "ES"];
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
    /// The locations a response shows, once their words are as the caller is shown them. Where one is named for a protected person, or any of its
    /// words named one (<see cref="AuditScope.ProtectedShown"/>), what a holder typed can be that name, so the request's audit row keeps it only
    /// as its token, as a name search's does (<see cref="AuditScope.WithholdTypedCriteria"/>).
    /// </summary>
    public void Shown(IEnumerable<Guid> locationIds)
    {
        if (AuditScope.Current is { } scope && (scope.ProtectedShown.Count > 0 || locationIds.Any(_shownToHolder.Contains)))
            scope.WithholdTypedCriteria();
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
