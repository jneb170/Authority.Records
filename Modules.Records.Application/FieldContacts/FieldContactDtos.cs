using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.FieldContacts;

namespace Modules.Records.Application.FieldContacts;

/// <summary>
/// A contact as a form sends it (roadmap 1.17, D2 to D7): the whole of what the contact says, so a part left out is cleared.
/// The people and vehicles are records the user picked after searching for them, or descriptions; none is made here (D4, D5).
/// </summary>
public sealed record FieldContactEntry
{
    public FieldContactKind Kind { get; init; }

    /// <summary>
    /// An item of the agency's <c>FieldContactReason</c> list. A stop is not asked for one where the state asks for stop data, whose
    /// reason for the stop stands in for it (A7 a); elsewhere it may be saved without one and is submitted with one.
    /// </summary>
    public Guid? ReasonId { get; init; }

    /// <summary>When it was made: an instant with its offset. The contact keeps it in the agency's time zone.</summary>
    public DateTimeOffset ContactedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>
    /// A place of the location index (D6). In a change, null keeps a place the user may not see (their role does not read the
    /// location index); otherwise the place is required.
    /// </summary>
    public Guid? LocationId { get; init; }

    /// <summary>Where exactly, in a few words.</summary>
    public string? LocationDetail { get; init; }

    public string? LegalBasis { get; init; }
    public string? Narrative { get; init; }

    public IReadOnlyList<FieldContactPersonEntry> Persons { get; init; } = [];
    public IReadOnlyList<FieldContactVehicleEntry> Vehicles { get; init; } = [];
    public IReadOnlyList<FieldContactActionInput> Actions { get; init; } = [];

    /// <summary>
    /// The contact's officers (D3, A6). Null leaves them as they are; on a new contact its author is the reporting officer. A
    /// list replaces them, and naming another reporting officer is a reviewer's.
    /// </summary>
    public IReadOnlyList<OfficerChoice>? Officers { get; init; }

    /// <summary>Without what was typed or who was there, as the two lines' below: a log line that names one says nothing of it.</summary>
    public override string ToString() => $"{nameof(FieldContactEntry)} {{ Kind = {Kind} }}";
}

/// <summary>A person on a contact as a form sends them (D4): a name record, or a description of someone not identified.</summary>
public sealed record FieldContactPersonEntry
{
    /// <summary>
    /// In a change, the contact's line this person already has. A line kept keeps the copy of the person taken when they were
    /// put on the contact. A line whose name record the user may not see is kept with it when <see cref="NameId"/> is null.
    /// </summary>
    public Guid? LineId { get; init; }

    public FieldContactPersonRole Role { get; init; }
    public Guid? NameId { get; init; }
    public int? EstimatedAgeLow { get; init; }
    public int? EstimatedAgeHigh { get; init; }

    /// <summary>Description and clothing as seen at the time; required for someone not identified.</summary>
    public string? DescriptionAtTime { get; init; }

    /// <summary>The position, from 1, of the vehicle they were in among <see cref="FieldContactEntry.Vehicles"/>.</summary>
    public int? VehicleNumber { get; init; }

    public override string ToString() => $"{nameof(FieldContactPersonEntry)} {{ Role = {Role} }}";
}

/// <summary>A vehicle on a contact as a form sends it (D5): a vehicle record, or the plate seen or a description.</summary>
public sealed record FieldContactVehicleEntry
{
    /// <summary>In a change, the contact's line this vehicle already has, as <see cref="FieldContactPersonEntry.LineId"/>.</summary>
    public Guid? LineId { get; init; }

    public Guid? VehicleId { get; init; }
    public string? PlateNumber { get; init; }

    /// <summary>The plate's state (postal code).</summary>
    public string? PlateStateCode { get; init; }
    public string? Description { get; init; }

    /// <summary>
    /// In a change, the line came withheld (<see cref="FieldContactVehicleDto.VehicleWithheld"/>): a save that sends neither
    /// record nor plate keeps both, even if nothing hides them any more by then.
    /// </summary>
    public bool VehicleWithheld { get; init; }

    public override string ToString() => nameof(FieldContactVehicleEntry);
}

/// <summary>
/// What every change of a contact answers: where the contact stands now, and the version the next change sends back.
/// </summary>
/// <param name="AwaitsReview">Submitted, not reviewed, and of the kinds the agency sends to its reviewers (D11).</param>
/// <param name="Version">The contact's content version (1.25 PR 5).</param>
public sealed record FieldContactSavedDto(
    Guid Id, long RecordNumber, FieldContactStatus Status, bool IsReviewed, bool AwaitsReview, Guid Version);

/// <summary>The contact's edit lock as it stands.</summary>
public sealed record FieldContactLockDto(bool IsLocked, Guid? LockedByUserId);

/// <summary>What a field contact form offers the agency (D24).</summary>
/// <param name="Kinds">The fixed kinds (D2), each with whether the agency asks for its legal basis and reviews it.</param>
/// <param name="PersonRoles">The fixed roles (D4) under the agency's labels.</param>
/// <param name="SearchPurposeRequired">The agency asks why a search of the contacts is made (D21), which one without a purpose is refused for.</param>
public sealed record FieldContactOptionsDto(
    IReadOnlyList<FieldContactKindOptionDto> Kinds,
    IReadOnlyList<FieldContactOptionDto> Reasons,
    IReadOnlyList<FieldContactRoleOptionDto> PersonRoles,
    IReadOnlyList<FieldContactActionOptionDto> Actions,
    StopDataOptionsDto? StopData,
    bool SearchPurposeRequired);

/// <param name="GoesToReview">Every submitted contact of the kind waits for a reviewer.</param>
/// <param name="GoesToReviewWhenNotable">Of the motor vehicle stops, those whose stop data has a search, force or an arrest do (A7 c).</param>
public sealed record FieldContactKindOptionDto(FieldContactKind Value, bool NeedsLegalBasis, bool GoesToReview, bool GoesToReviewWhenNotable);

/// <summary>
/// What the state asks about a motor vehicle stop, in its words (A2, A3); null in <see cref="FieldContactOptionsDto"/> where the
/// agency's state asks nothing, and a form then has no stop data.
/// </summary>
/// <param name="Authority">The law that asks for it, as cited on screen.</param>
/// <param name="ResultHelp">What to record for a stop the results have no row for.</param>
public sealed record StopDataOptionsDto(
    string? Authority,
    IReadOnlyList<StopDataCode> PlaceKinds,
    IReadOnlyList<StopDataCode> RacesOrEthnicities,
    IReadOnlyList<StopDataCode> RaceOrEthnicitySources,
    IReadOnlyList<StopDataCode> Genders,
    IReadOnlyList<StopDataCode> Reasons,
    IReadOnlyList<StopSearchReason> SearchReasons,
    IReadOnlyList<StopDataCode> ContrabandKinds,
    IReadOnlyList<StopResult> Results,
    IReadOnlyList<StopDataCode> ArrestBases,
    IReadOnlyList<StopDataCode> Injuries,
    string ResultHelp)
{
    internal static StopDataOptionsDto? For(StateProfile state) => state.StopDataCodes is not { } codes ? null : new(
        state.MotorVehicleStopDataAuthority, codes.PlaceKinds, codes.RacesOrEthnicities, codes.RaceOrEthnicitySources, codes.Genders,
        codes.Reasons, codes.SearchReasons, codes.ContrabandKinds, codes.Results, codes.ArrestBases, codes.Injuries, codes.ResultHelp);
}

/// <summary>A stop's data as the contact's own view shows it, and as a form sends it back.</summary>
/// <param name="Answers">The codes and texts as recorded.</param>
/// <param name="OffenseCharge">The catalog charge of <see cref="FieldContactStopData.OffenseChargeId"/>, in words.</param>
/// <param name="TextWithheld">As <see cref="FieldContactDto.TextWithheld"/>, for what was found and the offense as typed.</param>
public sealed record FieldContactStopDataDto(FieldContactStopData Answers, string? OffenseCharge, bool TextWithheld)
{
    public override string ToString() => nameof(FieldContactStopDataDto);
}

/// <summary>What "Record stop data" on a citation or an arrest answers: where the stop stands, and what keeps it a draft.</summary>
/// <param name="Missing">What the stop still needs before it is submitted, a sentence each; empty when it was submitted.</param>
public sealed record StopContactSavedDto(FieldContactSavedDto Contact, IReadOnlyList<string> Missing);

/// <summary>
/// A stop as recorded from the citation or arrest it led to (A5): its stop data, and what that record does not say. The driver, the
/// vehicle, the place and the time come from the record.
/// </summary>
public sealed record StopContactEntry
{
    public FieldContactStopData StopData { get; init; } = new();

    /// <summary>When the vehicle was stopped, if not at the record's own time; required when the record's time of day is unknown.</summary>
    public DateTimeOffset? ContactedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>Where the vehicle was stopped, if not at the record's own place; required when the record has none.</summary>
    public Guid? LocationId { get; init; }
    public string? LocationDetail { get; init; }

    /// <summary>The vehicle, if not the one on the citation; an arrest has none, so a stop recorded from one gives it.</summary>
    public FieldContactVehicleEntry? Vehicle { get; init; }

    /// <summary>Why the vehicle was stopped, where no citation says so, and what justified a search on probable cause or force (A7 b).</summary>
    public string? LegalBasis { get; init; }
    public string? Narrative { get; init; }

    public override string ToString() => nameof(StopContactEntry);
}

public sealed record FieldContactOptionDto(Guid Id, string Value, string Label);

public sealed record FieldContactRoleOptionDto(FieldContactPersonRole Value, string Label);

/// <param name="NeedsBasis">A frisk or a search: it needs its own basis before the contact is submitted (D7).</param>
public sealed record FieldContactActionOptionDto(Guid Id, string Value, string Label, bool NeedsBasis);

/// <summary>
/// One contact as its reader sees it (roadmap 1.17, D17, D18): everyone and everything on it, and what a form sends back to
/// change it (<see cref="FieldContactEntry"/>). A record of another index the reader is not shown is said to be there and
/// hidden, with no id: sent back empty, it is kept.
/// </summary>
public sealed record FieldContactDto
{
    public required Guid Id { get; init; }
    public required long RecordNumber { get; init; }
    public required FieldContactKind Kind { get; init; }
    public required FieldContactStatus Status { get; init; }
    public required bool IsReviewed { get; init; }

    /// <summary>As <see cref="FieldContactSavedDto.AwaitsReview"/>.</summary>
    public required bool AwaitsReview { get; init; }

    public Guid? ReasonId { get; init; }
    public string? Reason { get; init; }

    /// <summary>In the time zone the contact was entered in.</summary>
    public required DateTimeOffset ContactedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public required string TimeZoneId { get; init; }

    public Guid? LocationId { get; init; }

    /// <summary>The place is on the contact, and the reader may not see its record.</summary>
    public bool LocationHidden { get; init; }
    public string? Place { get; init; }
    public string? LocationDetail { get; init; }

    public string? LegalBasis { get; init; }
    public string? Narrative { get; init; }

    /// <summary>
    /// The place's detail, the legal basis or the narrative names a victim with a pseudonym on a linked incident, or on a linked arrest's or
    /// citation's, and is shown with their details replaced (roadmap 1.27). Sent back as shown it is kept as recorded; a change of it is refused.
    /// </summary>
    public bool TextWithheld { get; init; }

    /// <summary>The stop data of a motor vehicle stop; null where none is recorded, and where the agency's state asks for none.</summary>
    public FieldContactStopDataDto? StopData { get; init; }

    /// <summary>What a draft still needs before it is submitted, a sentence each, as far as the reader is shown its links.</summary>
    public required IReadOnlyList<string> Missing { get; init; }

    public required IReadOnlyList<FieldContactPersonDto> Persons { get; init; }
    public required IReadOnlyList<FieldContactVehicleDto> Vehicles { get; init; }
    public required IReadOnlyList<FieldContactActionDto> Actions { get; init; }

    /// <summary>The reporting officer, then the others present (A6).</summary>
    public required IReadOnlyList<OfficerOfRecordDto> Officers { get; init; }

    /// <summary>The incidents, arrests and citations it is tied to that the reader can see (D8); a tie to any other is not mentioned.</summary>
    public required IReadOnlyList<FieldContactLinkDto> Links { get; init; }

    public DateTime? SubmittedAtUtc { get; init; }
    public string? SubmittedBy { get; init; }
    public DateTime? ReviewedAtUtc { get; init; }
    public string? ReviewedBy { get; init; }

    /// <summary>Why a reviewer returned it, while it is a draft again (D11).</summary>
    public string? ReturnReason { get; init; }

    public Guid? OwningUnitId { get; init; }
    public required DateTime CreatedAtUtc { get; init; }
    public string? CreatedBy { get; init; }

    /// <summary>Deleted as entered in error (D10): only those who may see deleted contacts read one.</summary>
    public bool IsDeleted { get; init; }
    public DateTime? DeletedAtUtc { get; init; }
    public string? DeletedBy { get; init; }
    public string? DeleteReason { get; init; }

    public bool IsLocked { get; init; }
    public Guid? LockedByUserId { get; init; }

    /// <summary>The contact's content version: a change sends it back (1.25 PR 5).</summary>
    public required Guid Version { get; init; }

    /// <summary>What the reader may do with the contact as it stands.</summary>
    public required FieldContactStepsDto Steps { get; init; }

    /// <summary>How long the contact is kept and its holds (D19), for a reader who answers for that (<c>fieldcontact.manage</c>); null for others.</summary>
    public FieldContactRetentionDto? Retention { get; init; }

    /// <summary>Without who or what is on it, as <see cref="FieldContactEntry.ToString"/>.</summary>
    public override string ToString() => $"{nameof(FieldContactDto)} {{ RecordNumber = {RecordNumber} }}";

    /// <summary>The areas the contact is in, a row for each of the agency's layers in use, by the boundaries of its day (roadmap 1.12, D19); empty where <see cref="LocationHidden"/> is for want of location.read.</summary>
    public IReadOnlyList<Geofile.ReportAreaDto> Areas { get; init; } = [];
}

/// <summary>A person on a contact as its own view shows them; no other answer names more than one (D9).</summary>
public sealed record FieldContactPersonDto
{
    /// <summary>The line, which a change sends back as <see cref="FieldContactPersonEntry.LineId"/>.</summary>
    public required Guid LineId { get; init; }
    public required FieldContactPersonRole Role { get; init; }

    /// <summary>The name record, when the reader is shown it.</summary>
    public Guid? NameId { get; init; }

    /// <summary>The person is linked to a name record the reader may not see.</summary>
    public bool NameHidden { get; init; }

    /// <summary>The copy of the person taken when they were put on the contact; null for someone not identified.</summary>
    public ReportPersonSnapshotDto? Snapshot { get; init; }

    /// <summary>Their age on the day of the contact, by the copy's date of birth.</summary>
    public int? Age { get; init; }
    public int? EstimatedAgeLow { get; init; }
    public int? EstimatedAgeHigh { get; init; }
    public string? DescriptionAtTime { get; init; }

    /// <summary>As <see cref="FieldContactDto.TextWithheld"/>, for the description.</summary>
    public bool DescriptionWithheld { get; init; }

    /// <summary>The position, from 1, of the vehicle they were in among <see cref="FieldContactDto.Vehicles"/>.</summary>
    public int? VehicleNumber { get; init; }

    /// <summary>
    /// The person is a victim with a pseudonym in force on an incident the contact, or an arrest or a citation it is linked to, is on (roadmap 1.27): the pseudonym,
    /// beside the true name for a reader who may see it, or in its place (<see cref="NameWithheld"/>).
    /// </summary>
    public string? Pseudonym { get; init; }

    /// <summary>The person is shown only by <see cref="Pseudonym"/>. While anyone is, a change links nobody to another name record.</summary>
    public bool NameWithheld { get; init; }

    public override string ToString() => $"{nameof(FieldContactPersonDto)} {{ Role = {Role} }}";
}

/// <summary>A vehicle on a contact as its own view shows it.</summary>
public sealed record FieldContactVehicleDto
{
    /// <summary>The line, which a change sends back as <see cref="FieldContactVehicleEntry.LineId"/>.</summary>
    public required Guid LineId { get; init; }

    /// <summary>The vehicle record, when the reader is shown it.</summary>
    public Guid? VehicleId { get; init; }

    /// <summary>The vehicle is linked to a vehicle record the reader may not see.</summary>
    public bool VehicleHidden { get; init; }

    /// <summary>
    /// The vehicle leads back to a victim shown here by a pseudonym (the owner's ruling of 23 December 2026), so its record, plate,
    /// VIN and owner-applied number are left out. While any is, a change links no other vehicle record, and this line is sent
    /// back without them to keep them.
    /// </summary>
    public bool VehicleWithheld { get; init; }

    /// <summary>The plate seen, and its state (postal code).</summary>
    public string? PlateNumber { get; init; }
    public string? PlateStateCode { get; init; }
    public string? Description { get; init; }

    /// <summary>As <see cref="FieldContactDto.TextWithheld"/>, for the description.</summary>
    public bool DescriptionWithheld { get; init; }

    /// <summary>The copy of the vehicle's record taken then; null for one with no record, and for a reader without the vehicle index.</summary>
    public FieldContactVehicleCopyDto? Snapshot { get; init; }

    public override string ToString() => nameof(FieldContactVehicleDto);
}

/// <summary>What the contact keeps of a vehicle's record, with the agency's labels.</summary>
public sealed record FieldContactVehicleCopyDto(
    string? Vin, int? ModelYear, string? Make, string? Model, string? Style, string? PrimaryColor, string? SecondaryColor, string? VehicleType,
    string? OwnerAppliedNumber, string? Features, long? SourceRecordNumber, DateTime CopiedAtUtc);

/// <summary>An action taken (D7), with its own basis.</summary>
/// <param name="BasisWithheld">As <see cref="FieldContactDto.TextWithheld"/>, for the basis.</param>
public sealed record FieldContactActionDto(Guid ActionId, string Value, string Label, string? Basis, bool BasisWithheld);

/// <summary>A tie to a record the reader can see (D8).</summary>
/// <param name="RecordType"><c>Incident</c>, <c>Arrest</c> or <c>Citation</c>.</param>
/// <param name="RecordNumber">Null for a deleted record the reader may not see, whose tie is there only to be taken away.</param>
/// <param name="Number">The record's own number, as printed on it.</param>
/// <param name="HeldByPseudonym">A victim on the incident has a pseudonym and the reader may not see the true name, or the link to the arrest or citation is why something on the contact is withheld from them, so it is not theirs to take away.</param>
public sealed record FieldContactLinkDto(
    string RecordType, Guid RecordId, long? RecordNumber, string? Number, bool IsDeleted, DateTime LinkedAtUtc, bool HeldByPseudonym);

/// <summary>
/// What the caller may do with a contact as it stands (<c>FieldContactAuthority</c>). A step can still be refused for what it
/// sends, for a part missing, or while someone else has the contact open.
/// </summary>
public sealed record FieldContactStepsDto
{
    public FieldContactStepDto Change { get; init; } = FieldContactStepDto.No;
    public bool NameReportingOfficer { get; init; }
    public bool Submit { get; init; }
    public bool Review { get; init; }
    public bool Return { get; init; }

    /// <summary>To tie the contact to an incident, or take that tie away.</summary>
    public FieldContactStepDto LinkIncident { get; init; } = FieldContactStepDto.No;
    public FieldContactStepDto LinkCitationOrArrest { get; init; } = FieldContactStepDto.No;
    public bool Delete { get; init; }
    public bool Restore { get; init; }
}

/// <summary>
/// How long a contact is kept (D19), for a reader who answers for it (<c>fieldcontact.manage</c>).
/// </summary>
public sealed record FieldContactRetentionDto
{
    /// <summary>The last day of its retention period, on the agency's calendar, by the agency's settings as they are now.</summary>
    public required DateOnly PeriodEndsOn { get; init; }

    /// <summary>That day is past.</summary>
    public required bool PeriodIsPast { get; init; }

    /// <summary>Its period is past and nothing keeps it: it is on no list and in no search, and only the retention queue opens it.</summary>
    public required bool IsExpired { get; init; }

    /// <summary>
    /// Its period is past and no hold is in force, and something else keeps it: a report it is tied to, which may be closed to the reader and
    /// is then not named, or a court order. Its date and the period say as much without this.
    /// </summary>
    public bool KeptOtherwise { get; init; }

    /// <summary>Its holds, the newest first, released ones included.</summary>
    public IReadOnlyList<FieldContactHoldDto> Holds { get; init; } = [];
}

/// <summary>A hold on a contact (D19).</summary>
/// <param name="ReviewOn">The last day it holds, on the agency's calendar.</param>
/// <param name="IsInForce">It keeps the contact now: neither released nor past its review date.</param>
/// <param name="Reason">Why, as typed, but for what a victim's pseudonym hides from the reader.</param>
public sealed record FieldContactHoldDto(
    Guid Id, DateOnly ReviewOn, bool IsInForce, string Reason, DateTime PlacedAtUtc, string? PlacedBy,
    DateTime? ReleasedAtUtc, string? ReleasedBy, string? ReleaseReason)
{
    public override string ToString() => $"{nameof(FieldContactHoldDto)} {{ Id = {Id}, ReviewOn = {ReviewOn:O} }}";
}

/// <summary>A contact in the retention queue: its row, when its period ended or ends, and the hold that decides how long it is kept.</summary>
/// <param name="Hold">
/// Of the holds nobody released, the one that lasts longest; null when it has none. One whose review date is past holds nothing any more.
/// </param>
/// <param name="DisposalId">The disposal that proposes it and that nobody has decided on yet; null when none does.</param>
public sealed record FieldContactRetentionRowDto(
    FieldContactListItemDto Contact, DateOnly PeriodEndsOn, FieldContactHoldDto? Hold, Guid? DisposalId = null);

/// <summary>A page of the retention queue (D17).</summary>
/// <param name="RestrictedCount">
/// Expired contacts that are restricted from the reader, for a colleague who can open them to decide on; only their number is told.
/// </param>
public sealed record FieldContactRetentionQueueDto(PagedResult<FieldContactRetentionRowDto> Contacts, int RestrictedCount) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Contacts.Items.Select(c => c.Contact.GetAuditSubject());
}

/// <summary>What a hold placed or released left behind.</summary>
/// <param name="IsExpired">Nothing keeps the contact now that its period is past, so only the retention queue opens it.</param>
public sealed record FieldContactHoldSavedDto(Guid FieldContactId, Guid HoldId, bool IsExpired);

/// <summary>A disposal of expired contacts (D20): one to decide on, or one that was carried out.</summary>
public sealed record FieldContactDisposalDto : IAuditSubject
{
    public required Guid Id { get; init; }

    /// <summary>One of <see cref="FieldContactDisposalStatuses"/>.</summary>
    public required string Status { get; init; }

    /// <summary>The item of the retention schedule it names.</summary>
    public required string ScheduleItem { get; init; }

    /// <summary>
    /// Why, as typed but for a protected victim's name. Null for a reader who may not be told: of an open one, whoever does not see every contact
    /// it names; of one carried out, whoever neither proposed nor confirmed it. See <see cref="ReasonWithheld"/>.
    /// </summary>
    public string? Reason { get; init; }

    public bool ReasonWithheld { get; init; }

    public required DateTime ProposedAtUtc { get; init; }
    public string? ProposedBy { get; init; }
    public DateTime? ConfirmedAtUtc { get; init; }
    public string? ConfirmedBy { get; init; }

    /// <summary>How many contacts it names.</summary>
    public required int ContactCount { get; init; }

    /// <summary>
    /// The contacts by number: of an open disposal, those on the reader's own retention queue now, with the id that opens each; of one carried
    /// out, all of them, with no id, since there is nothing to open.
    /// </summary>
    public required IReadOnlyList<FieldContactDisposalItemDto> Contacts { get; init; }

    /// <summary>
    /// Of an open disposal, how many of its contacts are not on the reader's queue now: restricted from them, or kept by something since. Which,
    /// and why, is not said. None of it can be confirmed by them while there is one.
    /// </summary>
    public int NotOnQueueCount { get; init; }

    /// <summary>The reader proposed it, and somebody else has to confirm it.</summary>
    public bool NeedsAnotherUser { get; init; }

    /// <summary>The reader may confirm it as it stands. It is asked again as they do.</summary>
    public bool CanConfirm { get; init; }

    /// <summary>What a confirmation sends back, so that nobody confirms what they did not read.</summary>
    public required Guid Version { get; init; }

    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.FieldContactDisposal, Id);

    public override string ToString() => $"{nameof(FieldContactDisposalDto)} {{ Id = {Id}, Status = {Status} }}";
}

/// <param name="Id">The contact's id, for one that can still be opened from the retention queue.</param>
public sealed record FieldContactDisposalItemDto(Guid? Id, long RecordNumber);

/// <summary>What proposing, confirming or withdrawing a disposal left behind.</summary>
/// <param name="Status">One of <see cref="FieldContactDisposalStatuses"/>.</param>
public sealed record FieldContactDisposalSavedDto(Guid Id, string Status, int ContactCount, Guid Version);

/// <param name="NeedsReason">The request has to say why.</param>
public sealed record FieldContactStepDto(bool Allowed, bool NeedsReason)
{
    public static readonly FieldContactStepDto No = new(false, false);
}

/// <summary>
/// A contact in a list, in the review queue, in a search, or on a report, name, vehicle or location it is tied to: what it was,
/// and one person (D9): the one searched for or whose contacts they are, otherwise the first on it. It never says that there are
/// others.
/// </summary>
public sealed record FieldContactListItemDto : IAuditSubject
{
    public required Guid Id { get; init; }
    public required long RecordNumber { get; init; }
    public required FieldContactKind Kind { get; init; }
    public Guid? ReasonId { get; init; }

    /// <summary>The contact's reason, or, for a stop with stop data, the reason for the stop.</summary>
    public string? Reason { get; init; }

    /// <summary>The code of the reason for the stop, where <see cref="Reason"/> is that one.</summary>
    public string? StopReason { get; init; }
    public required FieldContactStatus Status { get; init; }
    public required bool IsReviewed { get; init; }
    public required bool AwaitsReview { get; init; }
    public required DateTimeOffset ContactedAt { get; init; }

    /// <summary>The place, for a reader of the location index.</summary>
    public string? Place { get; init; }

    /// <summary>The person the list is about, or the first on it; null when only a vehicle is.</summary>
    public FieldContactRowPersonDto? Person { get; init; }

    /// <summary>The reporting officer.</summary>
    public string? Officer { get; init; }
    public DateTime? SubmittedAtUtc { get; init; }
    public bool IsDeleted { get; init; }
    public bool IsLocked { get; init; }
    public Guid? LockedByUserId { get; init; }

    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.FieldContact, Id);

    public override string ToString() => $"{nameof(FieldContactListItemDto)} {{ RecordNumber = {RecordNumber} }}";
}

/// <summary>A page of the contacts a name is on (D22), each row this person as that contact has them.</summary>
/// <param name="Withheld">
/// They are on another that shows them to the reader only by a pseudonym, which is not listed or counted: it says only that
/// there is something, as the name's links do.
/// </param>
public sealed record FieldContactsOnNameDto(PagedResult<FieldContactListItemDto> Contacts, bool Withheld) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => Contacts.Items.Select(c => c.GetAuditSubject());
}

/// <param name="Name">"LAST, First Middle" as the contact keeps it, or the pseudonym in its place; null for someone not identified.</param>
/// <param name="Pseudonym">As <see cref="FieldContactPersonDto.Pseudonym"/>.</param>
/// <param name="NameWithheld">As <see cref="FieldContactPersonDto.NameWithheld"/>.</param>
public sealed record FieldContactRowPersonDto(FieldContactPersonRole Role, string? Name, string? Pseudonym, bool NameWithheld)
{
    public override string ToString() => $"{nameof(FieldContactRowPersonDto)} {{ Role = {Role} }}";
}
