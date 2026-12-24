using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common;

/// <summary>What is wrong with a location's content, by the field of <see cref="LocationContent"/> it is about.</summary>
public sealed record LocationProblem(string Field, string Code, string Message);

/// <summary>
/// What each kind of location needs and refuses (roadmap 1.12, D2, D3, D5, D6, D17), written once: the aggregate refuses on
/// the first problem, and the validators list them all by field. What an agency asks for beyond this is a setting
/// (<see cref="LocationRequiredFields"/>), which the save's handler applies.
/// </summary>
public static class LocationRules
{
    public const int CrossStreetNameMaxLength = 200;
    public const int CountyMaxLength = 100;
    public const int PlaceDescriptionMaxLength = 500;
    public const int MaxFloors = 200;

    internal static readonly string TooManyNames = $"A location has at most {LocationPlaceName.MaxPerLocation} names.";

    /// <summary>A position known no better than this is no position: it says which county, not which place.</summary>
    public const int MaxCoordinateAccuracyMeters = 100_000;

    /// <summary>Every problem with the content, in the order a form shows its fields. Empty when it can be saved.</summary>
    public static IReadOnlyList<LocationProblem> Check(LocationContent content)
    {
        var c = content.Normalized();
        var problems = new List<LocationProblem>();
        void Refuse(string field, string code, string message) => problems.Add(new LocationProblem(field, code, message));

        if (LocationKinds.Find(c.Kind) is null)
        {
            Refuse(nameof(c.Kind), "location.kind", $"The kind must be one of {string.Join(", ", LocationKinds.All)}.");
            return problems;
        }

        var hasStreet = c.StreetAddress.Length > 0;
        var hasCity = c.City.Length > 0;
        var hasPoint = c.Latitude is not null && c.Longitude is not null;
        var hasCrossStreet = c.CrossStreetName is not null;
        var hasCrossStreetPart = hasCrossStreet || c.CrossPreDirectionId is not null || c.CrossStreetTypeId is not null || c.CrossPostDirectionId is not null;
        var hasUnit = c.AptSuite is not null || c.UnitType is not null;

        switch (c.Kind)
        {
            case LocationKinds.Address:
                if (!hasStreet) Refuse(nameof(c.StreetAddress), "location.street", "Street address is required.");
                if (!hasCity) Refuse(nameof(c.City), "location.city", "City is required.");
                break;

            case LocationKinds.Intersection:
                if (!hasStreet) Refuse(nameof(c.StreetAddress), "location.street", "An intersection needs its first street.");
                if (!hasCrossStreet) Refuse(nameof(c.CrossStreetName), "location.cross-street", "An intersection needs its cross street.");
                if (c.StreetNumber is not null) Refuse(nameof(c.StreetNumber), "location.street-number", "An intersection has no street number.");
                if (hasUnit) Refuse(c.AptSuite is not null ? nameof(c.AptSuite) : nameof(c.UnitType), "location.unit", "An intersection has no apartment, suite or unit.");
                if (!hasCity) Refuse(nameof(c.City), "location.city", "City is required.");
                break;

            case LocationKinds.NamedPlace:
                if (c.PlaceNames.Count == 0) Refuse(nameof(c.PlaceNames), "location.place-name", "A named place needs its name.");
                RequireCityOrPoint();
                RequireStreetForItsParts();
                break;

            case LocationKinds.DescribedPlace:
                if (c.PlaceDescription is null) Refuse(nameof(c.PlaceDescription), "location.description", "Describe the place.");
                RequireCityOrPoint();
                RequireStreetForItsParts();
                break;

            case LocationKinds.CoordinatesOnly:
                if (c.Latitude is null && c.Longitude is null) Refuse(PointField(c), "location.coordinates", "Give the coordinates as latitude, longitude.");
                if (hasStreet || HasStreetPart(c))
                    Refuse(nameof(c.StreetAddress), "location.street", "A location of coordinates only has no street. Choose another kind to give one.");
                if (hasUnit)
                    Refuse(c.AptSuite is not null ? nameof(c.AptSuite) : nameof(c.UnitType), "location.unit", "A location of coordinates only has no apartment, suite or unit.");
                break;
        }

        CheckPoint();

        if (c.Kind != LocationKinds.Intersection && hasCrossStreetPart)
            Refuse(nameof(c.CrossStreetName), "location.cross-street", "Only an intersection has a cross street.");

        if (c.CrossStreetName?.Length > CrossStreetNameMaxLength)
            Refuse(nameof(c.CrossStreetName), "location.cross-street", $"The cross street must not exceed {CrossStreetNameMaxLength} characters.");
        if (c.UnitType is not null && LocationUnitTypes.Find(c.UnitType) is null)
            Refuse(nameof(c.UnitType), "location.unit", $"The unit type must be one of {string.Join(", ", LocationUnitTypes.All)}.");
        if (c.County?.Length > CountyMaxLength)
            Refuse(nameof(c.County), "location.county", $"The county must not exceed {CountyMaxLength} characters.");
        if (c.PlaceDescription?.Length > PlaceDescriptionMaxLength)
            Refuse(nameof(c.PlaceDescription), "location.description", $"The description must not exceed {PlaceDescriptionMaxLength} characters.");
        if (c.PlaceNames.Count > LocationPlaceName.MaxPerLocation)
            Refuse(nameof(c.PlaceNames), "location.place-name", TooManyNames);
        if (c.PlaceNames.Any(n => n.Length > LocationPlaceName.NameMaxLength))
            Refuse(nameof(c.PlaceNames), "location.place-name", $"A place name must not exceed {LocationPlaceName.NameMaxLength} characters.");
        if (c.PremiseTypeCode is not null && !NibrsCodes.LocationType.Contains(c.PremiseTypeCode))
            Refuse(nameof(c.PremiseTypeCode), "location.premise-type", "The premise type must be one of the NIBRS location types.");
        if (c.Floors is < 0 or > MaxFloors)
            Refuse(nameof(c.Floors), "location.floors", $"The number of floors must be from 0 to {MaxFloors}.");

        return problems;

        // Both numbers or neither (D4), on the earth and not the (0, 0) of a device that has no position; and nothing said of a point that is
        // not there.
        void CheckPoint()
        {
            if (!hasPoint)
            {
                if (c.Latitude is not null || c.Longitude is not null)
                    Refuse(c.Latitude is null ? nameof(c.Latitude) : nameof(c.Longitude), "location.coordinates", "Give both the latitude and the longitude, or neither.");
                else if ((c.CoordinateSource, c.CoordinateAccuracyMeters, c.GeocodeQuality) != (null, null, null))
                    Refuse(c.CoordinateSource is not null ? nameof(c.CoordinateSource)
                            : c.CoordinateAccuracyMeters is not null ? nameof(c.CoordinateAccuracyMeters) : nameof(c.GeocodeQuality),
                        "location.coordinates", "Give the latitude and the longitude this is about, or leave it out.");
            }
            else if (!(Math.Abs(c.Latitude!.Value) <= 90))
                Refuse(nameof(c.Latitude), "location.coordinates", "The latitude must be from -90 to 90.");
            else if (!(Math.Abs(c.Longitude!.Value) <= 180))
                Refuse(nameof(c.Longitude), "location.coordinates", "The longitude must be from -180 to 180.");
            else if (!GeoCoordinates.IsPoint(c.Latitude.Value, c.Longitude.Value))
                Refuse(nameof(c.Latitude), "location.coordinates-unreadable",
                    "Latitude 0, longitude 0 is what a device gives when it has no position. Give the point, or leave the coordinates out.");

            if (c.CoordinateSource is not null && CoordinateSources.Find(c.CoordinateSource) is null)
                Refuse(nameof(c.CoordinateSource), "location.coordinate-source", $"The source of the coordinates must be one of {string.Join(", ", CoordinateSources.Given)}.");
            if (c.CoordinateAccuracyMeters is < 0 or > MaxCoordinateAccuracyMeters)
                Refuse(nameof(c.CoordinateAccuracyMeters), "location.coordinate-accuracy", $"The accuracy must be from 0 to {MaxCoordinateAccuracyMeters:N0} meters.");
            if (c.GeocodeQuality is not null && GeocodeQualities.Find(c.GeocodeQuality) is null)
                Refuse(nameof(c.GeocodeQuality), "location.geocode-quality", $"The geocoder's match must be one of {string.Join(", ", GeocodeQualities.All)}.");
        }

        void RequireCityOrPoint()
        {
            if (!hasCity && !hasPoint)
                Refuse(nameof(c.City), "location.city", "Give the city, or the coordinates as latitude, longitude.");
        }

        // A number or a direction with no street would print as part of an address nobody typed ("1200 block of N").
        void RequireStreetForItsParts()
        {
            if (!hasStreet && HasStreetPart(c))
                Refuse(nameof(c.StreetAddress), "location.street", "Give the street's name, or leave out its number, directions and type.");
        }
    }

    /// <summary>The field to name when a point is missing: the coordinate text where the caller sent that, else the latitude.</summary>
    public static string PointField(LocationContent content) =>
        string.IsNullOrWhiteSpace(content.Coordinates) ? nameof(content.Latitude) : nameof(content.Coordinates);

    private static bool HasStreetPart(LocationContent c) =>
        c.StreetNumber is not null || c.PreDirectionId is not null || c.StreetTypeId is not null || c.PostDirectionId is not null;
}
