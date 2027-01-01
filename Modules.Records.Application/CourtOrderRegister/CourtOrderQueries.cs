using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.CourtOrderRegister;

/// <summary>
/// The court order queue (roadmap 1.20, decision D6): orders in the statuses asked for, by default every one with work
/// still to do, by the date each is worked to. The subject is not in the list: a queue row is a number, a kind and a date.
/// </summary>
/// <remarks>
/// There is no kind filter: the row names every order a page listed, so a filtered page would tell the trail which orders
/// share a kind, even with the filter's value left out (D25: the trail says an order was worked, not what kind it is). Each
/// item carries its kind for a screen to sort or group by.
/// </remarks>
[RequiresPermission(Permissions.CourtOrderRead)]
[Audited(AuditKind.List)]
public sealed record GetCourtOrdersQuery(
    [property: AuditKeep] IReadOnlyList<string>? Statuses = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<PagedResult<CourtOrderListItemDto>>;

/// <summary>One order in the queue.</summary>
/// <param name="DueIsStatutory">True when the law sets <paramref name="DueOn"/>; false for an agency target.</param>
/// <param name="DaysLeft">Calendar days from today to <paramref name="DueOn"/>; negative when it has passed. Null once the order is closed.</param>
/// <param name="NoticeDueOn">The last day to tell the court the order cannot be matched or nothing is held, where the law sets one; null once the scope is declared.</param>
/// <param name="NeedsCustodian">
/// True when the order needs a custodian of records and the agency has none: it seals records or keeps one closed (D16), or the agency holds a record a court
/// sealed, so that nobody can confirm the order (D18, B2). From the day the order was received.
/// </param>
/// <param name="LiftToRepeat">
/// True for an order that sealed, when the carried-out journal says that it was lifted and a restored backup brought it back in force (B6): it is listed
/// with the open orders until a custodian of records lifts it again.
/// </param>
/// <param name="PersonToCheck">
/// Somebody has to say whether the person the order is about is still on one of its records (<see cref="AnswerCourtOrderCheckCommand"/>). True only for a caller who may
/// answer for every such record; to anybody else it is false, and nothing says that there is something they are not told.
/// </param>
/// <param name="DetailsToEnter">
/// The order was written again after a restored backup, and what the paper says is still to be typed in (<see cref="EnterCourtOrderDetailsCommand"/>). True only for a caller
/// who may do so.
/// </param>
public sealed record CourtOrderListItemDto(
    Guid Id,
    string Number,
    string KindCode,
    string KindLabel,
    string Effect,
    string Status,
    string StatusLabel,
    DateOnly? ReceivedOn,
    DateOnly? DueOn,
    string? DueBasis,
    bool DueIsStatutory,
    int? DaysLeft,
    DateOnly? NoticeDueOn,
    bool OnHold,
    int ScopeLineCount,
    bool NeedsCustodian,
    bool LiftToRepeat,
    bool PersonToCheck,
    bool DetailsToEnter,
    string Version) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.CourtOrder, Id);
}

/// <summary>One court order with its matters, its scope and where it stands.</summary>
[RequiresPermission(Permissions.CourtOrderRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record GetCourtOrderQuery(Guid Id) : IRequest<CourtOrderDto?>;

public sealed record CourtOrderMatterDto(
    Guid Id, string Description, DateOnly? ArrestOrConductOn, DateOnly? OffenseOn, string? CaseNumber, string? ArrestingAgency,
    string? StateTrackingNumber);

/// <param name="Readable">
/// False when the caller could not have put this record on the order (no read permission for its type, the record out
/// of their reach, a person named and no read of name records, or a report, its case, or a person taken off its arrest, with a victim whose name is
/// kept from the caller, or an arrest that lists somebody by a pseudonym, a record linked to such an arrest, or a field contact that keeps something from them; and, for whoever may not see every victim's name in the agency, a carried-out line that removed a report or a case or took a person out of one, and any line on that report's case or, for mistaken identity, on its arrest): the line is counted and nothing of it is shown
/// (D8), so every other value but <paramref name="Id"/> and who added it is null or empty.
/// </param>
/// <param name="RecordType">Null on a line the caller cannot read, like the record, the disposition, the person, the note and the instruction.</param>
/// <param name="RecordNumber">The record's number when it was put on the order; null for a case, which has none.</param>
/// <param name="Note">The order's retention clause, why the record is exempt, or why removing it is impracticable.</param>
/// <param name="Instruction">The adviser's instruction (D12, D14), apart from the note.</param>
/// <param name="AllowedDispositions">What this order may do to this record, for the screen's choice.</param>
/// <param name="InvolvementIds">For Obliterate and ReIdentify on an incident: which of the person's entries on it are taken off. Empty otherwise.</param>
/// <param name="IdentityBasis">For ReIdentify: GivenFalsely or ClericalError. Null on a line that does not say yet: the scope is not declared until it does.</param>
/// <param name="SubstituteNameId">For ReIdentify: who takes the person's place on the record; null when nobody knows.</param>
/// <param name="ProtectionOrderNamedWrongPerson">For ReIdentify on an arrest: true when the protection order that arose from it is to stop pointing at it.</param>
/// <param name="UndecidedRows">
/// For ReIdentify, before the order is carried out: how many details learned from the record are on somebody else's name record with nobody having
/// decided them, those the caller cannot read included. The scope is neither declared nor confirmed while there is one. Null otherwise.
/// </param>
/// <param name="Retained">For a record retained and closed (B3): what lifts the retention, the day to look again and how the line ends. Null otherwise.</param>
/// <param name="PersonToCheck">
/// Somebody has to say whether the person the order is about is still on this record. Told only to whoever may answer: they read name records, and no victim's name
/// is kept from them in the agency.
/// </param>
/// <param name="RecordRemoved">
/// True when another order of the agency removed the record since: the line says which kind of record it was and what was done, and <paramref name="RecordId"/> is null.
/// </param>
public sealed record CourtOrderScopeLineDto(
    Guid Id,
    bool Readable,
    string? RecordType,
    Guid? RecordId,
    long? RecordNumber,
    string? Disposition,
    Guid? PersonNameId,
    string? Note,
    string? Instruction,
    bool? RetainClosed,
    IReadOnlyList<string> AllowedDispositions,
    DateTime AddedAtUtc,
    string? AddedByName,
    IReadOnlyList<Guid> InvolvementIds,
    string? IdentityBasis,
    Guid? SubstituteNameId,
    bool? ProtectionOrderNamedWrongPerson,
    int? UndecidedRows,
    CourtOrderRetainedDto? Retained = null,
    bool RecordRemoved = false,
    bool PersonToCheck = false);

/// <summary>
/// What a line that retains a record and keeps it closed says (B3, D16). Once the order is carried out the line is a custodian's of records alone to
/// read (D21), so this is theirs; before that, whoever can read the line reads its terms.
/// </summary>
/// <param name="LiftCondition">What lifts the retention, in the order's words.</param>
/// <param name="ReviewOn">The day a custodian looks at it again; null when <paramref name="NoReviewDate"/> or not said yet.</param>
/// <param name="NoReviewDate">The order gives no day to look again.</param>
/// <param name="EndAskedAs">How the end that waits for its second person was asked for; null when none waits.</param>
/// <param name="EndAuthority">What brings the end about, as typed; kept once it ended.</param>
/// <param name="EndedAs">Lifted once the line ended, or Removed when another order removed the record; null while it keeps the record closed.</param>
/// <param name="CanConfirmEnd">True when the caller may confirm the end that waits: a custodian of records, and another person where the agency wants one.</param>
/// <param name="EndToRepeat">The carried-out journal says that the line ended, and a restored backup has it in force (B6): a custodian ends it again.</param>
/// <param name="Removal">The order logged from this line to destroy its record, while it is not carried out; null when none waits, and for anybody but a custodian of records.</param>
public sealed record CourtOrderRetainedDto(
    string? LiftCondition, DateOnly? ReviewOn, bool NoReviewDate, string? EndAskedAs, string? EndAuthority, CourtOrderStepDto? EndAsked,
    string? EndedAs, CourtOrderStepDto? Ended, bool CanConfirmEnd, bool EndToRepeat, CourtOrderRemovalWaitingDto? Removal = null);

/// <summary>An order to destroy a record that an earlier order's line keeps closed, logged from that line and not carried out yet (PR 7b-4).</summary>
public sealed record CourtOrderRemovalWaitingDto(Guid OrderId, string Number);

/// <summary>The line whose record, kept closed, an order destroys (PR 7b-4). A custodian of records alone reads such an order, and this.</summary>
/// <param name="OrderId">The order the line is on; null, with its number and the line's place, where a restored backup left the register without it.</param>
/// <param name="Line">The line's place on that order's page, from 1.</param>
public sealed record CourtOrderOfRetainedLineDto(Guid LineId, Guid? OrderId, string? Number, int? Line);

/// <summary>A candidate set aside: the record is not covered by the order (D8).</summary>
/// <param name="Readable">
/// False when the caller cannot open the record, or it is one that an order says nothing about to them for a victim's sake (<see cref="CourtOrderInvolvements.WithheldAsync"/>, <see cref="CourtOrderRules.KeptSinceCarriedOutAsync"/>): counted, and nothing of it shown but its id, not even when or by whom,
/// since set-asides made together share both and would give its reason and note away. Listed after the readable ones.
/// </param>
/// <param name="RecordType">Arrest, Citation, Incident, Case, Warrant, ProtectionOrder or FieldContact.</param>
/// <param name="Reason">One of DifferentPerson, NotCoveredByOrder, Other, HandledByHand (a warrant, protection order or field contact dealt with outside the register).</param>
public sealed record CourtOrderSetAsideDto(
    Guid Id,
    bool Readable,
    string? RecordType,
    Guid? RecordId,
    long? RecordNumber,
    string? Reason,
    string? Note,
    DateTime? SetAsideAtUtc,
    string? SetAsideByName);

/// <summary>A step someone took on the order, for the page's hand-off line.</summary>
public sealed record CourtOrderStepDto(DateTime AtUtc, Guid ByUserId, string? ByName);

/// <param name="Authority">The law the order rests on: the kind's, or the one the clerk typed for a generic kind.</param>
/// <param name="ScopeVersion">Sent back when confirming, so the confirmation names the scope that was read (D32).</param>
/// <param name="SetAsides">The candidates set aside (D8); one not shown to the caller is counted, nothing of it shown.</param>
/// <param name="UndecidedCandidates">
/// While the scope waits for confirmation, or a close as no records or cannot identify waits for it: how many records
/// the candidate search finds now that are neither in the scope nor set aside, those the caller cannot open included
/// (D8). A confirmation is refused while it is above nought. Once the order is carried out and until it is verified: how many it finds that nobody
/// decided since; they hold up an order that seals, and are on the certificate of any other (B15 (f)). Null in every other state.
/// </param>
/// <param name="CanBeConfirmedByCaller">
/// False when the agency requires another user and the caller declared the scope complete, when the scope holds a
/// record or a decided detail the caller cannot open, in it or set aside, when a custodian of records confirms it and the caller is none
/// (<paramref name="ConfirmedByCustodian"/>), while a candidate or a detail learned from a record is undecided, or while a line lacks the adviser's
/// instruction it now needs or has a mistaken identity that is not settled; the server refuses each. It does not say whether the caller holds
/// <c>court-order.confirm</c>: a screen reads that from the session, as for every other action.
/// </param>
/// <param name="ProposedOutcome">A close without an effect that waits for a second person's confirmation (D6).</param>
/// <param name="Lift">The later order that lifts this one, asked for or in effect (D20); null when nobody asked.</param>
/// <param name="ExemptHelp">For an order to seal: which records the state's law exempts, beside <c>Exempt</c> (D16); null where nothing is on file.</param>
/// <param name="ConfirmedByCustodian">
/// True when a custodian of records confirms the scope, and a close as no records or cannot identify: the agency has one, or holds a record a court sealed,
/// and the search leaves such a record out for everybody else (D8, B1, B2), or the order is one to destroy, not carried out yet, that keeps a record closed (B3).
/// </param>
/// <param name="NeedsCustodian">As in the queue (<see cref="CourtOrderListItemDto"/>).</param>
/// <param name="TextsLeftAsTheyAre">
/// Of an order that sealed and is in force, or an order to destroy with a record it still keeps closed (D16): how many texts of records that stay open a
/// custodian of records left as they were, though they speak of the person or may (B8). Nothing was taken out of them. Null for any other order, before it is
/// carried out, and after its lift or the end of its last closed line.
/// </param>
/// <param name="Inspection">
/// Of an order that lets somebody see sealed records (D19): whom it names, why, until when, and every print made under it. Null for any other order.
/// </param>
/// <param name="IsReduced">
/// The order has ended and the register no longer keeps whom it was about (D28): <c>subjectName</c> is empty, the court's details, the matters and the set-asides
/// are gone, and a line gives its record's type and what was done, but for a record the order lets the agency keep, whose line stays whole. It takes no change.
/// </param>
/// <param name="IsPersonForgotten">
/// The register no longer keeps whom the order was about, and the order still restricts or seals its records, or was lifted: <c>subjectName</c> is empty, and the
/// court with its own number of the case, the matters and the set-asides are gone. It can be lifted as any other, by <c>number</c>, which is the register's own.
/// </param>
/// <param name="PossibleLetters">
/// The letters that fit how the order ended, whether its law asks for them or not (D10). One can still have to wait: each of an order that was carried out while
/// <c>verificationWaitsFor</c> has Restore or Files, and the one that says the records are sealed while it has Candidates.
/// </param>
/// <param name="LettersOwed">Of those, the ones its law asks for and nobody recorded as sent. The order is not verified while there is one.</param>
/// <param name="VerificationWaitsFor">
/// What still has to happen before the order can be verified (D27): Restore, Files, Lines, Candidates or Letters. Empty for one that can be, that has ended, or that
/// is not carried out yet.
/// </param>
/// <param name="OfRetainedLine">Of an order logged to destroy a record that an earlier order kept closed (PR 7b-4): that order and its line. Null for any other.</param>
/// <param name="NamesLeft">
/// Of an order to destroy that is not carried out yet: the name records of people on what it takes away that are then on no other record that the caller may open,
/// and are not on the order themselves. Null for any other order, and for a caller who does not read name records.
/// </param>
/// <param name="EvidenceAnswer">
/// Of an order that takes a record away, or a person out of one, once it is received: what was answered of evidence, if anything was. Null for any other order, which is not asked.
/// </param>
/// <param name="DetailsToEnter">As in the queue (<see cref="CourtOrderListItemDto"/>).</param>
public sealed record CourtOrderDto(
    Guid Id,
    string Number,
    string KindCode,
    string KindLabel,
    string Effect,
    string? Authority,
    string? Court,
    string? CauseNumber,
    string? County,
    DateOnly? SignedOn,
    DateOnly? FinalOn,
    string SubjectName,
    DateOnly? SubjectDateOfBirth,
    bool ReturnOnly,
    string? ReturnOnlyHelp,
    DateOnly? HearingOn,
    DateOnly? ReceivedOn,
    string? ReceivedFrom,
    string? ReceivedBy,
    DateOnly? StatutoryDueOn,
    DateOnly? DueOn,
    string? DueBasis,
    bool DueSetByHand,
    string? DueNote,
    int? DaysLeft,
    DateOnly? NoticeDueOn,
    string Status,
    string StatusLabel,
    string? HoldReason,
    string? HoldNote,
    CourtOrderStepDto Logged,
    CourtOrderStepDto? Scoped,
    CourtOrderStepDto? Confirmed,
    CourtOrderStepDto? Closed,
    string? ClosedNote,
    string? ProposedOutcome,
    string? ProposedNote,
    CourtOrderStepDto? Proposed,
    bool CloseCanBeConfirmedByCaller,
    IReadOnlyList<CourtOrderMatterDto> Matters,
    IReadOnlyList<CourtOrderScopeLineDto> ScopeLines,
    IReadOnlyList<CourtOrderSetAsideDto> SetAsides,
    int? UndecidedCandidates,
    string ScopeVersion,
    bool CanBeConfirmedByCaller,
    CourtOrderLiftDto? Lift,
    string? ExemptHelp,
    bool ConfirmedByCustodian,
    bool NeedsCustodian,
    int? TextsLeftAsTheyAre,
    CourtOrderInspectionDto? Inspection,
    bool IsReduced,
    bool IsPersonForgotten,
    IReadOnlyList<CourtOrderLetterDto> Letters,
    IReadOnlyList<string> PossibleLetters,
    IReadOnlyList<string> LettersOwed,
    IReadOnlyList<string> VerificationWaitsFor,
    CourtOrderOfRetainedLineDto? OfRetainedLine,
    IReadOnlyList<CourtOrderNameLeftDto>? NamesLeft,
    CourtOrderEvidenceAnswerDto? EvidenceAnswer,
    bool DetailsToEnter,
    string Version);

/// <summary>A letter about the order that was recorded as sent (D10).</summary>
/// <param name="Kind">One of SealingVerified, NoRecords, CannotIdentify, Obliteration, ReturnOfRecords, Certificate.</param>
/// <param name="Method">How it went: one of the ways a copy is handed over.</param>
/// <param name="AnsweredEarlierOrder">It answered the order as it first arrived, before a corrected one: what the law asks for now is still owed (D6).</param>
public sealed record CourtOrderLetterDto(string Kind, string Label, DateOnly SentOn, string Method, bool AnsweredEarlierOrder);

/// <summary>The lift of a carried-out order of nondisclosure (D20), or of one that sealed (B11).</summary>
/// <param name="Authority">The later order, as typed. Null when a restored backup had lost it.</param>
/// <param name="LiftedAtUtc">Null while it waits for its second person, and the records are still kept from the public, or sealed.</param>
/// <param name="Confirmed">Null as well for a lift that the system repeated after a restore: who confirmed it is not known any more.</param>
/// <param name="CanBeConfirmedByCaller">False for whoever asked where a second person is required, and while the order holds a record the caller cannot open.</param>
/// <param name="ToRepeat">
/// Of an order that sealed: the carried-out journal says that it was lifted, and a restored backup brought it back in force (B6). Its records are sealed
/// until a custodian of records lifts it again by the paper; nobody may have asked yet (<paramref name="Asked"/> is then null).
/// </param>
public sealed record CourtOrderLiftDto(
    string? Authority, CourtOrderStepDto? Asked, DateTime? LiftedAtUtc, CourtOrderStepDto? Confirmed, bool CanBeConfirmedByCaller, bool ToRepeat);

/// <summary>
/// The records the candidate search proposes for an order (decision D8), each with why it matched, where the order's
/// effect would start it, and whether it is in the scope, set aside or still undecided; and beside them the person's other
/// records no scope line can carry (warrants, protection orders and, unless the order seals, field contacts naming the person, PR 3b), each set aside or
/// handled by hand. A record the caller cannot open (its type's or module's read permission, a sealed warrant without the sealed
/// read, or a juvenile, sensitive or internal restriction) is counted and never shown. A record a court sealed is shown to a custodian of records; for
/// anybody else it is neither shown nor counted (D25), until a custodian has put it on the order or set it aside: then it counts as any other
/// that they cannot open (B10). Nothing is in scope until a person adds it.
/// </summary>
/// <remarks>
/// Audited as a view of the order, not as a search: a search's row names every record it returned, and the register's
/// rows never name a record an order may reach (D21).
/// </remarks>
[RequiresPermission(Permissions.CourtOrderWrite)]
[Audited(AuditKind.View, Subject = AuditSubjects.CourtOrder, SubjectKey = nameof(Id))]
public sealed record GetCourtOrderCandidatesQuery(Guid Id) : IRequest<CourtOrderCandidatesDto?>;

/// <param name="ScopeVersion">The order's scope version as read.</param>
/// <param name="Version">The order's version as read: send it as <c>expectedVersion</c> to set candidates aside.</param>
/// <param name="ReachesPersonNote">Where the kind's law reaches more of the person's records than the matters listed, what to say beside the list (Texas juvenile sealing); null otherwise.</param>
/// <param name="JuvenileNote">Where the kind's law does not reach a juvenile's records, the warning a candidate marked <c>juvenile</c> carries, and why its line needs the adviser's instruction, whatever its disposition (D12); null otherwise.</param>
/// <param name="SharedReportNote">Under an order to destroy records, why removing whole an incident or case marked <c>concernsOthers</c> needs the adviser's instruction (D14); null otherwise.</param>
/// <param name="OtherPersonsRecordNote">Under an order to destroy records, why removing an arrest or citation marked <c>concernsOthers</c> (someone else's) needs the adviser's instruction; null otherwise.</param>
/// <param name="OthersMatterNote">Under an order to seal, why sealing an incident or case marked <c>carriesOthersMatter</c> needs the adviser's instruction (B5); null otherwise.</param>
/// <param name="Persons">The name records the name index matches to the order's subject; null when the caller cannot read name records.</param>
/// <param name="Candidates">The records a scope line can carry: arrests, citations, incidents, cases and, under an order to seal, field contacts.</param>
/// <param name="OtherRecords">
/// The person's other records, which no scope line can carry (PR 3b): warrants on a matched name record, protection orders
/// naming one, and field contacts with one on them or with a person whose recorded name matches the subject's, each shown to the readers of its own module (a sealed warrant only with <c>warrant.confidential</c>).
/// Under an order to seal a field contact is among the candidates instead (B4). Each is decided by a set-aside (<c>HandledByHand</c> where the order reaches it and the agency deals with it outside the
/// register); those handled by hand the certificate lists as not covered.
/// </param>
/// <param name="UndecidedCount">Candidates and other records neither in the scope nor set aside, those not shown to the caller included: the scope cannot be declared complete, nor the order closed as no records or cannot identify, while it is above nought.</param>
/// <param name="HiddenCount">Candidates and other records not shown to the caller: they cannot open the record or read name records, or something of a protected victim on it is kept from them. They need someone it is shown to.</param>
/// <param name="HiddenUndecidedCount">Of those, the ones still undecided.</param>
public sealed record CourtOrderCandidatesDto(
    Guid OrderId,
    string ScopeVersion,
    string Version,
    string? ReachesPersonNote,
    string? JuvenileNote,
    string? SharedReportNote,
    string? OtherPersonsRecordNote,
    string? OthersMatterNote,
    IReadOnlyList<CourtOrderCandidatePersonDto>? Persons,
    IReadOnlyList<CourtOrderCandidateDto> Candidates,
    IReadOnlyList<CourtOrderOtherRecordDto> OtherRecords,
    int UndecidedCount,
    int HiddenCount,
    int HiddenUndecidedCount);

/// <summary>A name record the name index matches to the order's subject (the person the order protects, perhaps).</summary>
public sealed record CourtOrderCandidatePersonDto(
    Guid NameId, long RecordNumber, string LastOrBusinessName, string? FirstName, string? MiddleName, DateTime? DateOfBirth);

/// <summary>One record the search proposes, as the caller may see it.</summary>
/// <param name="RecordType">Arrest, Citation, Incident or Case; under an order to seal, FieldContact too.</param>
/// <param name="RecordNumber">The record's number; null for a case, which is shown by its incident's.</param>
/// <param name="On">The record's date (arrested, issued, occurred) on the agency's calendar; null for a case, where none was recorded, or for a deleted record the caller may not see in the ordinary way.</param>
/// <param name="Reasons">Why it was proposed: Name, RecordedName, DateOfBirth, MatterDate, Linked, PersonInvolved, CrimeData (the report's crime data names the person as an offender or a victim, whether or not its people do), Vehicle (a vehicle on it names them as its driver or its owner), Property (an item on it names them as its owner). Linked too for one of the last two that the caller may not read.</param>
/// <param name="Roles">For a field contact, how it names a matched person (Contacted, Driver, Passenger or Companion); empty for any other record.</param>
/// <param name="PersonNameIds">The matched name records on the record (see <c>persons</c>); null when the caller cannot read name records.</param>
/// <param name="SuggestedDisposition">Where the order's effect would start this record (D14): never applied by itself; null for someone else's arrest or citation, and under an order to seal for whatever is not plainly one of the person's juvenile matters (B5).</param>
/// <param name="SuggestionNote">Under an order to seal: why nothing is suggested for this record; null otherwise.</param>
/// <param name="AllowedDispositions">What this order may do to this record.</param>
/// <param name="Juvenile">Under a kind with a <c>juvenileNote</c>: the record's subject was under the adult criminal age at the time, so its line needs the adviser's instruction, whatever its disposition.</param>
/// <param name="ConcernsOthers">Under an order to destroy records: an incident or case that concerns someone besides the person, or an arrest or citation of someone else (not a name the index matches to the subject), so removing it needs the adviser's instruction. Under an order that lets somebody see sealed records: an arrest or citation of someone else; null for its other records and under any other effect.</param>
/// <param name="CarriesOthersMatter">Under an order to seal: an incident or case that carries somebody else's criminal matter as well, so sealing it needs the adviser's instruction (B5); null under any other effect.</param>
/// <param name="IsSealed">A court sealed the record already. Only a custodian of records is shown one.</param>
/// <param name="Decision">InScope, SetAside, Undecided, or Sealed: on a sealing order that was carried out, by another order since, which leaves nothing to decide.</param>
public sealed record CourtOrderCandidateDto(
    string RecordType,
    Guid RecordId,
    long? RecordNumber,
    DateOnly? On,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Roles,
    IReadOnlyList<Guid>? PersonNameIds,
    string? SuggestedDisposition,
    string? SuggestionNote,
    IReadOnlyList<string> AllowedDispositions,
    bool Juvenile,
    bool? ConcernsOthers,
    bool? CarriesOthersMatter,
    bool IsSealed,
    string Decision,
    Guid? ScopeLineId,
    string? Disposition,
    Guid? SetAsideId,
    string? SetAsideReason,
    string? SetAsideNote);

/// <summary>
/// One of the person's other records (PR 3b): a warrant on a matched name record, a protection order naming one, or, unless the order seals, a field
/// contact with the person on it. No scope line can carry it; it is set aside (another person's, not covered, other) or handled by hand.
/// </summary>
/// <param name="RecordType">Warrant, ProtectionOrder or FieldContact.</param>
/// <param name="On">The day it was issued, or the contact happened; null for a deleted one the caller may not see, which is shown by its number only.</param>
/// <param name="Roles">How it names a matched person: Subject (a warrant), Restrained or Protected (a protection order), Contacted, Driver, Passenger or Companion (a field contact).</param>
/// <param name="PersonNameIds">The matched name records it names (see <c>persons</c>).</param>
/// <param name="Decision">SetAside, Undecided, or Sealed as for a candidate.</param>
/// <param name="SetAsideReason">DifferentPerson, NotCoveredByOrder, Other or HandledByHand.</param>
/// <param name="IsSealed">A court sealed the record already (a field contact). Only a custodian of records is shown one.</param>
public sealed record CourtOrderOtherRecordDto(
    string RecordType,
    Guid RecordId,
    long? RecordNumber,
    DateOnly? On,
    IReadOnlyList<string> Roles,
    IReadOnlyList<Guid> PersonNameIds,
    string Decision,
    Guid? SetAsideId,
    string? SetAsideReason,
    string? SetAsideNote,
    bool IsSealed);

/// <summary>The kinds of court order the agency's state offers, for the entry form (decision D3).</summary>
[RequiresPermission(Permissions.CourtOrderRead)]
[Audited(AuditKind.Reference)]
public sealed record GetCourtOrderKindsQuery : IRequest<IReadOnlyList<CourtOrderKindDto>>;

/// <param name="Authority">The law the kind rests on; null for a generic kind, whose authority the clerk types.</param>
/// <param name="DateRule">How the kind's date is counted, in words.</param>
/// <param name="ExemptHelp">For a kind that seals: which records the state's law exempts (D16); null where nothing is on file.</param>
/// <param name="Inspectors">For a kind that lets somebody see sealed records: whom such an order can name (B12); null for any other kind.</param>
public sealed record CourtOrderKindDto(
    string Code, string Label, string Effect, string? Authority, bool NeedsAuthority, string DateRule, bool DateIsStatutory,
    string? ReturnOnlyHelp, string? ExemptHelp, IReadOnlyList<CourtOrderInspectorKindDto>? Inspectors = null);

public sealed class GetCourtOrdersValidator : AbstractValidator<GetCourtOrdersQuery>
{
    public GetCourtOrdersValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleForEach(x => x.Statuses).Must(s => CourtOrders.Statuses.Contains(s))
            .WithMessage($"Use one of: {string.Join(", ", CourtOrders.Statuses)}.");
    }
}

public sealed class GetCourtOrderValidator : AbstractValidator<GetCourtOrderQuery>
{
    public GetCourtOrderValidator() => RuleFor(x => x.Id).NotEmpty();
}

public sealed class GetCourtOrderCandidatesValidator : AbstractValidator<GetCourtOrderCandidatesQuery>
{
    public GetCourtOrderCandidatesValidator() => RuleFor(x => x.Id).NotEmpty();
}

/// <summary>
/// The orders that wait for an answer this caller can give. They are told to nobody else: that one waits says that a person was taken out of a record, or that a restored backup
/// had lost the order.
/// </summary>
/// <param name="ToCheck">Somebody has to say whether its person is still on a record (<see cref="CourtOrderPeopleOut.ToCheckAsync"/>).</param>
/// <param name="ToEnter">Its details are to be typed in (<see cref="CourtOrderDetailsAgain.ToEnterAsync"/>).</param>
internal sealed record CourtOrderWaits(IReadOnlyList<Guid> ToCheck, IReadOnlyList<Guid> ToEnter)
{
    public static async Task<CourtOrderWaits> ReadAsync(IApplicationDbContext db, ICurrentUserContext user, CancellationToken cancellationToken) =>
        new(await CourtOrderPeopleOut.ToCheckAsync(db, user, db.Access, cancellationToken), await CourtOrderDetailsAgain.ToEnterAsync(db, user, db.Access, cancellationToken));
}

internal static class CourtOrderViews
{
    /// <summary>
    /// Whether the order's page says which record a line is on: not of one that another order removed (B11 (4)), nor, on a reduced order, of one that a person was taken out of,
    /// whose internal id stays for the check after a restore alone (D28).
    /// </summary>
    public static bool NamesItsRecord(CourtOrder order, CourtOrderScopeLine line) =>
        !line.IsEndedAsRemoved && (!order.IsReduced || line.Disposition == CourtOrders.Retain);

    /// <summary>The orders as the queue and the search by record list them.</summary>
    public static async Task<IReadOnlyList<CourtOrderListItemDto>> RowsAsync(
        IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IRecordsCustodians custodians, Guid agencyId,
        IReadOnlyList<CourtOrder> orders, CourtOrderWaits waits, CancellationToken cancellationToken)
    {
        var today = CourtOrderRules.Today(zones, agencyId, DateTime.UtcNow);
        var custody = await CourtOrderCustody.ReadAsync(db, custodians, tenant, cancellationToken);
        return orders.Select(o => new CourtOrderListItemDto(
            o.Id, o.DisplayNumber, o.KindCode, KindLabel(o.KindCode), o.Effect, o.Status,
            CourtOrders.StatusLabel(o.Status), o.ReceivedOn, o.DueOn, o.DueBasis, o.StatutoryDueOn is not null,
            DaysLeft(o, today), NoticeDueOn(o), o.IsOnHold, o.ScopeLines.Count,
            custody.IsWaitedForBy(o), o.IsLiftToRepeat, waits.ToCheck.Contains(o.Id), waits.ToEnter.Contains(o.Id), o.ContentVersion.ToString())).ToList();
    }

    public static string KindLabel(string code) => CourtOrderKinds.FindAny(code)?.Label ?? code;

    public static int? DaysLeft(CourtOrder order, DateOnly today) =>
        order.IsOpen && order.DueOn is { } due ? due.DayNumber - today.DayNumber : null;

    /// <summary>
    /// The last day for the cannot-identify and no-records answers, shown until the scope is declared (D9): both are
    /// open only to a received order whose scope is still open.
    /// </summary>
    public static DateOnly? NoticeDueOn(CourtOrder order) =>
        order.Status == CourtOrders.Received ? order.NoticeDueOn : null;

    public static string DateRuleText(CourtOrderDateRule rule, int targetDays) =>
        rule.Days is { } days
            ? $"{days} {(rule.BusinessDays ? "business days (Monday to Friday)" : "days")} after receipt ({rule.Basis})"
            : $"{CourtOrders.AgencyTargetBasis}: {targetDays} days after receipt. The law on file sets no number of days.";
}

public sealed class GetCourtOrdersHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IRecordsCustodians custodians, ICurrentUserContext currentUser)
    : IRequestHandler<GetCourtOrdersQuery, PagedResult<CourtOrderListItemDto>>
{
    public async Task<PagedResult<CourtOrderListItemDto>> Handle(GetCourtOrdersQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var statuses = request.Statuses is { Count: > 0 } asked ? asked : CourtOrders.OpenStatuses;

        // Among the open ones, those that ended and still wait for somebody. An order that sealed and whose lift a restored backup lost waits for a custodian of
        // records, who alone is shown it (B6). One that found no records waits for its letter, or for somebody to end it, and the register to forget the person
        // (D28). One whose records could not be identified waits for the letter its law asks for (D10). One of which somebody has to say whether its person is
        // still on a record waits for those who may be asked, and is not there for anybody else, in the count either (PR 10c). So does one whose details are to be entered.
        var withWaiting = request.Statuses is not { Count: > 0 };
        var waits = await CourtOrderWaits.ReadAsync(db, currentUser, cancellationToken);
        var waiting = withWaiting ? waits.ToCheck.Concat(waits.ToEnter).ToList() : [];
        var tellTheCourt = CourtOrderKinds.CodesOwing(CourtOrders.CannotIdentifyLetter);
        var query = db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access).Where(o => statuses.Contains(o.Status)
            || (withWaiting && o.Effect == CourtOrders.Seal && o.Lift != null && o.Lift.ConfirmedAtUtc == null && o.Lift.JournalEntryId != null)
            || waiting.Contains(o.Id)
            || (withWaiting && o.Status == CourtOrders.NoRecords && !o.IsReduced && CourtOrders.ForgottenWithNoRecords.Contains(o.Effect))
            || (withWaiting && o.Status == CourtOrders.CannotIdentify && tellTheCourt.Contains(o.KindCode)
                && !o.Letters.Any(l => l.Kind == CourtOrders.CannotIdentifyLetter && !l.IsOfEarlierReceipt)));

        var total = await query.CountAsync(cancellationToken);
        var lastPage = Math.Max(1, (int)Math.Ceiling(total / (double)request.PageSize));
        var page = Math.Clamp(request.PageNumber, 1, lastPage);

        // Orders with a date first, soonest first; a petition notice has none yet and follows, oldest first.
        var rows = await query
            .OrderBy(o => o.DueOn == null ? 1 : 0).ThenBy(o => o.DueOn)
            .ThenBy(o => o.Year).ThenBy(o => o.Number)
            .Skip((page - 1) * request.PageSize).Take(request.PageSize)
            .ToListAsync(cancellationToken);

        var items = await CourtOrderViews.RowsAsync(db, tenant, zones, custodians, agencyId, rows, waits, cancellationToken);
        return new PagedResult<CourtOrderListItemDto>(items, total, page, request.PageSize);
    }
}

public sealed class GetCourtOrderHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, IUserLookupService users, ICurrentUserContext currentUser,
    IRecordsCustodians custodians, IAgencyModules modules)
    : IRequestHandler<GetCourtOrderQuery, CourtOrderDto?>
{
    public async Task<CourtOrderDto?> Handle(GetCourtOrderQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(db.Access)
            .FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken);
        if (order is null)
            return null;

        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        var kind = CourtOrderKinds.FindAny(order.KindCode);
        var today = CourtOrderRules.Today(zones, agencyId, DateTime.UtcNow);

        var userIds = new[]
            {
                order.LoggedByUserId, order.ScopedByUserId ?? Guid.Empty, order.ConfirmedByUserId ?? Guid.Empty,
                order.ClosedByUserId ?? Guid.Empty, order.ProposedByUserId ?? Guid.Empty,
                order.Lift?.AskedByUserId ?? Guid.Empty, order.Lift?.ConfirmedByUserId ?? Guid.Empty,
                order.IsInspection ? order.CarriedOutByUserId ?? Guid.Empty : Guid.Empty, order.EvidenceAnsweredByUserId ?? Guid.Empty,
            }
            .Concat(order.ScopeLines.Select(l => l.AddedByUserId))
            .Concat(order.ScopeLines.SelectMany(l => new[] { l.EndAskedByUserId ?? Guid.Empty, l.EndedByUserId ?? Guid.Empty }))
            .Concat(order.SetAsides.Select(a => a.SetAsideByUserId))
            .Where(id => id != Guid.Empty).Distinct().ToList();
        IReadOnlyDictionary<Guid, string> names = userIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await users.GetDisplayNamesAsync(userIds, cancellationToken);

        CourtOrderStepDto? Step(DateTime? at, Guid? by) =>
            at is { } when && by is { } who ? new CourtOrderStepDto(when, who, names.GetValueOrDefault(who)) : null;

        var callerId = tenant.GetUserId();
        var access = db.Access;
        var custody = await CourtOrderCustody.ReadAsync(db, custodians, tenant, cancellationToken);
        var readable = await CourtOrderRules.ReadableLinesAsync(db, currentUser, access, order, cancellationToken);
        // Asked of every order, so that no answer takes longer because there is something to check.
        var mayBeAsked = await CourtOrderPeopleOut.MayBeAskedAsync(db, currentUser, access, cancellationToken) && CourtOrderPeopleOut.IsAskedOf(access, order);
        // A reduced order keeps the internal id of a case it left, as it does its lines', and tells it to nobody (D28).
        var setAsides = order.IsReduced ? [] : order.SetAsides;
        var readableSetAsides = await CourtOrderRules.ReadableSetAsidesAsync(db, currentUser, access, order, cancellationToken);
        var allReadable = readable.Count == order.ScopeLines.Count && readableSetAsides.Count == order.SetAsides.Count;
        var hidesDetail = order.Status == CourtOrders.Scoped && allReadable
            && await CourtOrderLineRowReading.HidesAnyAsync(db, currentUser, access, order, cancellationToken);
        // Counted only where it decides a confirmation: the scope's, or a close that rests on the candidates. A line that
        // now needs the adviser's instruction holds the scope's confirmation too.
        var closeRestsOnCandidates = order.Status == CourtOrders.Received && order.ProposedOutcome is CourtOrders.NoRecords or CourtOrders.CannotIdentify;
        int? undecided = order.Status == CourtOrders.Scoped || closeRestsOnCandidates || order is { Status: CourtOrders.CarriedOut, IsInspection: false }
            ? await CourtOrderCandidateSearch.UndecidedAsync(db, access, tenant.GetJurisdictionId(), order, zones.GetTimeZone(agencyId), cancellationToken)
            : null;
        var filesWait = order.Status == CourtOrders.CarriedOut && await CourtOrderEnding.FilesWaitAsync(db, order.Id, cancellationToken);
        var linesNeedingInstruction = order.Status == CourtOrders.Scoped
            ? await CourtOrderRules.LinesNeedingInstructionAsync(db, access, tenant, zones, agencyId, order, cancellationToken)
            : 0;
        var identities = order.IsBeforeCarryOut
            ? await CourtOrderIdentities.OpenAsync(db, access, order, cancellationToken)
            : CourtOrderIdentitiesOpen.None;
        // Only a custodian of records reads an order that sealed (D21), so the count is theirs alone.
        // So is the count beside a record that an order to destroy keeps closed, while its line is in force (PR 7b-3).
        int? textsLeft = order is { Effect: CourtOrders.Seal, CarriedOutAtUtc: not null, IsLifted: false }
                         || (!access.SealedRecordsHidden && order.ScopeLines.Any(l => l.KeepsClosed))
            ? await db.CourtOrderTextReviews.AsNoTracking().CountAsync(r => r.OrderId == order.Id && r.Decision == CourtOrderTexts.LeftAsItIs, cancellationToken)
            : null;
        // What whoever answers of evidence, or carries the order out, has to have looked at. Nothing says that there is any other.
        var stillHeld = order is { AsksOfEvidence: true, IsBeforeCarryOut: true }
            ? (await CourtOrderEvidence.StillHeldAsync(
                db, modules.IsEnabled(agencyId, ModuleCatalog.Evidence), order, readable, cancellationToken)).Items
            : null;
        // A record kept closed is a custodian's of records alone, and so is an order to destroy one: nobody else is told that one waits (D21).
        var removals = access.SealedRecordsHidden
            ? new Dictionary<Guid, CourtOrderRemovalWaitingDto>()
            : await CourtOrderRetainedLines.RemovalsWaitingAsync(db, access, order.ScopeLines.Where(l => l.KeepsClosed).Select(l => l.Id).ToList(), cancellationToken);
        return new CourtOrderDto(
            order.Id, order.DisplayNumber, order.KindCode, kind?.Label ?? order.KindCode, order.Effect,
            // What a reduced order still has of it is for the prints of a record it keeps closed, and would tell whoever reads the order that it keeps one (D21).
            kind?.Authority ?? (order.IsReduced ? null : order.Authority), order.Court, order.CauseNumber, order.County, order.SignedOn, order.FinalOn,
            order.SubjectName, order.SubjectDateOfBirth, order.ReturnOnly, kind?.ReturnOnlyHelp, order.HearingOn,
            order.ReceivedOn, order.ReceivedFrom, order.ReceivedBy, order.StatutoryDueOn, order.DueOn, order.DueBasis,
            order.DueSetByHand, order.DueNote, CourtOrderViews.DaysLeft(order, today), CourtOrderViews.NoticeDueOn(order),
            order.Status, CourtOrders.StatusLabel(order.Status), order.HoldReason, order.HoldNote,
            new CourtOrderStepDto(order.LoggedAtUtc, order.LoggedByUserId, names.GetValueOrDefault(order.LoggedByUserId)),
            Step(order.ScopedAtUtc, order.ScopedByUserId), Step(order.ConfirmedAtUtc, order.ConfirmedByUserId),
            Step(order.ClosedAtUtc, order.ClosedByUserId), order.ClosedNote,
            order.ProposedOutcome, order.ProposedNote, Step(order.ProposedAtUtc, order.ProposedByUserId),
            order.ProposedOutcome is not null && !(settings.RequiresAnotherUser && order.ProposedByUserId == callerId)
                && allReadable && (!closeRestsOnCandidates || (custody.MayConfirm(access) && undecided is null or 0)),
            order.Matters.OrderBy(m => m.ArrestOrConductOn).ThenBy(m => m.Description).Select(m => new CourtOrderMatterDto(
                m.Id, m.Description, m.ArrestOrConductOn, m.OffenseOn, m.CaseNumber, m.ArrestingAgency, m.StateTrackingNumber)).ToList(),
            order.ScopeLines.OrderBy(l => l.AddedAtUtc).ThenBy(l => l.Id).Select(l => readable.Contains(l.Id)
                ? new CourtOrderScopeLineDto(
                    // A reduced order keeps its lines' internal ids for the check after a restore, and the person of a closed one for the queue: neither is told (D28).
                    // Nor is the id of a record that another order removed (B11 (4)).
                    l.Id, true, l.RecordType, CourtOrderViews.NamesItsRecord(order, l) ? l.RecordId : null, l.RecordNumber, l.Disposition,
                    order.IsReduced ? null : l.PersonNameId, l.Note, l.Instruction, l.RetainClosed,
                    CourtOrders.AllowedDispositions(order.Effect, l.RecordType, order.ReturnOnly), l.AddedAtUtc,
                    names.GetValueOrDefault(l.AddedByUserId), l.Involvements.Select(i => i.InvolvementId).Order().ToList(),
                    l.IdentityBasis, l.SubstituteNameId, l.ProtectionOrderNamedWrongPerson,
                    identities.UndecidedByLine.TryGetValue(l.Id, out var open) ? open : null,
                    !l.IsRetainedClosed ? null : new CourtOrderRetainedDto(
                        l.LiftCondition, l.ReviewOn, l.NoReviewDate, l.EndAskedAs, l.EndAuthority, Step(l.EndAskedAtUtc, l.EndAskedByUserId),
                        l.EndedAs, Step(l.EndedAtUtc, l.EndedByUserId),
                        l.KeepsClosed && l.EndAskedAtUtc is not null && !access.SealedRecordsHidden
                        && !(settings.RequiresAnotherUser && l.EndAskedByUserId == callerId),
                        l.IsEndToRepeat, removals.GetValueOrDefault(l.Id)),
                    l.IsEndedAsRemoved, mayBeAsked && l.IsPersonInDoubt)
                : new CourtOrderScopeLineDto(
                    l.Id, false, null, null, null, null, null, null, null, null, [], l.AddedAtUtc,
                    names.GetValueOrDefault(l.AddedByUserId), [], null, null, null, null)).ToList(),
            setAsides.Where(a => readableSetAsides.Contains(a.Id)).OrderBy(a => a.SetAsideAtUtc).ThenBy(a => a.RecordNumber)
                .Select(a => new CourtOrderSetAsideDto(a.Id, true, a.RecordType, a.RecordId, a.RecordNumber, a.Reason, a.Note, a.SetAsideAtUtc,
                    names.GetValueOrDefault(a.SetAsideByUserId)))
                .Concat(setAsides.Where(a => !readableSetAsides.Contains(a.Id)).OrderBy(a => a.Id)
                    .Select(a => new CourtOrderSetAsideDto(a.Id, false, null, null, null, null, null, null, null)))
                .ToList(),
            undecided,
            order.ScopeVersion.ToString(),
            order.Status == CourtOrders.Scoped && !order.IsOnHold && custody.MayConfirm(access)
                // A record the order keeps closed is sealed when it is carried out: that scope is a custodian's to confirm (B3).
                && !(order.HasClosedRetainedLine && access.SealedRecordsHidden) && !(settings.RequiresAnotherUser && order.ScopedByUserId == callerId)
                && allReadable && !hidesDetail && undecided is null or 0 && linesNeedingInstruction == 0 && identities.IsNothing
                && order.ScopeLines.All(l => !CourtOrders.NeedsIdentityBasis(l.Disposition) || l.IdentityBasis is not null),
            order.Lift is not { } lift ? null : new CourtOrderLiftDto(
                lift.Authority, Step(lift.AskedAtUtc, lift.AskedByUserId), lift.ConfirmedAtUtc, Step(lift.ConfirmedAtUtc, lift.ConfirmedByUserId),
                !order.IsLifted && lift.AskedAtUtc is not null && CourtOrderLifts.EveryLineIsRead(order, readable)
                && !(settings.RequiresAnotherUser && lift.AskedByUserId == callerId),
                order.IsLiftToRepeat),
            kind?.ExemptHelp, custody.IsConfirmedByCustodianOf(order), custody.IsWaitedForBy(order), textsLeft,
            await CourtOrderInspections.ReadAsync(db, order, today, Step, readable, zones.GetTimeZone(agencyId), settings, cancellationToken),
            order.IsReduced, order.IsPersonForgotten,
            order.Letters.OrderBy(l => l.SentOn).ThenBy(l => l.Kind, StringComparer.Ordinal)
                .Select(l => new CourtOrderLetterDto(l.Kind, CourtOrders.LetterLabel(l.Kind), l.SentOn, l.Method, l.IsOfEarlierReceipt)).ToList(),
            order.PossibleLetters, order.LettersOwed, order.VerificationWaitsFor(undecided ?? 0, filesWait),
            await CourtOrderRetainedLines.LineOfAsync(db, access, order, cancellationToken),
            await CourtOrderNamesLeft.ReadAsync(db, currentUser, access, order, readable, cancellationToken),
            order.AsksOfEvidence
                ? new CourtOrderEvidenceAnswerDto(order.EvidenceAnswer, Step(order.EvidenceAnsweredAtUtc, order.EvidenceAnsweredByUserId), order.IsBeforeCarryOut, stillHeld)
                : null,
            mayBeAsked && order.LacksDetails && CourtOrderDetailsAgain.MayEnter(access, order, readable),
            order.ContentVersion.ToString());
    }
}

public sealed class GetCourtOrderKindsHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetCourtOrderKindsQuery, IReadOnlyList<CourtOrderKindDto>>
{
    public async Task<IReadOnlyList<CourtOrderKindDto>> Handle(GetCourtOrderKindsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        // A kind that lets somebody see sealed records is offered to a custodian of records alone, who alone logs one (D19).
        var custodian = !db.Access.SealedRecordsHidden;
        return settings.State.CourtOrderKinds.Where(k => custodian || k.Effect != CourtOrders.Inspect).Select(k => new CourtOrderKindDto(
            k.Code, k.Label, k.Effect, k.Authority, k.NeedsAuthority,
            CourtOrderViews.DateRuleText(k.DateRule, settings.TargetDays), k.DateRule.IsStatutory, k.ReturnOnlyHelp, k.ExemptHelp,
            k.Inspectors?.Select(i => new CourtOrderInspectorKindDto(i.Code, i.Label, i.IsCriminalJustice)).ToList())).ToList();
    }
}

public sealed class GetCourtOrderCandidatesHandler(
    IApplicationDbContext db, ITenantProvider tenant, IAgencyTimeZoneProvider zones, ICurrentUserContext currentUser)
    : IRequestHandler<GetCourtOrderCandidatesQuery, CourtOrderCandidatesDto?>
{
    public const string InScope = "InScope";
    public const string SetAside = "SetAside";
    public const string Undecided = "Undecided";

    /// <summary>Of a sealing order that was carried out: nobody decided the record on it, and it is sealed already, by another order or as part of a record this one sealed (B15 (f)).</summary>
    public const string SealedApart = "Sealed";

    public async Task<CourtOrderCandidatesDto?> Handle(GetCourtOrderCandidatesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = CourtOrderRules.RequireAgency(tenant);
        var access = db.Access;
        var order = await db.CourtOrders.AsNoTracking().WhereVisibleTo(access)
            .FirstOrDefaultAsync(o => o.Id == request.Id, cancellationToken);
        if (order is null)
            return null;

        var settings = await CourtOrderSettings.ReadAsync(db, agencyId, cancellationToken);
        var kind = CourtOrderKinds.FindAny(order.KindCode);
        var zone = zones.GetTimeZone(agencyId);
        var found = await CourtOrderCandidateSearch.RunAsync(db, access, tenant.GetJurisdictionId(), order, zone, cancellationToken);
        var readable = await CourtOrderCandidateSearch.ReadableAsync(db, access, found.Candidates, cancellationToken);
        // A candidate is shown to a caller who can open its record and read name records: the list is a search of the name
        // index for the order's subject, and its reasons say what the index holds about the person on each record
        // (their name, their date of birth, the reports they are on), which a reader without name.read is never shown.
        // Without it every candidate is counted (D8). A report with a victim whose name is kept from the caller is counted as well, and so is a field contact that
        // keeps something of a victim from them, whatever was decided on it, which the order page hides too: a row says who is on the record, and that a
        // hidden line is on it, or that none is, is not told here either. So, once a line that took a
        // person out of a report is carried out, are that report and its case (for mistaken identity its arrests too), for a caller who may not see every victim's name.
        var withheld = await CourtOrderInvolvements.WithheldAsync(
            db, currentUser, access, found.Candidates.Select(c => (c.RecordType, c.RecordId)), CourtOrderRules.WithholdsArrests(order), cancellationToken);
        var kept = await CourtOrderRules.CountedOnlyAsync(db, currentUser, access, order, cancellationToken);
        bool Shown(CourtOrderCandidate c) => access.CanReadNames && readable.Contains((c.RecordType, c.RecordId))
                                             && !withheld.Contains(c.RecordId) && !kept.Contains(c.RecordId);
        var shownAll = found.Candidates.Where(Shown).ToList();
        var hidden = found.Candidates.Where(c => !Shown(c)).ToList();
        // The person's other records are listed apart: no scope line can carry them (PR 3b).
        var shown = shownAll.Where(c => !CourtOrders.IsOtherRecord(order.Effect, c.RecordType)).ToList();
        var others = shownAll.Where(c => CourtOrders.IsOtherRecord(order.Effect, c.RecordType)).ToList();

        // What decides a line, read for the records shown only (D12, D14).
        var refs = shown.Select(c => (c.RecordType, c.RecordId)).ToList();
        var juvenile = kind?.JuvenileNote is null
            ? new HashSet<Guid>()
            : await CourtOrderRecordFacts.JuvenileAsync(db, access, settings.AdultCriminalAge, zone, found.PersonAndMergedNameIds, refs, cancellationToken);
        var removing = order.Effect == CourtOrders.Remove;
        var concernsOthers = removing
            ? await CourtOrderRecordFacts.ConcernsOthersAsync(db, access, found.PersonAndMergedNameIds, refs, cancellationToken)
            : await CourtOrderRecordFacts.ConcernsOthersAsync(db, access, found.PersonAndMergedNameIds,
                refs.Where(r => r.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord).ToList(), cancellationToken);

        // What an order to seal starts from, and which reports carry somebody else's matter with the person's (B5). Both follow from who is on a report, and are
        // read for the records shown only, so neither is told of a report with a victim whose name is kept from the caller.
        var sealing = order.Effect == CourtOrders.Seal;
        var starts = sealing
            ? await CourtOrderSealing.StartsAsync(db, access, settings.State, zone, found.PersonAndMergedNameIds, shown, cancellationToken)
            : null;
        var othersMatter = sealing
            ? await CourtOrderSealing.CarryOthersMatterAsync(db, access, found.PersonAndMergedNameIds, refs, cancellationToken)
            : new HashSet<Guid>();

        // A deleted record is shown by its number to whoever may put it on an order (D8); its date only to those who may
        // see the type's deleted records in the ordinary way (D30), which no one may for a warrant or a protection order.
        var deleted = await DeletedAsync(shownAll, cancellationToken);
        bool MaySeeDeleted(string type) => type switch
        {
            CourtOrders.ArrestRecord => access.CanSeeDeletedArrests,
            CourtOrders.CitationRecord => access.CanSeeDeletedCitations,
            CourtOrders.IncidentRecord => access.CanSeeDeletedIncidents,
            CourtOrders.FieldContactRecord => access.CanSeeDeletedFieldContacts,
            _ => false,
        };

        var persons = access.CanReadNames && found.PersonNameIds.Count > 0
            ? (await db.NameReadModels.AsNoTracking().WhereVisibleTo(access)
                    .Where(n => found.PersonNameIds.Contains(n.Id))
                    .Select(n => new CourtOrderCandidatePersonDto(n.Id, n.RecordNumber, n.LastOrBusinessName, n.FirstName, n.MiddleName, n.DateOfBirth))
                    .ToListAsync(cancellationToken))
                .OrderBy(p => p.LastOrBusinessName, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.FirstName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.RecordNumber).ToList()
            : (IReadOnlyList<CourtOrderCandidatePersonDto>?)(access.CanReadNames ? [] : null);
        var shownPersons = persons?.Select(p => p.NameId).ToHashSet();

        var items = shown.Select(c =>
        {
            // A deleted record the caller may not see in the ordinary way is shown by its number (D8); its date is withheld
            // (D30), and so are the reasons that would give it or its person's date of birth back.
            var isDateWithheld = deleted.Contains(c.RecordId) && !MaySeeDeleted(c.RecordType);
            var line = order.ScopeLines.FirstOrDefault(l => l.RecordType == c.RecordType && l.RecordId == c.RecordId);
            var setAside = line is null ? order.SetAsides.FirstOrDefault(a => a.RecordType == c.RecordType && a.RecordId == c.RecordId) : null;
            bool? concerns = removing || (order.IsInspection && c.RecordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord)
                ? concernsOthers.Contains(c.RecordId) : null;
            var start = starts?[(c.RecordType, c.RecordId)];
            var allowed = CourtOrders.AllowedDispositions(order.Effect, c.RecordType, order.ReturnOnly);
            return new CourtOrderCandidateDto(
                c.RecordType, c.RecordId, c.RecordNumber,
                isDateWithheld ? null : c.On,
                isDateWithheld ? c.Reasons.Where(r => r is not (CourtOrders.MatchedMatterDate or CourtOrders.MatchedDateOfBirth)).ToList() : c.Reasons.ToList(),
                c.Roles.ToList(),
                shownPersons is null ? null : c.PersonNameIds.Where(shownPersons.Contains).ToList(),
                start is not null ? start.Disposition
                    // B12: only a sealed record goes on an order that lets somebody see sealed records.
                    : order.IsInspection && !c.IsSealed ? null
                    : Suggested(order, c.RecordType, concernsOthers.Contains(c.RecordId)),
                start?.Note,
                order.IsInspection && !c.IsSealed ? [] : allowed,
                juvenile.Contains(c.RecordId),
                concerns,
                sealing && c.RecordType is CourtOrders.IncidentRecord or CourtOrders.CaseRecord ? othersMatter.Contains(c.RecordId) : null,
                c.IsSealed,
                line is not null ? InScope : setAside is not null ? SetAside : CourtOrderCandidateSet.IsSealedApart(order, c) ? SealedApart : Undecided,
                line?.Id, line?.Disposition, setAside?.Id, setAside?.Reason, setAside?.Note);
        })
            // Ordered by what is shown, so a date withheld from the caller cannot be read from the record's place.
            .OrderBy(c => Array.IndexOf(TypeOrder, c.RecordType)).ThenByDescending(c => c.On).ThenByDescending(c => c.RecordNumber)
            .ThenBy(c => c.RecordId).ToList();

        var otherItems = others.Select(c =>
        {
            var setAside = order.SetAsides.FirstOrDefault(a => a.RecordType == c.RecordType && a.RecordId == c.RecordId);
            return new CourtOrderOtherRecordDto(
                c.RecordType, c.RecordId, c.RecordNumber,
                deleted.Contains(c.RecordId) && !MaySeeDeleted(c.RecordType) ? null : c.On,
                c.Roles.ToList(),
                shownPersons is null ? [] : c.PersonNameIds.Where(shownPersons.Contains).ToList(),
                setAside is not null ? SetAside : CourtOrderCandidateSet.IsSealedApart(order, c) ? SealedApart : Undecided,
                setAside?.Id, setAside?.Reason, setAside?.Note, c.IsSealed);
        })
            // Ordered by what is shown, as the candidates are.
            .OrderBy(c => Array.IndexOf(TypeOrder, c.RecordType)).ThenByDescending(c => c.On).ThenByDescending(c => c.RecordNumber)
            .ThenBy(c => c.RecordId).ToList();

        var undecided = found.Undecided(order);
        return new CourtOrderCandidatesDto(
            order.Id, order.ScopeVersion.ToString(), order.ContentVersion.ToString(), kind?.ReachesPersonNote, kind?.JuvenileNote,
            removing ? CourtOrders.SharedReportNote : null, removing ? CourtOrders.OtherPersonsRecordNote : null,
            sealing ? CourtOrders.OthersMatterNote : null, persons, items,
            otherItems, undecided.Count, hidden.Count, hidden.Count(undecided.Contains));
    }

    private static readonly string[] TypeOrder =
    [
        CourtOrders.ArrestRecord, CourtOrders.CitationRecord, CourtOrders.IncidentRecord, CourtOrders.CaseRecord,
        CourtOrders.WarrantRecord, CourtOrders.ProtectionOrderRecord, CourtOrders.FieldContactRecord,
    ];

    /// <summary>
    /// Where the order's effect starts a record (D14): nothing is suggested for someone else's arrest or citation, under any
    /// effect; the person's is removed; an incident or case is removed whole when it concerns nobody else, otherwise the person is taken
    /// out of it (removed whole, on the adviser's instruction, under a return-only order). Every other effect has one
    /// disposition per record, but an order to seal, which <see cref="CourtOrderSealing.StartsAsync"/> answers.
    /// </summary>
    private static string? Suggested(CourtOrder order, string recordType, bool concernsOthers) => order.Effect switch
    {
        // Someone else's arrest or citation (a date of birth or a matter's day found it) is suggested for nothing.
        _ when concernsOthers && recordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord => null,
        CourtOrders.Remove when recordType is CourtOrders.ArrestRecord or CourtOrders.CitationRecord => CourtOrders.Remove,
        CourtOrders.Remove => concernsOthers && !order.ReturnOnly ? CourtOrders.Obliterate : CourtOrders.Remove,
        CourtOrders.ReIdentify => CourtOrders.ReIdentify,
        CourtOrders.Restrict => CourtOrders.Restrict,
        CourtOrders.Inspect => CourtOrders.AllowedDispositions(order.Effect, recordType, order.ReturnOnly).FirstOrDefault(),
        _ => null,
    };

    /// <summary>The shown candidates that are deleted, read to decide whether their date may be shown.</summary>
    private async Task<HashSet<Guid>> DeletedAsync(IReadOnlyList<CourtOrderCandidate> shown, CancellationToken cancellationToken)
    {
        var access = db.Access;
        List<Guid> Of(string type) => shown.Where(c => c.RecordType == type).Select(c => c.RecordId).ToList();
        var arrests = Of(CourtOrders.ArrestRecord);
        var citations = Of(CourtOrders.CitationRecord);
        var incidents = Of(CourtOrders.IncidentRecord);
        var warrants = Of(CourtOrders.WarrantRecord);
        var protectionOrders = Of(CourtOrders.ProtectionOrderRecord);
        var contacts = Of(CourtOrders.FieldContactRecord);
        var deleted = new HashSet<Guid>();
        if (arrests.Count > 0)
            deleted.UnionWith(await db.Arrests.AsNoTracking().ReadToDecide(access).Where(a => arrests.Contains(a.Id) && a.IsDeleted).Select(a => a.Id).ToListAsync(cancellationToken));
        if (citations.Count > 0)
            deleted.UnionWith(await db.Citations.AsNoTracking().ReadToDecide(access).Where(x => citations.Contains(x.Id) && x.IsDeleted).Select(x => x.Id).ToListAsync(cancellationToken));
        if (incidents.Count > 0)
            deleted.UnionWith(await db.Incidents.AsNoTracking().ReadToDecide(access).Where(i => incidents.Contains(i.Id) && i.IsDeleted).Select(i => i.Id).ToListAsync(cancellationToken));
        if (warrants.Count > 0)
            deleted.UnionWith(await db.Warrants.AsNoTracking().ReadToDecide(access).Where(w => warrants.Contains(w.Id) && w.IsDeleted).Select(w => w.Id).ToListAsync(cancellationToken));
        if (protectionOrders.Count > 0)
            deleted.UnionWith(await db.ProtectionOrders.AsNoTracking().ReadToDecide(access).Where(o => protectionOrders.Contains(o.Id) && o.IsDeleted).Select(o => o.Id).ToListAsync(cancellationToken));
        if (contacts.Count > 0)
            deleted.UnionWith(await db.FieldContacts.AsNoTracking().ReadToDecide(access).Where(c => contacts.Contains(c.Id) && c.IsDeleted).Select(c => c.Id).ToListAsync(cancellationToken));
        return deleted;
    }
}
