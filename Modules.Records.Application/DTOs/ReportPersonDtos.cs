namespace Modules.Records.Application.DTOs;

/// <summary>The people on a report: those linked to it in a role, and the people its linked arrests and citations name.</summary>
public sealed record ReportPersonsDto(
    IReadOnlyList<ReportPersonDto> People,
    IReadOnlyList<LinkedArresteeDto> Arrestees);

/// <summary>
/// A person on a report in one role, described as the report recorded them
/// (<see cref="Snapshot"/>), with what the report says about them. The name record's number is
/// the record the involvement points at now, which after a merge may differ from the one copied.
/// A person whose name record was deleted stays on the report, shown from the copy, with
/// <see cref="NameRecordDeleted"/> set. The deleted record's number is given only to a reader who may see deleted names
/// (roadmap 1.3, D30); for anyone else <see cref="NameRecordNumber"/> is null, and so is the copy's
/// <see cref="ReportPersonSnapshotDto.SourceNameRecordNumber"/> when the copy came from that record.
/// </summary>
public sealed record ReportPersonDto(
    Guid InvolvementId,
    Guid NameId,
    long? NameRecordNumber,
    bool NameRecordDeleted,
    Guid RoleId,
    string? RoleValue,
    string? RoleLabel,
    int SequenceNumber,
    DateTime? InvolvedOn,
    ReportPersonSnapshotDto? Snapshot,
    int? AgeAtTime,
    bool? StatementTaken,
    int? EstimatedAgeLow,
    int? EstimatedAgeHigh,
    string? DescriptionAtTime,
    bool NameRecordDiffers,
    DateTime LinkedAtUtc);

/// <summary>The report's copy of a person, with picklist labels resolved.</summary>
public sealed record ReportPersonSnapshotDto(
    string NameType,
    string DisplayName,
    string LastOrBusinessName,
    string? FirstName,
    string? MiddleName,
    string? Suffix,
    string? Sex,
    string? Race,
    string? Ethnicity,
    DateTime? DateOfBirth,
    int? HeightInches,
    int? WeightLbs,
    string? HairColor,
    string? EyeColor,
    string? SkinTone,
    bool IsUnidentified,
    string? Address,
    string? Phone,
    string? PhoneExtension,
    long? SourceNameRecordNumber,
    DateTime CapturedAtUtc);

/// <summary>
/// The person a linked arrest or citation names, read live from that record and its own copy
/// of the person, so the report never holds a second copy that could disagree.
/// A citation counts as an arrest by summons for reporting (NIBRS type of arrest "S").
/// </summary>
public sealed record LinkedArresteeDto(
    string RecordType,
    Guid RecordId,
    long RecordNumber,
    string? RecordNum,
    DateTime Date,
    Guid? NameId,
    long? NameRecordNumber,
    string DisplayName,
    DateTime? DateOfBirth,
    int? AgeAtTime,
    string? Sex,
    string? Race);
