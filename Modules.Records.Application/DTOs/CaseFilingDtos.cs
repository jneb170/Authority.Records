namespace Modules.Records.Application.DTOs;

/// <summary>
/// The filing section of a case page: every filing on the case, what each prosecutor has not yet
/// received, and what the forms offer (defendants, arrests and their charges, offices, the checklist).
/// </summary>
/// <param name="CanStartFiling">The case is assigned and open, so a filing can be started or sent.</param>
/// <param name="ChecklistBlocks">The agency's checklist mode is "Block": every item must be answered before filing.</param>
/// <param name="InCustodyDays">The agency's in-custody filing deadline in days; 0 when not set.</param>
/// <param name="DisclosableCount">Narratives and activity-log entries on the case, all of which go with a filing.</param>
/// <param name="Defendants">The people a filing can name; null for a reader who cannot read names.</param>
/// <param name="Arrests">The arrests linked to the incident; null for a reader who cannot read arrests.</param>
public sealed record CaseFilingsDto(
    Guid CaseId,
    bool CanStartFiling,
    bool ChecklistBlocks,
    int InCustodyDays,
    int DisclosableCount,
    IReadOnlyList<CaseFilingDto> Filings,
    IReadOnlyList<FilingDefendantOptionDto>? Defendants,
    IReadOnlyList<FilingArrestOptionDto>? Arrests,
    IReadOnlyList<FilingOptionDto> Offices,
    IReadOnlyList<FilingOptionDto> ChecklistItems);

/// <summary>A value offered by a filing form: a picklist item, or a code with its label.</summary>
public sealed record FilingOptionDto(Guid Id, string Code, string Label);

/// <summary>A person who can be named as the defendant: on the report, or the subject of a linked arrest.</summary>
/// <param name="Roles">How they appear on the report, e.g. "Suspect 1, Arrestee 1".</param>
public sealed record FilingDefendantOptionDto(Guid NameId, string Name, string? DateOfBirth, string Roles, bool IsLikelyDefendant);

/// <summary>An arrest linked to the incident, with its charges to start a filing from.</summary>
/// <param name="Name">The arrestee from the name index; null when the arrest names no one, or for a reader who cannot
/// read names (the id is kept, as a filing's defendant id is).</param>
public sealed record FilingArrestOptionDto(
    Guid ArrestId,
    long RecordNumber,
    string ArrestNum,
    DateTime ArrestedAtUtc,
    Guid? NameId,
    string? Name,
    IReadOnlyList<FilingChargeOptionDto> Charges);

/// <summary>A catalog charge, as a filing form shows it.</summary>
/// <param name="Counts">How many counts the arrest has of it, over every line it stands on: what a filing of it should start from.</param>
public sealed record FilingChargeOptionDto(Guid ChargeId, string OffenseName, string? Statute, string? Level, string? DpsOffenseCode, int Counts = 1);

/// <summary>One filing on a case.</summary>
/// <param name="DaysInCustody">For a draft with the defendant in custody and an arrest: whole days since the arrest.</param>
/// <param name="IsInCustodyOverdue">Those days are past the agency's in-custody filing deadline.</param>
/// <param name="RefiledByNumber">A later filing refiles this returned one.</param>
/// <param name="Undisclosed">For a filing the prosecutor has: what they have not received in its present form.</param>
/// <param name="NamesHiddenArrest">
/// The filing names an arrest the reader cannot read (roadmap 1.3): <see cref="ArrestId"/> and the arrest's details are
/// left out, and the reader cannot change, discard, refile, file or disclose it.
/// </param>
public sealed record CaseFilingDto(
    Guid Id,
    int Number,
    string Status,
    string StatusLabel,
    Guid DefendantNameId,
    string? DefendantName,
    Guid? ArrestId,
    string? ArrestNum,
    DateTime? ArrestedAtUtc,
    Guid ProsecutorOfficeId,
    string ProsecutorOffice,
    string CustodyStatus,
    string CustodyLabel,
    int? DaysInCustody,
    bool? IsInCustodyOverdue,
    int? RefilesNumber,
    int? RefiledByNumber,
    DateTime DraftedAtUtc,
    string? DraftedByName,
    DateTime? FiledAtUtc,
    string? FiledByName,
    string? MethodLabel,
    string? ProsecutorCaseNumber,
    DateTime? DecidedAtUtc,
    string? DecidedByName,
    string? DeclineReason,
    string? DeclineReasonLabel,
    string? DecisionNote,
    IReadOnlyList<CaseFilingChargeDto> Charges,
    IReadOnlyList<CaseFilingChargeDto> AcceptedCharges,
    IReadOnlyList<CaseFilingChecklistDto> Checklist,
    IReadOnlyList<CaseFilingDisclosureDto> Disclosures,
    IReadOnlyList<UndisclosedItemDto> Undisclosed,
    bool NamesHiddenArrest = false)
{
    public bool IsDraft => Status == Domain.Common.CaseFilings.Draft;
    public bool IsAwaitingDecision => Status == Domain.Common.CaseFilings.Filed;
    public bool TakesDisclosures => Status is Domain.Common.CaseFilings.Filed or Domain.Common.CaseFilings.Accepted;
    public bool CanRefile => Status == Domain.Common.CaseFilings.Returned && RefiledByNumber is null;
    public int UnansweredChecklistCount => Checklist.Count(c => c.Answer == Domain.Common.CaseFilings.ChecklistMissing);
}

public sealed record CaseFilingChargeDto(int Sequence, Guid ChargeId, string OffenseName, string? Statute, string? Level, string? DpsOffenseCode, int Counts);

public sealed record CaseFilingChecklistDto(string ItemCode, string Label, string Answer, string AnswerLabel, string? Note);

public sealed record CaseFilingDisclosureDto(int Number, DateTime DisclosedAtUtc, string? CertifiedByName, int ItemCount, bool IsSupplemental);

/// <param name="ItemType">"Narrative" or "Activity".</param>
/// <param name="LastDisclosureNumber">When it changed since it was sent: the disclosure it went in.</param>
public sealed record UndisclosedItemDto(string ItemType, Guid ItemId, string Label, DateTime AtUtc, int? LastDisclosureNumber)
{
    public bool IsChanged => LastDisclosureNumber is not null;
}
