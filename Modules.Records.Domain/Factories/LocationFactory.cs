using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Factories;

/// <summary>Creates locations for the master location index.</summary>
public sealed class LocationFactory
{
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
        string? coordinates = null,
        string? commonPlaceName = null,
        string? comments = null,
        string? address = null)
        => new(jurisdictionId, streetAddress, city, streetNumber, preDirectionId, streetTypeId,
            postDirectionId, stateId, countryId, zip, aptSuite, coordinates, commonPlaceName, comments, address);
}
