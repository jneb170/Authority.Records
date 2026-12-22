using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Raised when a name's details change. Deliberately carries no SSN: events are stored in the
/// outbox, so the value would end up in plain text there (issue #121). The other identifiers are
/// in the outbox until the event is delivered and a week old; the audit row masks them by their
/// property names (<c>AuditIdentifierNames</c>, CJIS AU-3(3)).
/// <see cref="SocialSecurityNumberChanged"/> records that it changed;
/// projections read the value from the Name itself. The modus operandi is free text written
/// for investigators and is treated the same way (<see cref="ModusOperandiChanged"/>).
/// </summary>
public sealed record NameDetailsUpdatedDomainEvent(
    Guid NameId,
    string NameType,
    string LastOrBusinessName,
    string? FirstName,
    string? MiddleName,
    Guid? SexId,
    Guid? RaceId,
    DateTime? DateOfBirth,
    string? DriversLicenseNumber,
    Guid? DriversLicenseStateId,
    int? HeightInches,
    int? WeightLbs,
    Guid? HairColorId,
    Guid? EyeColorId,
    Guid? SuffixId,
    string? PlaceOfBirth,
    string? FbiNumber,
    string? LocalNumber,
    string? PrimaryPhone,
    string? PrimaryPhoneExtension,
    string? WorkPhone,
    string? WorkPhoneExtension,
    string? OtherPhone,
    string? OtherPhoneExtension,
    bool SocialSecurityNumberChanged,
    bool IsCitizen,
    DateTime? DeceasedDate,
    Guid? PrimaryLocationId,
    Guid? SecondaryLocationId,
    Guid? ModifiedBy,
    Guid? EthnicityId = null,
    Guid? SkinToneId = null,
    bool IsUnidentified = false,
    string? FingerprintClassification = null,
    bool ModusOperandiChanged = false) : DomainEvent;
