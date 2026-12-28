using Modules.Records.Application.Locations.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Locations;

/// <summary>What the location matcher compares (roadmap 1.12, D12): the match keys and codes of one location, saved or not.</summary>
internal sealed record LocationMatchProfile
{
    /// <summary>One of <see cref="LocationKinds"/>.</summary>
    public string Kind { get; init; } = LocationKinds.Address;

    /// <summary>The whole street number, as <see cref="LocationMatchKeyBuilder.Number"/> writes it.</summary>
    public string? StreetNumber { get; init; }

    public string? StreetKey { get; init; }
    public string? CrossStreetKey { get; init; }
    public string? CityKey { get; init; }

    /// <summary>The state's code, not its picklist id: agencies that share the index have picklists of their own.</summary>
    public string? State { get; init; }

    /// <summary>The first five digits of the ZIP code.</summary>
    public string? Zip5 { get; init; }

    public string? UnitKey { get; init; }

    /// <summary>What the unit's number numbers, where the location says (<see cref="LocationMatchKeyBuilder.UnitType"/>).</summary>
    public string? UnitType { get; init; }

    /// <summary>The place's names that the caller typed, or that the caller is shown of a location in the index.</summary>
    public IReadOnlyCollection<string> NameKeys { get; init; } = [];

    public double? Latitude { get; init; }
    public double? Longitude { get; init; }

    public static string? Zip5Of(string? zip) =>
        zip?.Trim() is { Length: >= 5 } text && text[..5].All(char.IsAsciiDigit) ? text[..5] : null;
}

/// <summary>
/// The fixed catalogue of location match evidence (roadmap 1.12, D12). Descriptions never contain the compared values, so a list of
/// matches can be shown, logged or audited without an address in it.
/// </summary>
internal static class LocationMatchEvidence
{
    public static readonly MatchEvidence SameAddress =
        new("SAME_ADDRESS", MatchStrength.Strong, 60, "Same street address and unit");
    public static readonly MatchEvidence SameIntersection =
        new("SAME_INTERSECTION", MatchStrength.Strong, 60, "Same two streets");
    public static readonly MatchEvidence SamePlaceNameAndCity =
        new("SAME_PLACE_NAME_AND_CITY", MatchStrength.Strong, 60, "Same place name and city");
    public static readonly MatchEvidence SameBuilding =
        new("SAME_BUILDING", MatchStrength.Supporting, 20, "Same building, but not the same unit");
    public static readonly MatchEvidence SameStreetAddress =
        new("SAME_STREET_ADDRESS", MatchStrength.Supporting, 20, "At the same street address");
    public static readonly MatchEvidence SamePlaceName =
        new("SAME_PLACE_NAME", MatchStrength.Supporting, 15, "Same place name");
    public static readonly MatchEvidence Nearby =
        new("WITHIN_15_METERS", MatchStrength.Supporting, 10, $"Coordinates within {LocationMatcher.NearbyMeters} meters");
    public static readonly MatchEvidence DifferentCity =
        new("DIFFERENT_CITY", MatchStrength.Conflict, -5, "Different city");
    public static readonly MatchEvidence DifferentState =
        new("DIFFERENT_STATE", MatchStrength.Conflict, -5, "Different state");
    public static readonly MatchEvidence DifferentZip =
        new("DIFFERENT_ZIP", MatchStrength.Conflict, -5, "Different ZIP code");

    public static IReadOnlyList<MatchEvidence> All { get; } =
    [
        SameAddress, SameIntersection, SamePlaceNameAndCity, SameBuilding, SameStreetAddress, SamePlaceName, Nearby,
        DifferentCity, DifferentState, DifferentZip,
    ];
}

/// <summary>The outcome of comparing a location with one in the index.</summary>
internal sealed record LocationMatchResult(IReadOnlyList<MatchEvidence> Evidence)
{
    public static readonly LocationMatchResult None = new([]);

    public int Score => Evidence.Sum(e => e.Points);

    public MatchStrength Strength => Evidence.Count == 0 ? MatchStrength.Conflict : Evidence.Max(e => e.Strength);

    public bool IsCandidate => Evidence.Any(e => e.Points > 0);

    /// <summary>The two say they are one place: what a save asks about.</summary>
    public bool IsStrong => Strength >= MatchStrength.Strong;

    /// <summary>A name of the place is part of what matched.</summary>
    public bool ByName => Evidence.Contains(LocationMatchEvidence.SamePlaceNameAndCity) || Evidence.Contains(LocationMatchEvidence.SamePlaceName);

    /// <summary>Something they both say differs, such as the ZIP code.</summary>
    public bool HasConflicts => Evidence.Any(e => e.Strength == MatchStrength.Conflict);
}

/// <summary>
/// Whether a location may be one that is in the index already (roadmap 1.12, D7 and D12). Pure, like the matchers of the other indexes. It
/// never merges or links: it ranks what a person weighs. Strong is the same kind of place with the same parts: an address by its number,
/// street, unit and city or ZIP code, an intersection by its two streets in either order, a named place by one of its names and its city.
/// Everything else only supports: two units of one building are two locations, and two places can stand 15 meters apart.
/// </summary>
internal static class LocationMatcher
{
    /// <summary>How far apart two points may be and still speak for one place.</summary>
    public const int NearbyMeters = 15;

    public static LocationMatchResult Compare(LocationMatchProfile probe, LocationMatchProfile candidate)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(candidate);

        var sameState = probe.State is null || candidate.State is null || probe.State == candidate.State;
        var sameCity = sameState && Same(probe.CityKey, candidate.CityKey);
        var sameArea = sameCity || Same(probe.Zip5, candidate.Zip5);
        var near = AreNearby(probe, candidate);

        var evidence = new List<MatchEvidence>();
        bool Both(string kind) => probe.Kind == kind && candidate.Kind == kind;

        var sameUnit = probe.UnitKey == candidate.UnitKey
            && (probe.UnitType is null || candidate.UnitType is null || probe.UnitType == candidate.UnitType);
        var sameStreetAddress = sameArea && Same(probe.StreetKey, candidate.StreetKey) && probe.StreetNumber == candidate.StreetNumber;
        // Without a number it is only the same street.
        var sameBuilding = sameStreetAddress && probe.StreetNumber is not null;
        if (Both(LocationKinds.Address) && sameStreetAddress && sameUnit)
            evidence.Add(LocationMatchEvidence.SameAddress);
        else if (sameBuilding)
            evidence.Add(sameUnit ? LocationMatchEvidence.SameStreetAddress : LocationMatchEvidence.SameBuilding);

        if (Both(LocationKinds.Intersection) && sameArea && SameTwoStreets(probe, candidate))
            evidence.Add(LocationMatchEvidence.SameIntersection);

        // An address keeps a name beside what says where it is, so two addresses are not compared by it.
        if (probe.Kind == LocationKinds.NamedPlace || candidate.Kind == LocationKinds.NamedPlace)
        {
            var sameName = probe.NameKeys.Any(candidate.NameKeys.Contains);
            if (sameName && sameCity && Both(LocationKinds.NamedPlace) && !(sameBuilding && !sameUnit))
                evidence.Add(LocationMatchEvidence.SamePlaceNameAndCity);
            else if (sameName && (sameArea || near))
                evidence.Add(LocationMatchEvidence.SamePlaceName);
        }

        if (near)
            evidence.Add(LocationMatchEvidence.Nearby);
        if (evidence.Count == 0)
            return LocationMatchResult.None;

        if (probe.CityKey is not null && candidate.CityKey is not null && probe.CityKey != candidate.CityKey)
            evidence.Add(LocationMatchEvidence.DifferentCity);
        if (!sameState)
            evidence.Add(LocationMatchEvidence.DifferentState);
        if (probe.Zip5 is not null && candidate.Zip5 is not null && probe.Zip5 != candidate.Zip5)
            evidence.Add(LocationMatchEvidence.DifferentZip);
        return new LocationMatchResult(evidence);
    }

    private static bool Same(string? one, string? other) => one is not null && one == other;

    private static bool SameTwoStreets(LocationMatchProfile one, LocationMatchProfile other) =>
        (Same(one.StreetKey, other.StreetKey) && Same(one.CrossStreetKey, other.CrossStreetKey))
        || (Same(one.StreetKey, other.CrossStreetKey) && Same(one.CrossStreetKey, other.StreetKey));

    private static bool AreNearby(LocationMatchProfile one, LocationMatchProfile other)
    {
        if (one is not { Latitude: { } latitude, Longitude: { } longitude } || other is not { Latitude: { } otherLatitude, Longitude: { } otherLongitude })
            return false;
        var (north, east) = LocationFilters.MetersPerDegree(latitude);
        return Math.Pow((otherLatitude - latitude) * north, 2) + Math.Pow((otherLongitude - longitude) * east, 2) <= NearbyMeters * NearbyMeters;
    }
}
