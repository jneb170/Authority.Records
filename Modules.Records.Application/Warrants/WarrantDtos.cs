using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Warrants;

namespace Modules.Records.Application.Warrants;

/// <summary>
/// A warrant as this agency's file holds it (roadmap 1.16). <see cref="StatusSentence"/> says what the reader must know
/// first, ending "per this agency's records: confirm before acting". Names come from the shared index and are withheld
/// (null) for a caller who cannot read names; linked records are null for a caller who cannot read their type (D14).
/// </summary>
public sealed record WarrantDto(
    Guid Id,
    long RecordNumber,
    WarrantStatus Status,
    string StatusSentence,
    Guid TypeId,
    string? TypeLabel,
    string WarrantNumber,
    string? CourtCaseNumber,
    string IssuingCourtName,
    string? IssuingCourtOri,
    string? IssuingState,
    string? JudgeName,
    DateOnly IssuedOn,
    DateOnly ReceivedOn,
    DateOnly? ExpiresOn,
    bool PastStatedExpiry,
    WarrantSubjectDto Subject,
    WarrantLevel Level,
    IReadOnlyList<WarrantChargeDto> Charges,
    WarrantBondDto Bond,
    IReadOnlyList<WarrantCautionDto> Cautions,
    string? CautionNote,
    ExtraditionLimit Extradition,
    string ExtraditionCode,
    string ExtraditionDescription,
    string? ExtraditionLimits,
    WarrantStateFileOwner StateFileOwner,
    string? OwnerAgencyName,
    string? OwnerAgencyOri,
    string? NotEnteredReason,
    string? PaperLocation,
    string? Notes,
    WarrantLinkedRecordDto? LinkedIncident,
    WarrantLinkedRecordDto? LinkedCitation,
    WarrantLinkedRecordDto? LinkedCase,
    bool IsSealed,
    string? SealedReason,
    // D9: the NCIC Wanted Person fields the subject's name record lacks now, for warrants this agency enters (D32).
    IReadOnlyList<string> PackCheckMissing,
    IReadOnlyList<WarrantAdvisoryDto> Advisories,
    bool IsLocked,
    Guid? LockedByUserId,
    DateTime? CreatedAtUtc,
    Guid Version) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Warrant, Id);
}

/// <summary>The wanted person: the name record (withheld without <c>name.read</c>) and what the warrant itself says.</summary>
public sealed record WarrantSubjectDto(
    Guid NameId,
    long? NameRecordNumber,
    string? DisplayName,
    DateTime? DateOfBirth,
    string NameAsOnWarrant,
    DateOnly? DateOfBirthOnWarrant,
    bool Deceased);

/// <summary>A charge line: the agency's charge (with its statute and level) or the offense as written.</summary>
public sealed record WarrantChargeDto(
    Guid Id,
    int Sequence,
    Guid? ChargeId,
    string? ChargeLabel,
    string? Statute,
    string? OffenseLevel,
    string? OffenseText,
    int Counts,
    string? NcicOffenseCode,
    string? OriginalCaseNumber);

public sealed record WarrantBondDto(WarrantBondKind Kind, decimal? Amount, Guid? BondTypeId, string? BondTypeLabel, string? Note);

/// <summary>A caution: the agency's item, and its NCIC CMC code when it is one.</summary>
public sealed record WarrantCautionDto(Guid CautionId, string? Value, string? Label, bool IsNcicCode);

/// <summary>A record the warrant came from, as the caller may see it: its record number, or for a case its incident's.</summary>
public sealed record WarrantLinkedRecordDto(Guid Id, long? RecordNumber);

/// <summary>Something the reader should check; never a refusal.</summary>
public sealed record WarrantAdvisoryDto(string Code, string Message);

/// <summary>A row of the warrant list.</summary>
public sealed record WarrantListItemDto(
    Guid Id,
    long RecordNumber,
    string WarrantNumber,
    Guid TypeId,
    string? TypeLabel,
    WarrantStatus Status,
    Guid SubjectNameId,
    string? SubjectDisplayName,
    string SubjectNameAsOnWarrant,
    IReadOnlyList<string> Cautions,
    WarrantLevel Level,
    DateOnly IssuedOn,
    DateOnly ReceivedOn,
    bool PastStatedExpiry,
    bool IsSealed) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Warrant, Id);
}

/// <summary>
/// A warrant on a person's name record (D29): cautions first. A restricted item (<see cref="Restricted"/>, D21 under the
/// <c>RestrictedNotice</c> setting) carries no id, number, type, court, charge or date: only that it exists.
/// </summary>
public sealed record WarrantOnNameDto(
    Guid? Id,
    long? RecordNumber,
    bool Restricted,
    WarrantStatus Status,
    bool IsActive,
    string StatusSentence,
    string? TypeLabel,
    string? WarrantNumber,
    string? IssuingCourtName,
    DateOnly? IssuedOn,
    IReadOnlyList<WarrantCautionDto> Cautions,
    IReadOnlyList<string> Offenses,
    WarrantBondDto? Bond,
    string? ExtraditionDescription,
    WarrantLevel? Level) : IAuditSubject
{
    /// <summary>
    /// The warrant the item stands for, for the audit trail only: a restricted item's id is never sent to the reader,
    /// but the access is recorded against the sealed warrant (the law's floor: access to restricted records is audited).
    /// Not public, so it is never serialized.
    /// </summary>
    internal Guid AuditWarrantId { get; init; }

    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Warrant, Id ?? AuditWarrantId);
}

/// <summary>A name with active warrants the caller can see (D29), for the marker in a name list.</summary>
public sealed record ActiveWarrantMarkerDto(Guid NameId, int ActiveCount, bool Restricted) : IAuditSubject
{
    // The row names the name, not the warrants behind the marker: a list item names one record, and the name section,
    // which an officer opens to act, records the warrants it showed (sealed ones by id, D21).
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Name, NameId);
}

/// <summary>What a warrant form offers: the agency's lists (state-gated, D4), the extradition choices and the settings.</summary>
public sealed record WarrantOptionsDto(
    IReadOnlyList<WarrantOptionDto> Types,
    IReadOnlyList<WarrantOptionDto> Cautions,
    IReadOnlyList<WarrantOptionDto> BondTypes,
    IReadOnlyList<WarrantOptionDto> AttemptResults,
    IReadOnlyList<WarrantExtraditionOptionDto> Extradition,
    int FirstValidationDays,
    int ValidationMonths,
    string SealedWarrantNotice);

public sealed record WarrantOptionDto(Guid Id, string Value, string Label);

public sealed record WarrantExtraditionOptionDto(ExtraditionLimit Value, string Label, string FelonyCode, string MisdemeanorCode, bool NeedsLimits);
