using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.ReadModels;

public sealed class NameReadModel
{
    public Guid Id { get; private set; }
    public long RecordNumber { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string NameType { get; private set; } = string.Empty;
    public string LastOrBusinessName { get; private set; } = string.Empty;
    public string? FirstName { get; private set; }
    public string? MiddleName { get; private set; }
    public Guid? SexId { get; private set; }
    public Guid? RaceId { get; private set; }
    public DateTime? DateOfBirth { get; private set; }
    public string? DriversLicenseNumber { get; private set; }
    public Guid? DriversLicenseStateId { get; private set; }
    public int? HeightInches { get; private set; }
    public int? WeightLbs { get; private set; }
    public Guid? HairColorId { get; private set; }
    public Guid? EyeColorId { get; private set; }
    public Guid? SuffixId { get; private set; }
    public string? PlaceOfBirth { get; private set; }
    public string? FbiNumber { get; private set; }
    public string? LocalNumber { get; private set; }
    public string? PrimaryPhone { get; private set; }
    public string? PrimaryPhoneExtension { get; private set; }
    public string? WorkPhone { get; private set; }
    public string? WorkPhoneExtension { get; private set; }
    public string? OtherPhone { get; private set; }
    public string? OtherPhoneExtension { get; private set; }
    public string? SocialSecurityNumber { get; private set; }
    public bool IsCitizen { get; private set; }
    public DateTime? DeceasedDate { get; private set; }
    public bool IsLocked { get; private set; }
    public Guid? LockedByUserId { get; private set; }
    public Guid CreatedBy { get; private set; }
    public Guid? ModifiedBy { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// The name's content version when this row was copied from it (<c>NameReadModelSync</c>, and the rebuild). An
    /// answer built from the row carries it, and <c>RecordVersionBehavior</c> checks it against the record's: a row
    /// left behind is told by its older version, and a save made from its content is refused rather than written
    /// over the newer save. Empty on a row written before the column
    /// existed, until the name's next event or a rebuild.
    /// </summary>
    public Guid ContentVersion { get; private set; }
    public Guid? PrimaryLocationId { get; private set; }
    public Guid? SecondaryLocationId { get; private set; }
    public string? PrimaryMugshotUrl { get; private set; }

    // Master name index detail (LEITSC section 2)
    public Guid? EthnicityId { get; private set; }
    public Guid? SkinToneId { get; private set; }
    public bool IsUnidentified { get; private set; }
    public string? FingerprintClassification { get; private set; }
    public string? ModusOperandi { get; private set; }

    /// <summary>Set while the name is retired into another by a merge. Retired names are left out of lists, searches and matching.</summary>
    public Guid? MergedIntoNameId { get; private set; }
    public DateTime? MergedAtUtc { get; private set; }

    private NameReadModel() { } // EF

    public static NameReadModel Create(
        Guid id,
        long recordNumber,
        Guid jurisdictionId,
        Guid agencyId,
        string nameType,
        string lastOrBusinessName,
        string? firstName,
        string? middleName,
        Guid? sexId,
        Guid? raceId,
        DateTime? dateOfBirth,
        string? driversLicenseNumber,
        Guid? driversLicenseStateId,
        int? heightInches,
        int? weightLbs,
        Guid? hairColorId,
        Guid? eyeColorId,
        Guid? suffixId,
        string? placeOfBirth,
        string? fbiNumber,
        string? localNumber,
        string? socialSecurityNumber,
        bool isCitizen,
        DateTime? deceasedDate,
        DateTime createdAtUtc,
        Guid createdBy,
        string? primaryPhone = null,
        string? primaryPhoneExtension = null,
        string? workPhone = null,
        string? workPhoneExtension = null,
        string? otherPhone = null,
        string? otherPhoneExtension = null)
    {
        return new NameReadModel
        {
            Id                    = id,
            RecordNumber          = recordNumber,
            JurisdictionId        = jurisdictionId,
            AgencyId              = agencyId,
            NameType              = nameType,
            LastOrBusinessName    = lastOrBusinessName,
            FirstName             = firstName,
            MiddleName            = middleName,
            SexId                 = sexId,
            RaceId                = raceId,
            DateOfBirth           = dateOfBirth,
            DriversLicenseNumber  = driversLicenseNumber,
            DriversLicenseStateId = driversLicenseStateId,
            HeightInches          = heightInches,
            WeightLbs             = weightLbs,
            HairColorId           = hairColorId,
            EyeColorId            = eyeColorId,
            SuffixId              = suffixId,
            PlaceOfBirth          = placeOfBirth,
            FbiNumber             = fbiNumber,
            LocalNumber           = localNumber,
            PrimaryPhone          = primaryPhone,
            PrimaryPhoneExtension = primaryPhoneExtension,
            WorkPhone             = workPhone,
            WorkPhoneExtension    = workPhoneExtension,
            OtherPhone            = otherPhone,
            OtherPhoneExtension   = otherPhoneExtension,
            SocialSecurityNumber  = socialSecurityNumber,
            IsCitizen             = isCitizen,
            DeceasedDate          = deceasedDate,
            IsLocked              = false,
            CreatedBy             = createdBy,
            CreatedAtUtc          = createdAtUtc,
            UpdatedAtUtc          = createdAtUtc,
        };
    }

    /// <summary>
    /// The row for <paramref name="name"/> as it stands now. This and <see cref="Refresh"/> are the one mapping from a
    /// name to its row: the projection (<c>NameReadModelSync</c>) and the read-model rebuild both use it, so the two
    /// cannot drift. <paramref name="primaryMugshotUrl"/> is the photo the name's lists show
    /// (<c>MugshotPreviews</c>).
    /// </summary>
    public static NameReadModel From(Name name, string? primaryMugshotUrl)
    {
        var readModel = new NameReadModel { Id = name.Id };
        readModel.Refresh(name, primaryMugshotUrl);
        return readModel;
    }

    /// <summary>
    /// Copies every column from <paramref name="name"/> as it stands, so a late or repeated event cannot put older
    /// content back. A deleted name has no row; the caller removes it.
    /// </summary>
    public void Refresh(Name name, string? primaryMugshotUrl)
    {
        RecordNumber          = name.RecordNumber;
        JurisdictionId        = name.JurisdictionId;
        AgencyId              = name.AgencyId;
        NameType              = name.NameType;
        LastOrBusinessName    = name.LastOrBusinessName;
        FirstName             = name.FirstName;
        MiddleName            = name.MiddleName;
        SexId                 = name.SexId;
        RaceId                = name.RaceId;
        DateOfBirth           = name.DateOfBirth;
        DriversLicenseNumber  = name.DriversLicenseNumber;
        DriversLicenseStateId = name.DriversLicenseStateId;
        HeightInches          = name.HeightInches;
        WeightLbs             = name.WeightLbs;
        HairColorId           = name.HairColorId;
        EyeColorId            = name.EyeColorId;
        SuffixId              = name.SuffixId;
        PlaceOfBirth          = name.PlaceOfBirth;
        FbiNumber             = name.FbiNumber;
        LocalNumber           = name.LocalNumber;
        PrimaryPhone          = name.PrimaryPhone;
        PrimaryPhoneExtension = name.PrimaryPhoneExtension;
        WorkPhone             = name.WorkPhone;
        WorkPhoneExtension    = name.WorkPhoneExtension;
        OtherPhone            = name.OtherPhone;
        OtherPhoneExtension   = name.OtherPhoneExtension;
        SocialSecurityNumber  = name.SocialSecurityNumber;
        IsCitizen             = name.IsCitizen;
        DeceasedDate          = name.DeceasedDate;
        IsLocked              = name.IsLocked;
        LockedByUserId        = name.IsLocked ? name.LockedByUserId : null;
        CreatedBy             = name.CreatedBy;
        ModifiedBy            = RecordEdits.LastEditedBy(name);
        CreatedAtUtc          = name.CreatedAt;
        UpdatedAtUtc          = name.ModifiedAt ?? name.CreatedAt;
        ContentVersion = name.ContentVersion;
        PrimaryLocationId     = name.PrimaryLocationId;
        SecondaryLocationId   = name.SecondaryLocationId;
        PrimaryMugshotUrl     = primaryMugshotUrl;
        EthnicityId               = name.EthnicityId;
        SkinToneId                = name.SkinToneId;
        IsUnidentified            = name.IsUnidentified;
        FingerprintClassification = name.FingerprintClassification;
        ModusOperandi             = name.ModusOperandi;
        MergedIntoNameId      = name.MergedIntoNameId;
        MergedAtUtc           = name.MergedIntoNameId.HasValue ? name.MergedAtUtc : null;
    }

    public void ApplyDetailsChanged(
        string nameType,
        string lastOrBusinessName,
        string? firstName,
        string? middleName,
        Guid? sexId,
        Guid? raceId,
        DateTime? dateOfBirth,
        string? driversLicenseNumber,
        Guid? driversLicenseStateId,
        int? heightInches,
        int? weightLbs,
        Guid? hairColorId,
        Guid? eyeColorId,
        Guid? suffixId,
        string? placeOfBirth,
        string? fbiNumber,
        string? localNumber,
        string? socialSecurityNumber,
        bool isCitizen,
        DateTime? deceasedDate,
        string? primaryPhone = null,
        string? primaryPhoneExtension = null,
        string? workPhone = null,
        string? workPhoneExtension = null,
        string? otherPhone = null,
        string? otherPhoneExtension = null)
    {
        NameType              = nameType;
        LastOrBusinessName    = lastOrBusinessName;
        FirstName             = firstName;
        MiddleName            = middleName;
        SexId                 = sexId;
        RaceId                = raceId;
        DateOfBirth           = dateOfBirth;
        DriversLicenseNumber  = driversLicenseNumber;
        DriversLicenseStateId = driversLicenseStateId;
        HeightInches          = heightInches;
        WeightLbs             = weightLbs;
        HairColorId           = hairColorId;
        EyeColorId            = eyeColorId;
        SuffixId              = suffixId;
        PlaceOfBirth          = placeOfBirth;
        FbiNumber             = fbiNumber;
        LocalNumber           = localNumber;
        PrimaryPhone          = primaryPhone;
        PrimaryPhoneExtension = primaryPhoneExtension;
        WorkPhone             = workPhone;
        WorkPhoneExtension    = workPhoneExtension;
        OtherPhone            = otherPhone;
        OtherPhoneExtension   = otherPhoneExtension;
        SocialSecurityNumber  = socialSecurityNumber;
        IsCitizen             = isCitizen;
        DeceasedDate          = deceasedDate;
        UpdatedAtUtc          = DateTime.UtcNow;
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

    public void ApplyLocationChanged(Guid? primaryLocationId, Guid? secondaryLocationId)
    {
        PrimaryLocationId   = primaryLocationId;
        SecondaryLocationId = secondaryLocationId;
        UpdatedAtUtc        = DateTime.UtcNow;
    }

    public void ApplyPrimaryMugshot(string? primaryMugshotUrl)
    {
        PrimaryMugshotUrl = primaryMugshotUrl;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public NameDto ToDto() => new(
        Id, RecordNumber, JurisdictionId, AgencyId, NameType, LastOrBusinessName,
        IsLocked, LockedByUserId, CreatedBy, ModifiedBy, CreatedAtUtc, UpdatedAtUtc,
        FirstName, MiddleName, SexId, RaceId, DateOfBirth,
        DriversLicenseNumber, DriversLicenseStateId, HeightInches, WeightLbs,
        HairColorId, EyeColorId,
        SuffixId, PlaceOfBirth, FbiNumber, LocalNumber,
        PrimaryPhone, PrimaryPhoneExtension, WorkPhone, WorkPhoneExtension, OtherPhone, OtherPhoneExtension,
        SocialSecurityNumber, IsCitizen, DeceasedDate,
        PrimaryLocationId, SecondaryLocationId, PrimaryMugshotUrl,
        EthnicityId, SkinToneId, IsUnidentified, FingerprintClassification, ModusOperandi,
        MergedIntoNameId, MergedAtUtc) { Version = ContentVersion };
}
