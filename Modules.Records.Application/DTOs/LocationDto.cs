using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.DTOs;

public sealed record LocationDto(
    Guid Id,
    long RecordNumber,
    Guid JurisdictionId,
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
    bool IsLocked,
    Guid? LockedByUserId,
    Guid CreatedBy,
    Guid? ModifiedBy,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc) : IAuditSubject
{
    /// <summary>The location, for the audit row of a search or list that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Location, Id, RecordNumber);

    /// <summary>
    /// The record's content version (1.25 PR 5), to send back as <c>expectedVersion</c> with a save; a save over a
    /// newer one is refused. It is a version at which the record and this answer's content agreed: the read model's
    /// row carries the version it was copied with, and <c>RecordVersionBehavior</c> keeps it where it is still the
    /// record's, and gives one that matches nothing where a projection has left the row behind (so a save made from
    /// the older content is refused).
    /// </summary>
    public Guid Version { get; init; }

    /// <summary>
    /// A name of the place, or words in its texts, were left out of this copy because they name a protected person (roadmap 1.12, 1.27), so
    /// <see cref="Version"/> is <c>PlaceWords.VersionShown</c>'s. Never part of an answer.
    /// </summary>
    internal bool HidesWords { get; init; }

    /// <summary>
    /// "4521 N Maple Ave": number, directions, street name and street type, with the picklist ids resolved
    /// (issue #135). For a location that is not a street address, what says where it is instead: "15th St &amp; K Ave", the
    /// place's name or description, or its coordinates (roadmap 1.12). Filled in by the location queries; format with
    /// <see cref="Locations.LocationAddressFormatter"/> rather than reading it directly.
    /// </summary>
    public string? StreetLine { get; init; }

    /// <summary>
    /// The street or streets of <see cref="StreetLine"/> alone, without a place's name or description or its coordinates: what an
    /// output that must not give those prints, and what a sentence made for a narrative says of a named or described place (roadmap 4.13,
    /// E18), since a place's name can be a person's. Empty when the location has no street; null when it wasn't resolved.
    /// </summary>
    public string? Streets { get; init; }

    /// <summary>What the location is: Address, Intersection, NamedPlace, DescribedPlace or CoordinatesOnly (roadmap 1.12, D1).</summary>
    public string Kind { get; init; } = LocationKinds.Address;

    // The second street of an intersection, in the same parts as the street (D3).
    public Guid? CrossPreDirectionId { get; init; }
    public string? CrossStreetName { get; init; }
    public Guid? CrossStreetTypeId { get; init; }
    public Guid? CrossPostDirectionId { get; init; }

    /// <summary>What <see cref="AptSuite"/> numbers: APT, STE, UNIT, LOT, BLDG, FL, RM, SPC or TRLR (D5).</summary>
    public string? UnitType { get; init; }

    public string? County { get; init; }

    /// <summary>Where it is, in words, for a place with no address.</summary>
    public string? PlaceDescription { get; init; }

    /// <summary>Every name the location is known by, in order; the first is <see cref="CommonPlaceName"/> (D6).</summary>
    public IReadOnlyList<string> PlaceNames { get; init; } = [];

    /// <summary>What the premises are: a NIBRS location type code (D17).</summary>
    public string? PremiseTypeCode { get; init; }

    public int? Floors { get; init; }

    /// <summary>Unverified, or Verified when a person has confirmed the location (D8).</summary>
    public string VerificationStatus { get; init; } = LocationVerificationStatuses.Unverified;

    /// <summary>When a person last confirmed it; null while it is unverified. Who did is not told, here or by <see cref="ModifiedBy"/>: the audit log has it.</summary>
    public DateTime? VerifiedAtUtc { get; init; }

    /// <summary>In decimal degrees, with <see cref="Longitude"/>: both or neither (D4).</summary>
    public double? Latitude { get; init; }

    public double? Longitude { get; init; }

    /// <summary>
    /// Where the point came from: Geocoder, Gps, MapPin, Typed, Unspecified (nobody said) or Legacy (read from text recorded before
    /// the numbers). Null when there is no point.
    /// </summary>
    public string? CoordinateSource { get; init; }

    /// <summary>How far off the point can be, in whole meters, where its source said.</summary>
    public int? CoordinateAccuracyMeters { get; init; }

    /// <summary>How close the geocoder's match was: Rooftop, Interpolated, Center or Approximate.</summary>
    public string? GeocodeQuality { get; init; }

    /// <summary>
    /// Coordinates recorded as text before the numbers that no point has taken the place of (D10), as they were typed: for a person to tell
    /// what point was meant. A save of the location leaves them as they are; one that gives the point, or that says nobody can tell
    /// (<c>dismissUnreadCoordinates</c>), takes them away.
    /// </summary>
    public string? LegacyCoordinatesText { get; init; }

    /// <summary><see cref="LegacyCoordinatesText"/> could not be read as a point, so the location is on no map until somebody gives one.</summary>
    public bool CoordinatesUnreadable { get; init; }
}
