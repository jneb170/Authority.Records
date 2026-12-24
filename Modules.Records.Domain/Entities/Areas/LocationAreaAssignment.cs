using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Entities.Areas;

/// <summary>Which area of a boundary version a place is in, and how that is known (roadmap 1.12, D18).</summary>
public sealed record AreaPlacement
{
    public static readonly AreaPlacement NoCoordinates = new(AreaAssignmentMethods.NoCoordinates, null);
    public static readonly AreaPlacement OutsideAreas = new(AreaAssignmentMethods.OutsideAreas, null);

    private AreaPlacement(string method, string? areaCode) => (Method, AreaCode) = (method, areaCode);

    /// <summary>One of <see cref="AreaAssignmentMethods"/>.</summary>
    public string Method { get; }

    /// <summary>The <see cref="Area.Code"/>; null when the place is in none of the version's areas.</summary>
    public string? AreaCode { get; }

    /// <summary>The address is in the agency's own table of streets.</summary>
    public bool AddressMatched => Method == AreaAssignmentMethods.AddressRange;

    public static AreaPlacement ByAddress(string areaCode) => new(AreaAssignmentMethods.AddressRange, areaCode);

    public static AreaPlacement ByPoint(string areaCode) => new(AreaAssignmentMethods.Polygon, areaCode);
}

/// <summary>
/// The area of one layer a location is in today, for the layer's agency (roadmap 1.12, D18). The location is shared by the jurisdiction
/// and says nothing of it: two agencies have beats of their own. It is worked out from the location and the version in force, by the
/// program alone, and can be again at any time. Where a report's place was on the report's day is the report's own to keep.
/// </summary>
public sealed class LocationAreaAssignment
{
    public Guid LayerId { get; private set; }
    public Guid LocationId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The version of the layer it was placed by.</summary>
    public Guid VersionId { get; private set; }

    /// <summary>One of <see cref="AreaAssignmentMethods"/>.</summary>
    public string Method { get; private set; } = string.Empty;

    /// <summary>The code of the version's area it is in; null when it is in none.</summary>
    public string? AreaCode { get; private set; }

    private LocationAreaAssignment() { } // EF

    public LocationAreaAssignment(AreaLayerVersion version, Guid locationId, AreaPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(version);
        (LayerId, JurisdictionId, AgencyId, LocationId) = (version.LayerId, version.JurisdictionId, version.AgencyId, locationId);
        Place(version, placement);
    }

    /// <summary>Places it by a version of the same layer.</summary>
    public void Place(AreaLayerVersion version, AreaPlacement placement)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(placement);
        if (version.LayerId != LayerId)
            throw new ArgumentException("The version is another layer's.", nameof(version));
        (VersionId, Method, AreaCode) = (version.Id, placement.Method, placement.AreaCode);
    }
}
