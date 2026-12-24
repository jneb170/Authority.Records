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
    /// The protected people's own places that are named for them: a location their name records give as an address, now or before, or
    /// that a record of theirs is at (<see cref="PlacesOfAsync"/>), one of whose names holds a part of their name. Another place with
    /// the same word in its name ("Park Elementary") is not theirs and stays found. Read to decide: the names, their addresses and
    /// where those records are, whatever the caller can read.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> PlacesNamedForAsync(
        IApplicationDbContext db, ProtectedNames? people, CancellationToken cancellationToken)
    {
        if (people is null || people.Ids.Count == 0)
            return new HashSet<Guid>();

        // A record merged into one of theirs keeps the address and the name it had: the home can be known by either.
        var ids = await WithMergedIntoAsync(db, people.Ids, cancellationToken);
        var (facts, survivorOf) = await ReleaseDecideReads.NamesAsync(db, db.Access, ids, cancellationToken);
        var peopleAt = facts.SelectMany(f => f.Value.AddressLocationIds.Select(location => (Location: location, NameId: f.Key)))
            .Concat(await PlacesOfAsync(db, ids, cancellationToken))
            // The surviving record answers for the names of every one merged into it.
            .SelectMany(x => new[] { x.NameId, survivorOf.GetValueOrDefault(x.NameId, x.NameId) }.Distinct()
                .Where(facts.ContainsKey).Select(id => (x.Location, Person: facts[id])))
            .ToLookup(x => x.Location, x => x.Person);
        var locations = peopleAt.Select(g => g.Key).ToList();
        if (locations.Count == 0)
            return new HashSet<Guid>();

        var placeNames = (await db.LocationReadModels.AsNoTracking()
                .Where(l => locations.Contains(l.Id) && l.CommonPlaceName != null)
                .Select(l => new { l.Id, Name = l.CommonPlaceName! })
                .ToListAsync(cancellationToken))
            .Concat(await db.LocationPlaceNames.AsNoTracking()
                .Where(n => locations.Contains(n.LocationId))
                .Select(n => new { Id = n.LocationId, n.Name })
                .ToListAsync(cancellationToken));
        return placeNames.Where(p => peopleAt[p.Id].Any(person => IsNamedFor(p.Name, person))).Select(p => p.Id).ToHashSet();
    }

    /// <summary>
    /// The names and every record merged into one of them, at any link of a chain: <see cref="VictimNamesAsync"/> follows merges to
    /// the record that survives, and this back to those that did not.
    /// </summary>
    private static async Task<IReadOnlyList<Guid>> WithMergedIntoAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid> nameIds, CancellationToken cancellationToken)
    {
        var names = nameIds.ToHashSet();
        var batch = names.ToList();
        for (var hops = 0; batch.Count > 0 && hops < 2 * MaxMerges; hops++)
        {
            var into = batch;
            batch = (await db.Names.AsNoTracking().ReadToDecide(db.Access)
                    .Where(n => n.MergedIntoNameId != null && into.Contains(n.MergedIntoNameId.Value))
                    .Select(n => n.Id)
                    .ToListAsync(cancellationToken))
                .Where(names.Add).ToList();
        }
        return names.ToList();
    }

    /// <summary>
    /// Where the agency's records put these people, beside the addresses on their name records: addresses since removed, the incidents
    /// that protect them (by the name the pseudonym was given for, which a relink leaves behind) or that they are a person on, their own
    /// arrests and citations, and the field contacts they were stopped in. A home is often recorded only as the place of a report.
    /// </summary>
    private static async Task<IReadOnlyList<(Guid Location, Guid NameId)>> PlacesOfAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> nameIds, CancellationToken cancellationToken)
    {
        var access = db.Access;
        var protecting =
            from p in InForce(db)
            join i in db.Incidents.AsNoTracking().ReadToDecide(access) on p.OwnerId equals i.Id
            where i.LocationId != null && nameIds.Contains(p.NameId)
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
        var formerAddresses =
            from n in db.Names.AsNoTracking().ReadToDecide(access)
            from a in n.Addresses
            where nameIds.Contains(n.Id) && a.RemovedAtUtc != null
            select new { a.LocationId, NameId = n.Id };

        return (await protecting.Concat(personOn).Concat(arrests).Concat(citations).Concat(contacts).Concat(formerAddresses)
                .Distinct().ToListAsync(cancellationToken))
            .Select(x => (x.LocationId, x.NameId)).ToList();
    }

    /// <summary>
    /// Whether the place's name holds one of the person's names, or a word that names them by itself. One of four letters or more counts
    /// inside a longer word and however it is spaced ("The Joneses", "VanDyke's" for Van Dyke), as the search would find it there; a
    /// shorter one only whole or as a plural, since "Lee" is in "Fleet St Diner" too.
    /// </summary>
    internal static bool IsNamedFor(string placeName, ReleaseDecideReads.NameFacts person)
    {
        if (LocationMatchKeyBuilder.Text(placeName) is not { } place)
            return false;
        var (words, run) = ($" {place} ", place.Replace(" ", "", StringComparison.Ordinal));
        return person.Aliases.Append((Last: person.LastOrBusinessName, First: person.FirstName, Middle: person.MiddleName))
            .SelectMany(n => new[] { n.Last, n.First, n.Middle })
            .SelectMany(part => PrintPseudonyms.WordsWithin(part).Prepend(part))
            .Select(LocationMatchKeyBuilder.Text).OfType<string>()
            .Any(name => name.Replace(" ", "", StringComparison.Ordinal) is { Length: >= 4 } spelled
                ? run.Contains(spelled, StringComparison.Ordinal)
                // An initial names nobody.
                : name.Length > 1 && new[] { name, name + "S", name + "ES" }.Any(n => words.Contains($" {n} ", StringComparison.Ordinal)));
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
