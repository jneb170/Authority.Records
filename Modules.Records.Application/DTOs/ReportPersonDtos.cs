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
    DateTime LinkedAtUtc)
{
    /// <summary>
    /// The victim pseudonym in force for this person on the report, where the agency's screens show pseudonyms (roadmap
    /// 1.27): shown beside the true name to a user who may see it, or in its place (<see cref="NameWithheld"/>).
    /// </summary>
    public string? Pseudonym { get; init; }

    /// <summary>
    /// The person is a victim with a pseudonym in force and the caller may not see their name (roadmap 1.27): the copy's
    /// name is the pseudonym, its date of birth, address, phone and record number are left out, <see cref="NameId"/> is
    /// empty and <see cref="NameRecordNumber"/> null, so nothing on the row leads to the name record.
    /// </summary>
    public bool NameWithheld { get; init; }

    /// <summary>
    /// <see cref="DescriptionAtTime"/> holds a pseudonym victim's name, phone, address or date of birth, replaced for a
    /// caller who may not see it; only a caller who may can change it (roadmap 1.27).
    /// </summary>
    public bool DescriptionWithheld { get; init; }

    /// <summary>
    /// For an organization, its type as the name record holds it now (roadmap 1.13, D2: one of <c>GET
    /// /names/organization-types</c>' codes), so a screen that links it as a NIBRS victim can suggest the victim's type (D17);
    /// null for a person, an organization whose type is not recorded, and a reader who may not read names or see the record.
    /// </summary>
    public string? OrganizationType { get; init; }

    /// <summary>
    /// The version of the incident this entry was read with, null on an arrest's or a citation's (roadmap 1.27 follow-up):
    /// send it back as <c>expectedVersion</c> with the row's save, which is refused (409 <c>concurrency</c>) once the
    /// incident has moved on, as it does when a victim's pseudonym is withdrawn (<c>IncidentEntryVersions</c>).
    /// </summary>
    public Guid? IncidentVersion { get; init; }
}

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
    string? Race)
{
    /// <summary>The victim pseudonym in force for this person on the incident (roadmap 1.27), as on <see cref="ReportPersonDto.Pseudonym"/>.</summary>
    public string? Pseudonym { get; init; }

    /// <summary>The caller may not see this victim's name: as <see cref="ReportPersonDto.NameWithheld"/>.</summary>
    public bool NameWithheld { get; init; }

    /// <summary>
    /// <c>Person</c> or <c>Business</c> (<see cref="Modules.Records.Domain.Common.NameTypes"/>), as the record's copy (or,
    /// with none, the name record) has it: a citation's defendant can be a business, which is never linked as a NIBRS
    /// offender (usability item 6).
    /// </summary>
    public string NameType { get; init; } = Modules.Records.Domain.Common.NameTypes.Person;

    /// <summary>
    /// The name record the arrest or citation holds is not in the name index as the caller finds it (deleted, or hidden
    /// from them): the row is the record's own copy, and <see cref="NameId"/> cannot be linked to anything else, as a
    /// NIBRS victim or offender for one (usability item 6). False for a caller without name.read, who links no name.
    /// </summary>
    public bool NameNotInIndex { get; init; }
}
