namespace Modules.Records.Application.Locations.Commands;

/// <summary>The fields every create and save of a location carries, so that their length rules are written once.</summary>
public interface ILocationFields
{
    string StreetAddress { get; }
    string City { get; }
    string? StreetNumber { get; }
    Guid? PreDirectionId { get; }
    Guid? StreetTypeId { get; }
    Guid? PostDirectionId { get; }
    Guid? StateId { get; }
    Guid? CountryId { get; }
    string? Zip { get; }
    string? AptSuite { get; }

    /// <summary>The point as text, for a caller that does not send the numbers (<see cref="ILocationContentFields.Latitude"/>).</summary>
    string? Coordinates { get; }

    string? CommonPlaceName { get; }
    string? Comments { get; }
    string? Address { get; }
}

/// <summary>A command that can say everything about a location (roadmap 1.12): its kind and what the kinds brought.</summary>
public interface ILocationContentFields : ILocationFields
{
    /// <summary>One of <c>LocationKinds</c>; null is a caller that does not know kinds, whose location is a street address.</summary>
    string? Kind { get; }

    Guid? CrossPreDirectionId { get; }
    string? CrossStreetName { get; }
    Guid? CrossStreetTypeId { get; }
    Guid? CrossPostDirectionId { get; }
    string? UnitType { get; }
    string? County { get; }
    string? PlaceDescription { get; }

    /// <summary>
    /// Every name the location is known by, in order. Null means the caller gives only <see cref="ILocationFields.CommonPlaceName"/>,
    /// which is then the one name; where both are given, it is the first of these.
    /// </summary>
    IReadOnlyList<string>? PlaceNames { get; }

    string? PremiseTypeCode { get; }
    int? Floors { get; }

    /// <summary>In decimal degrees, with <see cref="Longitude"/>: both or neither (D4).</summary>
    double? Latitude { get; }

    double? Longitude { get; }

    /// <summary>One of <c>CoordinateSources</c>; null is a caller that does not say.</summary>
    string? CoordinateSource { get; }

    int? CoordinateAccuracyMeters { get; }

    /// <summary>One of <c>GeocodeQualities</c>.</summary>
    string? GeocodeQuality { get; }
}

/// <summary>
/// A command that makes a location, whose point may come as <see cref="ILocationFields.Coordinates"/> text alone. A whole save of an
/// existing one gives numbers: text there could as well be what the caller read, which says nothing (D10).
/// </summary>
public interface ICreatesLocationFromText;
