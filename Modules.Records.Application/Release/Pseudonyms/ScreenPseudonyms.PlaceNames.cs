using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Locations;
using Modules.Records.Application.Printing;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Search.Sources;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Release.Pseudonyms;

internal sealed partial class ScreenPseudonyms
{
    /// <summary>
    /// What a search of the location index by a place's name shows this caller (roadmap 1.12 PR 4), decided as a search of the name
    /// index is (<see cref="ForNameSearchAsync"/>): a home known as "Littlewren residence" would answer who lives there to a caller
    /// who typed the protected name.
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
                await PlacesNamedForAsync(db, names.LeftOut, cancellationToken),
                await PlacesNamedForAsync(db, names.ShownToHolder, cancellationToken));

    /// <summary>
    /// The protected people's own places that are named for them: a location that is an address of theirs or that a record of theirs is
    /// at (<see cref="NamedPlacesOfAsync"/>), one of whose names holds a part of their name. Another place with the same word in its
    /// name ("Park Elementary") is not theirs and stays found. Read to decide: the names, their addresses and where those records are,
    /// whatever the caller can read.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> PlacesNamedForAsync(
        IApplicationDbContext db, ProtectedNames? people, CancellationToken cancellationToken)
    {
        if (people is null || people.Ids.Count == 0)
            return new HashSet<Guid>();

        // A record merged into one of theirs keeps the address and the name it had: the home can be known by either.
        var mergedInto = await WithMergedIntoAsync(db, people.Ids, cancellationToken);
        var places = await NamedPlacesOfAsync(db, mergedInto.Keys.ToList(), cancellationToken);
        if (places.Count == 0)
            return new HashSet<Guid>();

        // Few of an agency's protected people have a place with a name, so only their records are read, each with all that were merged with it.
        var persons = places.Select(p => Survivor(p.NameId)).ToHashSet();
        var (facts, survivorOf) = await ReleaseDecideReads.NamesAsync(
            db, db.Access, mergedInto.Keys.Where(id => persons.Contains(Survivor(id))).ToList(), cancellationToken);

        var locations = places.Select(p => p.Location).Distinct().ToList();
        var placeNames = (await db.LocationReadModels.AsNoTracking()
                .Where(l => locations.Contains(l.Id) && l.CommonPlaceName != null)
                .Select(l => new { l.Id, Name = l.CommonPlaceName! })
                .ToListAsync(cancellationToken))
            .Concat(await db.LocationPlaceNames.AsNoTracking()
                .Where(n => locations.Contains(n.LocationId))
                .Select(n => new { Id = n.LocationId, n.Name })
                .ToListAsync(cancellationToken))
            .ToLookup(n => n.Id, n => n.Name);
        // The surviving record answers for the names of every one merged into it.
        return places
            .Where(p => new[] { p.NameId, survivorOf.GetValueOrDefault(p.NameId, p.NameId) }.Distinct().Where(facts.ContainsKey)
                .Any(id => placeNames[p.Location].Any(name => IsNamedFor(name, facts[id], p.IsAddress))))
            .Select(p => p.Location).ToHashSet();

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
    /// The places with a name where the agency's records put these people. Their addresses: those on their name records, removed ones too,
    /// and those their arrests and citations were made with, which stay when the name's own is changed. And where their records are: the
    /// incidents that protect them (by the name the pseudonym was given for, which a relink leaves behind) or that they are a person on,
    /// their own arrests and citations, and the field contacts they were stopped in. A home is often recorded only as the place of a report.
    /// </summary>
    private static async Task<IReadOnlyList<(Guid Location, Guid NameId, bool IsAddress)>> NamedPlacesOfAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> nameIds, CancellationToken cancellationToken)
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
        var protecting =
            from p in InForce(db)
            join i in db.Incidents.AsNoTracking().ReadToDecide(access) on p.OwnerId equals i.Id
            where nameIds.Contains(p.NameId)
            select new { i.LocationId, p.NameId, IsAddress = false };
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

        return (await addresses.Concat(protecting).Concat(personOn).Concat(contacts)
                .Concat(arrests.Select(a => new { a.LocationId, a.NameId, IsAddress = false }))
                .Concat(citations.Select(c => new { c.LocationId, c.NameId, IsAddress = false }))
                .Where(x => db.LocationReadModels.Any(l => l.Id == x.LocationId && l.CommonPlaceName != null)
                            || db.LocationPlaceNames.Any(n => n.LocationId == x.LocationId))
                .Distinct().ToListAsync(cancellationToken))
            .Select(x => (x.LocationId!.Value, x.NameId, x.IsAddress)).ToList();
    }

    /// <summary>The first of the East Asian scripts (Unicode's CJK radicals), whose names stand in a text without spaces.</summary>
    private const char FirstUnspaced = '\u2e80';

    /// <summary>
    /// Whether the place's name holds one of the person's names, or a word of one ("Kim" of "Kim-Nguyen"): as a word of its own, its plural or
    /// possessive, however it is spaced ("The Joneses", "VanDyke's" for Van Dyke). In the name of an address of theirs, one of four letters or
    /// more, or one in a script that does not part its words, also counts inside a longer word ("The Quellingerhaus"), as the search would find
    /// it there. Where only a record of theirs is, it does not: a shop named Goodwill is no place of Will's because he once reported a theft there.
    /// </summary>
    internal static bool IsNamedFor(string placeName, ReleaseDecideReads.NameFacts person, bool isAddress)
    {
        var words = LocationMatchKeyBuilder.Words(placeName);
        var run = string.Concat(words);
        var (starts, ends) = (new HashSet<int>(), new HashSet<int>());
        var at = 0;
        foreach (var word in words)
        {
            starts.Add(at);
            ends.Add(at += word.Length);
        }

        return person.Aliases.Append((Last: person.LastOrBusinessName, First: person.FirstName, Middle: person.MiddleName))
            .SelectMany(n => new[] { n.Last, n.First, n.Middle })
            .SelectMany(part => PrintPseudonyms.AllWordsWithin(part).Prepend(part))
            .Select(name => string.Concat(LocationMatchKeyBuilder.Words(name)))
            // An initial names nobody; a surname of one character does.
            .Any(name => name.Length > 0 && !(name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]))
                && (new[] { name, name + "S", name + "ES" }.Any(IsWhole)
                    || (isAddress && (name.Length >= 4 || name[0] >= FirstUnspaced) && run.Contains(name, StringComparison.Ordinal))));

        bool IsWhole(string name)
        {
            for (var i = run.IndexOf(name, StringComparison.Ordinal); i >= 0; i = run.IndexOf(name, i + 1, StringComparison.Ordinal))
                if (starts.Contains(i) && ends.Contains(i + name.Length))
                    return true;
            return false;
        }
    }
}

/// <summary>
/// What a search by a place's name shows its caller (<see cref="ScreenPseudonyms.ForPlaceNameSearchAsync(IApplicationDbContext, ICurrentUserContext, CancellationToken, AgencySettings?)"/>).
/// The search passes the part of its query that matches a name through <see cref="ByName"/>, before counting and paging, and the rows it
/// returns to <see cref="Shown"/>. Such a place is still found by its street, as the index is open to everyone who reads locations.
/// </summary>
internal sealed class PlaceNameScreen
{
    /// <summary>No place by its name: the caller works in no agency, whose pseudonyms decide.</summary>
    public static readonly PlaceNameScreen NoPlaceName = new(new HashSet<Guid>(), new HashSet<Guid>(), matchesNone: true);

    private readonly IReadOnlySet<Guid> _leftOut;
    private readonly IReadOnlySet<Guid> _shownToHolder;
    private readonly bool _matchesNone;

    /// <param name="leftOut">The locations that no name of theirs finds for this caller.</param>
    /// <param name="shownToHolder">For a holder of <see cref="Permissions.RecordsPseudonym"/>: those named for a protected person.</param>
    internal PlaceNameScreen(IReadOnlySet<Guid> leftOut, IReadOnlySet<Guid> shownToHolder, bool matchesNone = false)
    {
        _leftOut = leftOut;
        _shownToHolder = shownToHolder;
        _matchesNone = matchesNone;
    }

    /// <summary><paramref name="named"/>, a test of a location's names, as it holds for this caller.</summary>
    public Expression<Func<LocationReadModel, bool>> ByName(Expression<Func<LocationReadModel, bool>> named)
    {
        if (_matchesNone)
            return _ => false;
        if (_leftOut.Count == 0)
            return named;
        var ids = _leftOut.ToArray();
        return SearchPredicates.Both(named, l => !ids.Contains(l.Id));
    }

    /// <summary>SHIM until #942: the places' names a search compares, as this caller is shown them.</summary>
    public IQueryable<Modules.Records.Domain.Entities.LocationPlaceName> Names(IApplicationDbContext db)
    {
        var names = db.LocationPlaceNames.AsNoTracking();
        if (_matchesNone)
            return names.Where(_ => false);
        var ids = _leftOut.ToArray();
        return names.Where(n => !ids.Contains(n.LocationId));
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
}
