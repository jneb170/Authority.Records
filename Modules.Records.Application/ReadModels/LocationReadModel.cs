using Modules.Records.Application.DTOs;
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
    public string? Coordinates { get; private set; }
    public string? CommonPlaceName { get; private set; }
    public string? Comments { get; private set; }
    public string? Address { get; private set; }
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

    public static LocationReadModel Create(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        string? streetNumber,
        Guid? preDirectionId,
        string streetAddress,
        Guid? streetTypeId,
        Guid? postDirectionId,
        string city,
        Guid? stateId,
        Guid? countryId,
        string? zip,
        string? aptSuite,
        string? coordinates,
        string? commonPlaceName,
        string? comments,
        string? address,
        DateTime createdAtUtc,
        Guid createdBy)
    {
        return new LocationReadModel
        {
            Id             = id,
            RecordNumber   = recordNumber,
            JurisdictionId = jurisdictionId,
            StreetNumber   = streetNumber,
            PreDirectionId = preDirectionId,
            StreetAddress  = streetAddress,
            StreetTypeId   = streetTypeId,
            PostDirectionId = postDirectionId,
            City           = city,
            StateId        = stateId,
            CountryId      = countryId,
            Zip            = zip,
            AptSuite       = aptSuite,
            Coordinates    = coordinates,
            CommonPlaceName = commonPlaceName,
            Comments       = comments,
            Address        = address,
            IsLocked       = false,
            CreatedBy      = createdBy,
            CreatedAtUtc   = createdAtUtc,
            UpdatedAtUtc   = createdAtUtc,
        };
    }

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
        Coordinates     = location.Coordinates;
        CommonPlaceName = location.CommonPlaceName;
        Comments        = location.Comments;
        Address         = location.Address;
        IsLocked        = location.IsLocked;
        LockedByUserId  = location.IsLocked ? location.LockedByUserId : null;
        CreatedBy       = location.CreatedBy;
        ModifiedBy      = RecordEdits.LastEditedBy(location);
        CreatedAtUtc    = location.CreatedAt;
        UpdatedAtUtc    = location.ModifiedAt ?? location.CreatedAt;
        ContentVersion = location.ContentVersion;
    }

    public void ApplyDetailsChanged(
        string? streetNumber,
        Guid? preDirectionId,
        string streetAddress,
        Guid? streetTypeId,
        Guid? postDirectionId,
        string city,
        Guid? stateId,
        Guid? countryId,
        string? zip,
        string? aptSuite,
        string? coordinates,
        string? commonPlaceName,
        string? comments,
        string? address)
    {
        StreetNumber    = streetNumber;
        PreDirectionId  = preDirectionId;
        StreetAddress   = streetAddress;
        StreetTypeId    = streetTypeId;
        PostDirectionId = postDirectionId;
        City            = city;
        StateId         = stateId;
        CountryId       = countryId;
        Zip             = zip;
        AptSuite        = aptSuite;
        Coordinates     = coordinates;
        CommonPlaceName = commonPlaceName;
        Comments        = comments;
        Address         = address;
        UpdatedAtUtc    = DateTime.UtcNow;
    }

    public void ApplyLockAcquired(Guid userId)
    {
        IsLocked       = true;
        LockedByUserId = userId;
    }

    public void ApplyModifiedAudit(Guid? modifiedBy, DateTime? modifiedAt, DateTime? createdAtFallback = null)
    {
        ModifiedBy   = modifiedBy;
        UpdatedAtUtc = modifiedAt ?? createdAtFallback ?? UpdatedAtUtc;
    }

    public LocationDto ToDto() => new(
        Id, RecordNumber, JurisdictionId,
        StreetNumber, PreDirectionId, StreetAddress, StreetTypeId, PostDirectionId,
        City, StateId, CountryId, Zip, AptSuite, Coordinates, CommonPlaceName, Comments,
        Address, IsLocked, LockedByUserId, CreatedBy, ModifiedBy, CreatedAtUtc, UpdatedAtUtc) { Version = ContentVersion };
}
