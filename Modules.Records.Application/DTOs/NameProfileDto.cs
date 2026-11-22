namespace Modules.Records.Application.DTOs;

/// <summary>
/// A name's repeating detail (current rows only; removed rows are left out) and its dated
/// description history, newest first. Picklist labels, addresses and report numbers are
/// resolved for display. A source report the reader's agency cannot see shows its type only.
/// </summary>
public sealed record NameProfileDto(
    Guid NameId,
    IReadOnlyList<NameAliasDto> Aliases,
    IReadOnlyList<NameAdditionalDateOfBirthDto> AdditionalDatesOfBirth,
    IReadOnlyList<NameIdentifierDto> Identifiers,
    IReadOnlyList<NameScarMarkTattooDto> ScarsMarksTattoos,
    IReadOnlyList<NameAddressDto> Addresses,
    IReadOnlyList<NameEmailDto> Emails,
    IReadOnlyList<NameEmployerDto> Employers,
    IReadOnlyList<NameDescriptorEntryDto> DescriptorHistory);

/// <summary>Who recorded a detail, when, and the report it came from.</summary>
public sealed record NameDetailProvenanceDto(
    DateTime RecordedAtUtc,
    Guid RecordedByUserId,
    string? SourceOwnerType,
    Guid? SourceOwnerId,
    long? SourceRecordNumber,
    string? SourceNumber);

public sealed record NameAliasDto(
    Guid Id, Guid? AliasTypeId, string? AliasTypeLabel,
    string LastOrBusinessName, string? FirstName, string? MiddleName,
    NameDetailProvenanceDto Provenance);

public sealed record NameAdditionalDateOfBirthDto(Guid Id, DateTime DateOfBirth, NameDetailProvenanceDto Provenance);

public sealed record NameIdentifierDto(
    Guid Id, Guid IdentifierTypeId, string? IdentifierTypeCode, string? IdentifierTypeLabel,
    string Value, string? IssuingAuthority,
    NameDetailProvenanceDto Provenance);

public sealed record NameScarMarkTattooDto(
    Guid Id, Guid? TypeId, string? TypeLabel, Guid? BodyLocationId, string? BodyLocationLabel,
    string Description,
    NameDetailProvenanceDto Provenance);

public sealed record NameAddressDto(
    Guid Id, Guid LocationId, long? LocationRecordNumber, string? AddressText,
    Guid? AddressTypeId, string? AddressTypeLabel, DateTime? FromDate, DateTime? ToDate,
    NameDetailProvenanceDto Provenance);

public sealed record NameEmailDto(Guid Id, string Address, NameDetailProvenanceDto Provenance);

public sealed record NameEmployerDto(
    Guid Id, string EmployerName, Guid? EmployerNameId, long? EmployerRecordNumber,
    string? Occupation, DateTime? FromDate, DateTime? ToDate,
    NameDetailProvenanceDto Provenance);

/// <summary>One dated description. <see cref="IsCurrent"/> marks the one the name shows now.</summary>
public sealed record NameDescriptorEntryDto(
    Guid Id, DateTime EffectiveDate, bool IsCurrent,
    int? HeightInches, int? WeightLbs,
    Guid? HairColorId, string? HairColorLabel,
    Guid? EyeColorId, string? EyeColorLabel,
    Guid? SkinToneId, string? SkinToneLabel,
    NameDetailProvenanceDto Provenance);
