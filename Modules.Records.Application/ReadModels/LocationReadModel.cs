using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

public sealed class LocationReadModel
{
    public Guid Id { get; private set; }
    public long RecordNumber { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public string? StreetNumber { get; private set; }
    public Guid? PreDirectionId { get; private set; }
    public string StreetAddress { get; private set; } = string.Empty;
    public Guid? StreetTypeId { get; private set; }
    public Guid? PostDirectionId { get; private set; }
    public string City { get; private set; } = string.Empty;
    public Guid? StateId { get; private set; }
    public Guid? CountryId { get; private set; }
    public string? Zip { get; private set; }
    public string? AptSuite { get; private set; }

    // Roadmap 1.12 PR 3: the point as numbers, which maps, radius searches and duplicate matching read.
    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public string? CoordinateSource { get; private set; }
    public int? CoordinateAccuracyMeters { get; private set; }
    public string? GeocodeQuality { get; private set; }

    /// <summary><see cref="Location.LegacyCoordinatesText"/>.</summary>
    public string? LegacyCoordinatesText { get; private set; }

    public bool CoordinatesUnreadable { get; private set; }

    public string? CommonPlaceName { get; private set; }
    public string? Comments { get; private set; }
    public string? Address { get; private set; }

    // Roadmap 1.12. The names after the first are in LocationPlaceNames, which the queries read with the rows
    // (LocationAddressFormatter.ToDtosAsync).
    public string Kind { get; private set; } = LocationKinds.Address;
    public Guid? CrossPreDirectionId { get; private set; }
    public string? CrossStreetName { get; private set; }
    public Guid? CrossStreetTypeId { get; private set; }
    public Guid? CrossPostDirectionId { get; private set; }
    public string? UnitType { get; private set; }
    public string? County { get; private set; }
    public string? PlaceDescription { get; private set; }
    public string? PremiseTypeCode { get; private set; }
    public int? Floors { get; private set; }
    public string VerificationStatus { get; private set; } = LocationVerificationStatuses.Unverified;
    public DateTime? VerifiedAtUtc { get; private set; }
    public Guid? VerifiedByUserId { get; private set; }

    // Roadmap 1.12 PR 4 (D31): the keys the list and the search compare. Never part of an answer.
    public int? StreetNumberValue { get; private set; }
    public string? StreetKey { get; private set; }
    public string? CrossStreetKey { get; private set; }

    public bool IsLocked { get; private set; }
    public Guid? LockedByUserId { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Guid? ModifiedBy { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// The location's content version when this row was copied from it (<c>LocationReadModelSync</c>). An
    /// answer built from the row carries it, and <c>RecordVersionBehavior</c> checks it against the record's: a row
    /// left behind is told by its older version, and a save made from its content is refused rather than written
    /// over the newer save. Empty on a row written before the column
    /// existed, until the location's next event (the read-model rebuild does not write locations).
    /// </summary>
    public Guid ContentVersion { get; private set; }

    private LocationReadModel() { } // EF Core materialization

    /// <summary>
    /// The row for <paramref name="location"/> as it stands now. This and <see cref="Refresh"/> are the one mapping
    /// from a location to its row, which the projection (<c>LocationReadModelSync</c>) uses for every event.
    /// </summary>
    public static LocationReadModel From(Location location)
    {
        var readModel = new LocationReadModel { Id = location.Id };
        readModel.Refresh(location);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="location"/> as it stands, so a late or repeated event cannot put older
    /// content back. A deleted location has no row; the caller removes it.
    /// </summary>
    public void Refresh(Location location)
    {
        RecordNumber    = location.RecordNumber;
        JurisdictionId  = location.JurisdictionId;
        StreetNumber    = location.StreetNumber;
        PreDirectionId  = location.PreDirectionId;
        StreetAddress   = location.StreetAddress;
        StreetTypeId    = location.StreetTypeId;
        PostDirectionId = location.PostDirectionId;
        City            = location.City;
        StateId         = location.StateId;
        CountryId       = location.CountryId;
        Zip             = location.Zip;
        AptSuite        = location.AptSuite;
        Latitude                 = location.Latitude;
        Longitude                = location.Longitude;
        CoordinateSource         = location.CoordinateSource;
        CoordinateAccuracyMeters = location.CoordinateAccuracyMeters;
        GeocodeQuality           = location.GeocodeQuality;
        LegacyCoordinatesText    = location.LegacyCoordinatesText;
        CoordinatesUnreadable    = location.CoordinatesUnreadable;
        CommonPlaceName = location.CommonPlaceName;
        Comments        = location.Comments;
        Address         = location.Address;
        Kind                 = location.Kind;
        CrossPreDirectionId  = location.CrossPreDirectionId;
        CrossStreetName      = location.CrossStreetName;
        CrossStreetTypeId    = location.CrossStreetTypeId;
        CrossPostDirectionId = location.CrossPostDirectionId;
        UnitType             = location.UnitType;
        County               = location.County;
        PlaceDescription     = location.PlaceDescription;
        PremiseTypeCode      = location.PremiseTypeCode;
        Floors               = location.Floors;
        VerificationStatus   = location.VerificationStatus;
        VerifiedAtUtc        = location.VerifiedAtUtc;
        VerifiedByUserId     = location.VerifiedByUserId;
        StreetNumberValue    = location.StreetNumberValue;
        StreetKey            = location.StreetKey;
        CrossStreetKey       = location.CrossStreetKey;
        IsLocked        = location.IsLocked;
        LockedByUserId  = location.IsLocked ? location.LockedByUserId : null;
        CreatedBy       = location.CreatedBy;
        ModifiedBy      = RecordEdits.LastEditedBy(location);
        CreatedAtUtc    = location.CreatedAt;
        UpdatedAtUtc    = location.ModifiedAt ?? location.CreatedAt;
        ContentVersion = location.ContentVersion;
    }

    public LocationDto ToDto() => new(
        Id, RecordNumber, JurisdictionId,
        StreetNumber, PreDirectionId, StreetAddress, StreetTypeId, PostDirectionId,
        City, StateId, CountryId, Zip, AptSuite, CommonPlaceName, Comments,
        Address, IsLocked, LockedByUserId, CreatedBy, ModifiedBy, CreatedAtUtc, UpdatedAtUtc)
    {
        Version = ContentVersion,
        Kind = Kind,
        CrossPreDirectionId = CrossPreDirectionId,
        CrossStreetName = CrossStreetName,
        CrossStreetTypeId = CrossStreetTypeId,
        CrossPostDirectionId = CrossPostDirectionId,
        UnitType = UnitType,
        County = County,
        PlaceDescription = PlaceDescription,
        PlaceNames = LocationPlaceName.List(CommonPlaceName, []),
        PremiseTypeCode = PremiseTypeCode,
        Floors = Floors,
        VerificationStatus = VerificationStatus,
        VerifiedAtUtc = VerifiedAtUtc,
        Latitude = Latitude,
        Longitude = Longitude,
        CoordinateSource = CoordinateSource,
        CoordinateAccuracyMeters = CoordinateAccuracyMeters,
        GeocodeQuality = GeocodeQuality,
        LegacyCoordinatesText = LegacyCoordinatesText,
        CoordinatesUnreadable = CoordinatesUnreadable,
    };
}
