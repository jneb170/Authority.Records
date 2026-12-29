using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>A location was saved: its content after the save.
/// <para>What roadmap 1.12 added is at the end, each with a default, so that an event stored before it still reads. One stored before its
/// PR 10 also has the point as text (<c>Coordinates</c>), which nothing reads: the numbers say the same.</para>
/// </summary>
/// <param name="ConfirmedDifferentFrom">The locations it matched that the person who saved it said are other places (D12). Null when there were none.</param>
/// <param name="LegacyCoordinatesText">The coordinate text nobody has read as a point, where the save left it (<c>Location.LegacyCoordinatesText</c>).
/// Null after a save that gave the point or took the text away.</param>
public sealed record LocationDetailsUpdatedDomainEvent(
    Guid LocationId,
    string? StreetNumber,
    Guid? PreDirectionId,
    string StreetAddress,
    Guid? StreetTypeId,
    Guid? PostDirectionId,
    string City,
    Guid? StateId,
    Guid? CountryId,
    string? Zip,
    string? AptSuite,
    string? CommonPlaceName,
    string? Comments,
    string? Address,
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
    string VerificationStatus = LocationVerificationStatuses.Unverified,
    double? Latitude = null,
    double? Longitude = null,
    string? CoordinateSource = null,
    int? CoordinateAccuracyMeters = null,
    string? GeocodeQuality = null,
    IReadOnlyList<Guid>? ConfirmedDifferentFrom = null,
    string? LegacyCoordinatesText = null) : DomainEvent;
