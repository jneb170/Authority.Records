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
    Guid Version,
    // What needs a person's attention, the most urgent first (WarrantAttention codes), and the next validation's due date.
    IReadOnlyList<string> Attention,
    DateOnly? ValidationDueOn,
    WarrantHistoryDto History) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Warrant, Id);
}

/// <summary>The codes of <see cref="WarrantDto.Attention"/> and the list's attention filter.</summary>
public static class WarrantAttention
{
    public const string FoundNoLongerValid = "found-no-longer-valid";
    public const string NotConfirmed = "not-confirmed";
    public const string ServedAfterRecall = "served-after-recall";
    public const string ServiceNeedsReview = "service-needs-review";
    public const string SubjectDeceased = "subject-deceased";
    public const string Located = "located";
    public const string StateClearPending = "state-clear-pending";
    public const string PastStatedExpiry = "past-stated-expiry";
    public const string ValidationOverdue = "validation-overdue";
    public const string CheckPending = "check-pending";
    public const string AskUnseal = "ask-unseal";
}

/// <summary>A warrant's history, each kind in date order; withdrawn entries kept with their withdrawal.</summary>
public sealed record WarrantHistoryDto(
    IReadOnlyList<WarrantConfirmationDto> Confirmations,
    IReadOnlyList<WarrantAttemptDto> Attempts,
    IReadOnlyList<WarrantLocateDto> Locates,
    IReadOnlyList<WarrantServiceDto> Services,
    IReadOnlyList<WarrantStatusEntryDto> StatusEntries,
    IReadOnlyList<WarrantCheckDto> Checks,
    IReadOnlyList<WarrantValidationDto> Validations,
    IReadOnlyList<WarrantStateFileEntryDto> StateFileEntries,
    IReadOnlyList<WarrantRelinkDto> Relinks);

public sealed record WarrantWithdrawalDto(Guid ByUserId, DateTime AtUtc, string Reason);

public sealed record WarrantConfirmationDto(Guid Id, DateTime ConfirmedAtUtc, WarrantConfirmedWith With, string? WithWhom,
    WarrantConfirmationOutcome Outcome, string? Note, Guid RecordedByUserId, DateTime RecordedAtUtc, WarrantWithdrawalDto? Withdrawal);

public sealed record WarrantAttemptDto(Guid Id, DateTime AttemptedAtUtc, Guid ResultId, string? ResultLabel, Guid? ByUserId, string? ByText,
    string? AddressTried, Guid? LocationId, string? Note, Guid RecordedByUserId, DateTime RecordedAtUtc, WarrantWithdrawalDto? Withdrawal);

public sealed record WarrantLocateDto(Guid Id, string HoldingAgency, DateOnly HeldSince, string? HoldingReference, string? Pickup,
    Guid RecordedByUserId, DateTime RecordedAtUtc, WarrantWithdrawalDto? Withdrawal);

/// <summary>A service; the arrest is null for a caller who cannot read arrests (D14).</summary>
public sealed record WarrantServiceDto(Guid Id, WarrantServiceMethod Method, DateTime ServedAtUtc, WarrantLinkedRecordDto? Arrest,
    Guid? ByUserId, string? ByText, string? Place, Guid? ConfirmationId, string? Note, Guid RecordedByUserId, DateTime RecordedAtUtc,
    WarrantWithdrawalDto? Withdrawal);

/// <summary>A closing entry; the superseding warrant is null when the caller cannot see it.</summary>
public sealed record WarrantStatusEntryDto(Guid Id, WarrantStatusKind Kind, DateOnly EffectiveOn, DateOnly LearnedOn, WarrantSource LearnedFrom,
    WarrantCancelReason? CancelReason, WarrantLinkedRecordDto? SupersededBy, string? Note, bool IsLateRecall, Guid RecordedByUserId,
    DateTime RecordedAtUtc, WarrantWithdrawalDto? Withdrawal);

public sealed record WarrantCheckDto(Guid Id, Guid CheckedByUserId, DateTime CheckedAtUtc, string? Note, DateTime? SupersededAtUtc);

public sealed record WarrantValidationDto(Guid Id, DateOnly ValidatedOn, WarrantValidationContact ContactKind, string? Contact,
    WarrantValidationOutcome Outcome, string? Note, Guid RecordedByUserId, DateTime RecordedAtUtc, WarrantWithdrawalDto? Withdrawal);

/// <summary>
/// A change of the wanted person (D27): by a relink, with its reason, or on the warrant's form. The two names only for a
/// reader of names (null otherwise, never shown as none).
/// </summary>
public sealed record WarrantRelinkDto(Guid Id, Guid? FromNameId, Guid? ToNameId, string Reason, Guid RecordedByUserId, DateTime RecordedAtUtc);

public sealed record WarrantStateFileEntryDto(Guid Id, WarrantStateFileEntryKind Kind, DateOnly On, Guid? ByUserId, string? ByText,
    string? Number, string? Note, Guid RecordedByUserId, DateTime RecordedAtUtc, WarrantWithdrawalDto? Withdrawal);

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
    bool IsSealed,
    IReadOnlyList<string> Attention,
    DateOnly? ValidationDueOn) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Warrant, Id);
}

/// <summary>
/// A warrant on a person's name record (D29): cautions first. A restricted item (<see cref="Restricted"/>) carries no id,
/// number, type, court, charge or date: only that at least one warrant is on file that the reader is not shown here, a
/// sealed one (D21, under the <c>RestrictedNotice</c> setting) or one on a name hidden from the reader by D15 that matches
/// this person (roadmap 1.3, decision 6c). The name section sends one at most, however many warrants stand behind it, so
/// no count of them is in the answer, and it does not say which kind stands behind it.
/// </summary>
/// <param name="IsSealed">
/// The warrant is sealed (D21). Only a holder of <c>warrant.confidential</c> ever reads a sealed warrant's facts, so it is
/// true only for them; a restricted item carries no fact of a warrant, this one included, and says false.
/// </param>
public sealed record WarrantOnNameDto(
    Guid? Id,
    long? RecordNumber,
    bool Restricted,
    bool IsSealed,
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
    /// One of the warrants a restricted item stands for, for the audit trail only: its id is never sent to the
    /// reader. The answer that holds the item (<see cref="WarrantsOnName"/>) names every one of them on the access row (the
    /// law's floor: access to restricted records is audited). Not public, so it is never serialized.
    /// </summary>
    internal Guid AuditWarrantId { get; init; }

    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.Warrant, Id ?? AuditWarrantId);
}

/// <summary>
/// The name section's answer (D29): the warrants on the person the reader may read, after at most one restricted item
/// (D21; roadmap 1.3, decision 6c). Serialized as the list it is. The access row names every warrant the answer stands for,
/// each behind the restricted item by its id, which never reaches the reader; so the row's count is of warrants, not of items.
/// </summary>
internal sealed class WarrantsOnName(IList<WarrantOnNameDto> items, IReadOnlyList<Guid> restrictedWarrantIds)
    : System.Collections.ObjectModel.ReadOnlyCollection<WarrantOnNameDto>(items), IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        restrictedWarrantIds.Select(id => AuditSubject.ById(AuditSubjects.Warrant, id))
            .Concat(this.Where(w => !w.Restricted).Select(w => w.GetAuditSubject()));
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
