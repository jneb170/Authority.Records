using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Locations.Queries;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Locations;

/// <summary>A location of the index that may be the one described, before it becomes a DTO.</summary>
internal sealed record LocationMatch(Location Location, LocationMatchResult Result);

/// <summary>
/// Finds the locations of the jurisdiction's index that may be the one described (roadmap 1.12, D12): by their stored match keys in SQL,
/// then compared with <see cref="LocationMatcher"/> and ranked. A location whose keys are not filled yet is not found.
/// <para>It answers only what the caller may see. A deleted location is offered to a caller who may see deleted ones and could restore it,
/// and to nobody else. A place is matched by a name only where a search by that name would find it for the caller
/// (<see cref="PlaceNameScreen"/>), so no match says who lives there.</para>
/// </summary>
/// <param name="maxCandidatesRead">The most rows each lookup reads for comparing.</param>
internal sealed class LocationMatchFinder(
    IApplicationDbContext db, ICurrentUserContext user, Guid jurisdictionId, int maxCandidatesRead = LocationMatchFinder.MaxCandidatesRead)
{
    /// <summary>The most rows a lookup reads, unless its caller says otherwise.</summary>
    internal const int MaxCandidatesRead = 500;

    /// <summary>The most matches returned, strong ones first.</summary>
    internal const int MaxMatchesReturned = 20;

    /// <summary>The matches of a location that is not saved, or not as it will be, the most likely first.</summary>
    /// <param name="content">The location, normalized, with the names its caller typed or was shown.</param>
    /// <param name="excludeLocationId">The location that is being saved, which is no duplicate of itself.</param>
    public async Task<IReadOnlyList<LocationMatch>> FindAsync(LocationContent content, Guid? excludeLocationId, CancellationToken cancellationToken) =>
        await FindAsync(content, excludeLocationId, strongOnly: false, cancellationToken);

    /// <summary>The strong matches alone: what a save asks about.</summary>
    public async Task<IReadOnlyList<LocationMatch>> FindStrongAsync(LocationContent content, Guid? excludeLocationId, CancellationToken cancellationToken) =>
        [.. (await FindAsync(content, excludeLocationId, strongOnly: true, cancellationToken)).Where(m => m.Result.IsStrong)];

    private async Task<IReadOnlyList<LocationMatch>> FindAsync(
        LocationContent content, Guid? excludeLocationId, bool strongOnly, CancellationToken cancellationToken)
    {
        var keys = await LocationMatchKeyBuilder.OfAsync(db, jurisdictionId, LocationKeyParts.Of(content), cancellationToken);
        var typedNames = keys.NameKeys.OfType<string>().Distinct().ToArray();
        // Only a named place is matched by a name, whichever of the two it is; addresses are not compared by theirs.
        var screen = typedNames.Length > 0 && !(strongOnly && content.Kind != LocationKinds.NamedPlace)
            ? await ScreenAsync(cancellationToken)
            : null;
        var names = screen?.Names(db).Where(n => n.NameKey != null && typedNames.Contains(n.NameKey));

        var found = new Dictionary<Guid, Location>();
        foreach (var lookup in Lookups(content, keys, names, strongOnly))
            foreach (var row in await db.Locations.AsNoTracking()
                         .IgnoreQueryFilters([QueryFilterNames.SoftDelete])
                         .WhereVisibleTo(db.Access)
                         .Where(l => l.JurisdictionId == jurisdictionId && l.Id != excludeLocationId)
                         .Where(lookup)
                         .OrderBy(l => l.RecordNumber)
                         .Take(maxCandidatesRead)
                         .ToListAsync(cancellationToken))
                found.TryAdd(row.Id, row);
        if (found.Count == 0)
            return [];

        var ids = found.Keys.ToList();
        var namesOf = names is null
            ? null
            : (await names.Where(n => ids.Contains(n.LocationId)).Select(n => new { n.LocationId, n.NameKey }).ToListAsync(cancellationToken))
                .ToLookup(n => n.LocationId, n => n.NameKey!);
        var stateIds = found.Values.Select(l => l.StateId).Append(content.StateId).OfType<Guid>().Distinct().ToList();
        var states = await db.PicklistItems.AsNoTracking()
            .Where(p => p.JurisdictionId == jurisdictionId && stateIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Value.Trim().ToUpperInvariant(), cancellationToken);
        string? State(Guid? id) => id is { } value ? states.GetValueOrDefault(value) : null;

        var probe = new LocationMatchProfile
        {
            Kind = content.Kind,
            StreetNumber = LocationMatchKeyBuilder.Number(content.StreetNumber),
            StreetKey = keys.StreetKey,
            CrossStreetKey = keys.CrossStreetKey,
            CityKey = keys.CityKey,
            State = State(content.StateId),
            Zip5 = LocationMatchProfile.Zip5Of(content.Zip),
            UnitKey = keys.UnitKey,
            UnitType = LocationMatchKeyBuilder.UnitType(content.UnitType, content.AptSuite),
            NameKeys = typedNames,
            Latitude = content.Latitude,
            Longitude = content.Longitude,
        };
        var matches = found.Values
            .Select(l => new LocationMatch(l, LocationMatcher.Compare(probe, new LocationMatchProfile
            {
                Kind = l.Kind,
                StreetNumber = LocationMatchKeyBuilder.Number(l.StreetNumber),
                StreetKey = l.StreetKey,
                CrossStreetKey = l.CrossStreetKey,
                CityKey = l.CityKey,
                State = State(l.StateId),
                Zip5 = LocationMatchProfile.Zip5Of(l.Zip),
                UnitKey = l.UnitKey,
                UnitType = LocationMatchKeyBuilder.UnitType(l.UnitType, l.AptSuite),
                NameKeys = namesOf is null ? [] : [.. namesOf[l.Id]],
                Latitude = l.Latitude,
                Longitude = l.Longitude,
            })))
            .Where(m => m.Result.IsCandidate)
            .OrderByDescending(m => m.Result.Strength)
            .ThenByDescending(m => m.Result.Score)
            .ThenBy(m => m.Location.IsDeleted)
            .ThenBy(m => m.Location.RecordNumber)
            .ToList();
        // What a caller who may see a protected person's name typed can be that name, as in a search by one.
        screen?.Shown(matches.Take(MaxMatchesReturned).Where(m => m.Result.ByName).Select(m => m.Location.Id));
        return matches;
    }

    private PlaceNameScreen? _screen;

    private async Task<PlaceNameScreen> ScreenAsync(CancellationToken cancellationToken) =>
        _screen ??= await ScreenPseudonyms.ForPlaceNameSearchAsync(db, user, cancellationToken);

    /// <summary>
    /// What is read: first what can be a strong match, on its own, so that a building with hundreds of units cannot crowd it out; then what only
    /// supports. An index serves each lookup but the one by the points, which reads through the jurisdiction's locations.
    /// </summary>
    private static IEnumerable<Expression<Func<Location, bool>>> Lookups(
        LocationContent content, LocationMatchKeys keys, IQueryable<LocationPlaceName>? names, bool strongOnly)
    {
        var (street, crossStreet, number, unit, city) = (keys.StreetKey, keys.CrossStreetKey, keys.StreetNumberValue, keys.UnitKey, keys.CityKey);
        switch (content.Kind)
        {
            case LocationKinds.Address when street is not null:
                yield return l => l.Kind == LocationKinds.Address && l.StreetKey == street && l.StreetNumberValue == number && l.UnitKey == unit;
                break;
            case LocationKinds.Intersection when street is not null && crossStreet is not null:
                yield return l => l.Kind == LocationKinds.Intersection
                    && ((l.StreetKey == street && l.CrossStreetKey == crossStreet) || (l.StreetKey == crossStreet && l.CrossStreetKey == street));
                break;
            case LocationKinds.NamedPlace when names is not null && city is not null:
                yield return l => l.Kind == LocationKinds.NamedPlace && l.CityKey == city && names.Any(n => n.LocationId == l.Id);
                break;
        }
        if (strongOnly)
            yield break;

        // A number that begins with a letter ("N54W16164") has no value: the matcher compares it whole.
        if (street is not null && LocationMatchKeyBuilder.Number(content.StreetNumber) is not null)
            yield return l => l.StreetKey == street && l.StreetNumberValue == number && l.StreetNumber != null;
        if (names is not null)
        {
            var anyKind = content.Kind == LocationKinds.NamedPlace;
            // One in another city or ZIP code is a match only where the points say so, which the last lookup finds.
            var zip = LocationMatchProfile.Zip5Of(content.Zip);
            yield return l => (anyKind || l.Kind == LocationKinds.NamedPlace) && names.Any(n => n.LocationId == l.Id)
                && ((city != null && l.CityKey == city) || (zip != null && l.Zip != null && l.Zip.StartsWith(zip)));
        }
        if (content is { Latitude: { } latitude, Longitude: { } longitude })
        {
            var (north, east) = LocationFilters.MetersPerDegree(latitude);
            double south = latitude - LocationMatcher.NearbyMeters / north, top = latitude + LocationMatcher.NearbyMeters / north;
            double west = longitude - LocationMatcher.NearbyMeters / east, right = longitude + LocationMatcher.NearbyMeters / east;
            yield return l => l.Latitude >= south && l.Latitude <= top && l.Longitude >= west && l.Longitude <= right;
        }
    }

    /// <summary>The matches as the caller is shown them, at most <see cref="MaxMatchesReturned"/>, their words as every screen shows them.</summary>
    public async Task<IReadOnlyList<LocationMatchDto>> ToDtosAsync(IReadOnlyList<LocationMatch> matches, CancellationToken cancellationToken)
    {
        var shown = matches.Take(MaxMatchesReturned).ToList();
        if (shown.Count == 0)
            return [];
        var screen = await ScreenAsync(cancellationToken);
        // A deleted location has no row of its own in the read model.
        var locations = (await LocationAddressFormatter.ToDtosAsync(
            db, user, jurisdictionId, [.. shown.Select(m => LocationReadModel.From(m.Location))], cancellationToken, screen.People)).ToDictionary(l => l.Id);
        screen.Shown(locations.Keys);
        return [.. shown.Select(m => LocationMatchDto.From(locations[m.Location.Id], m.Location.IsDeleted, m.Result))];
    }
}
