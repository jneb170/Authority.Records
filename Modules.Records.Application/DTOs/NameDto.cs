using Modules.Records.Application.Abstractions.Audit;
namespace Modules.Records.Application.DTOs;

public sealed record NameDto(
    Guid Id,
    long RecordNumber,
    Guid JurisdictionId,
    Guid AgencyId,
    string NameType,
    string LastOrBusinessName,
    bool IsLocked,
    Guid? LockedByUserId,
    Guid CreatedBy,
    Guid? ModifiedBy,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    string? FirstName = null,
    string? MiddleName = null,
    Guid? SexId = null,
    Guid? RaceId = null,
    DateTime? DateOfBirth = null,
    string? DriversLicenseNumber = null,
    Guid? DriversLicenseStateId = null,
    int? HeightInches = null,
    int? WeightLbs = null,
    Guid? HairColorId = null,
    Guid? EyeColorId = null,
    Guid? SuffixId = null,
    string? PlaceOfBirth = null,
    string? FbiNumber = null,
    string? LocalNumber = null,
    string? PrimaryPhone = null,
    string? PrimaryPhoneExtension = null,
    string? WorkPhone = null,
    string? WorkPhoneExtension = null,
    string? OtherPhone = null,
    string? OtherPhoneExtension = null,
    string? SocialSecurityNumber = null,
    bool IsCitizen = false,
    DateTime? DeceasedDate = null,
    Guid? PrimaryLocationId = null,
    Guid? SecondaryLocationId = null,
    string? PrimaryMugshotUrl = null,
    Guid? EthnicityId = null,
    Guid? SkinToneId = null,
    bool IsUnidentified = false,
    string? FingerprintClassification = null,
    string? ModusOperandi = null,
    Guid? MergedIntoNameId = null,
    DateTime? MergedAtUtc = null,
    long? MergedIntoRecordNumber = null) : IAuditSubject
{
    /// <summary>The name, for the audit row of a search or list that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Name, Id, RecordNumber);

    /// <summary>True when this record was merged into another and is kept read only.</summary>
    public bool IsRetired => MergedIntoNameId.HasValue;
}
