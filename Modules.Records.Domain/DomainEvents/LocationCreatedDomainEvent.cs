using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>A location was added to the master index.
/// <para>What roadmap 1.12 added is at the end, each with a default, so that an event stored before it still reads.</para>
/// </summary>
/// <param name="ConfirmedDifferentFrom">The locations it matched that the person who saved it said are other places (D12). Null when there were none.</param>
public sealed record LocationCreatedDomainEvent(
    Guid LocationId,
    Guid JurisdictionId,
    string? CommonPlaceName,
    string StreetAddress,
    string City,
    Guid? StateId,
    string Kind = LocationKinds.Address,
    Guid? CrossPreDirectionId = null,
    string? CrossStreetName = null,
    Guid? CrossStreetTypeId = null,
    Guid? CrossPostDirectionId = null,
    string? UnitType = null,
    string? County = null,
    string? PlaceDescription = null,
    IReadOnlyList<string>? PlaceNames = null,
    string? PremiseTypeCode = null,
    int? Floors = null,
    double? Latitude = null,
    double? Longitude = null,
    string? CoordinateSource = null,
    int? CoordinateAccuracyMeters = null,
    string? GeocodeQuality = null,
    IReadOnlyList<Guid>? ConfirmedDifferentFrom = null) : DomainEvent;
