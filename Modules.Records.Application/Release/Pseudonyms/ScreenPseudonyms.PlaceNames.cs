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
    /// The protected people's own places that are named for them: a location that is an address of theirs, or where an incident that
    /// protects them happened, one of whose names holds a part of their name. Another place with the same word in its name ("Park
    /// Elementary") is not theirs and stays found. Read to decide: the names and their addresses, whatever the caller can read.
    /// </summary>
    private static async Task<IReadOnlySet<Guid>> PlacesNamedForAsync(
        IApplicationDbContext db, ProtectedNames? people, CancellationToken cancellationToken)
    {
        if (people is null || people.Ids.Count == 0)
            return new HashSet<Guid>();

        var access = db.Access;
        var ids = people.Ids.ToList();
        var (facts, _) = await ReleaseDecideReads.NamesAsync(db, access, ids, cancellationToken);
        var scenes = await (
                from p in InForce(db)
                join i in db.Incidents.AsNoTracking().ReadToDecide(access) on p.OwnerId equals i.Id
                where ids.Contains(p.NameId) && i.LocationId != null
                select new { p.NameId, LocationId = i.LocationId!.Value })
            .Distinct().ToListAsync(cancellationToken);
        var peopleAt = facts.SelectMany(f => f.Value.AddressLocationIds.Select(location => (Location: location, Person: f.Value)))
            .Concat(scenes.Where(s => facts.ContainsKey(s.NameId)).Select(s => (Location: s.LocationId, Person: facts[s.NameId])))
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

    /// <summary>Whether the place's name holds one of the person's names, or a word that names them by itself, whole ("Littlewrens" too).</summary>
    private static bool IsNamedFor(string placeName, ReleaseDecideReads.NameFacts person)
    {
        var place = $" {LocationMatchKeyBuilder.Text(placeName)} ";
        return person.Aliases.Append((Last: person.LastOrBusinessName, First: person.FirstName, Middle: person.MiddleName))
            .SelectMany(n => new[] { n.Last, n.First, n.Middle })
            .SelectMany(part => PrintPseudonyms.WordsWithin(part).Prepend(part))
            .Select(LocationMatchKeyBuilder.Text)
            // An initial names nobody.
            .Any(word => word is { Length: > 1 }
                         && (place.Contains($" {word} ", StringComparison.Ordinal) || place.Contains($" {word}S ", StringComparison.Ordinal)));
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
