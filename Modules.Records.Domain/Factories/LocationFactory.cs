using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

/// <summary>
/// The one way to make a location for the master location index: the aggregate's constructor is not public, so every location
/// meets its kind's rules (<see cref="Common.LocationRules"/>) from the start.
/// </summary>
public sealed class LocationFactory
{
    /// <summary>A location of any kind.</summary>
    public Location Create(Guid jurisdictionId, LocationContent content) => new(jurisdictionId, content);

    /// <summary>A street address from its first fields.</summary>
    public Location Create(
        Guid jurisdictionId,
        string streetAddress,
        string city,
        string? streetNumber = null,
        Guid? preDirectionId = null,
        Guid? streetTypeId = null,
        Guid? postDirectionId = null,
        Guid? stateId = null,
        Guid? countryId = null,
        string? zip = null,
        string? aptSuite = null,
        double? latitude = null,
        double? longitude = null,
        string? commonPlaceName = null,
        string? comments = null,
        string? address = null)
        => Create(jurisdictionId, new LocationContent
        {
            StreetNumber = streetNumber,
            PreDirectionId = preDirectionId,
            StreetAddress = streetAddress,
            StreetTypeId = streetTypeId,
            PostDirectionId = postDirectionId,
            AptSuite = aptSuite,
            City = city,
            StateId = stateId,
            CountryId = countryId,
            Zip = zip,
            Latitude = latitude,
            Longitude = longitude,
            PlaceNames = commonPlaceName is null ? [] : [commonPlaceName],
            Comments = comments,
            Address = address,
        });
}
