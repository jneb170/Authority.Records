using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>What a request asks for beside its kind and items (roadmap 1.11, D14 and D16). Which of them a kind takes is <see cref="ProblemFor"/>'s.</summary>
/// <param name="Reason">Why the items may go, or be kept.</param>
/// <param name="PartyCode">The outside party it goes to, or that kept it: a value of the agency's <c>EvidenceExternalParty</c> picklist.</param>
/// <param name="PartyReference">The party's own reference, for an item it kept or used up.</param>
/// <param name="DestructionMethodCode">A value of the agency's <c>EvidenceDestructionMethod</c> picklist.</param>
/// <param name="ReviewOn">When a kept item is looked at again.</param>
/// <param name="CourtOrderId">The order of the register that is its basis (D28): it lifts that order's own hold.</param>
/// <param name="OrderDirectsDisposition">
/// The order itself says what becomes of the items, which its covering them does not: most orders of the register are about records. To destroy
/// or return them, which alone sets a legal floor aside (the owner, 6 December 2026), and the agency's own days with it; or to let them go in
/// another way, which only meets a law that asks for an order.
/// </param>
/// <param name="OrderCourt">
/// The court of an order the request names without the register (<see cref="EvidenceHoldReason.CourtOrder"/>'s, or a magistrate's own): what
/// the law asks an order for may go on it. It is said of every item of the request, as nothing here holds which it covers, and lifts no hold and
/// no floor.
/// </param>
/// <param name="OrderNumber">That order's or its cause's number.</param>
/// <param name="State">What the law of the agency's state asks for, or null where it asks for nothing.</param>
/// <param name="RecipientNameId">
/// Whom a return gives the items back to (D17): a person or organization of the name index. A merge of names moves it, which changes nothing
/// asked for (<see cref="EvidenceDispositionRequest.RecipientNameId"/>).
/// </param>
/// <param name="OrderCondition">
/// What the order named by court and number makes the return conditional on (in Texas, Code of Criminal Procedure art. 47.01a): that the item
/// stays available for the prosecution, say. The receipt prints it, so an order of the register, which it never names, takes none.
/// </param>
public sealed record EvidenceDispositionTerms(
    string? Reason,
    string? PartyCode = null,
    string? PartyReference = null,
    string? DestructionMethodCode = null,
    DateOnly? ReviewOn = null,
    Guid? CourtOrderId = null,
    bool OrderDirectsDisposition = false,
    string? OrderCourt = null,
    string? OrderNumber = null,
    EvidenceStateTerms? State = null,
    Guid? RecipientNameId = null,
    string? OrderCondition = null)
{
    public const int ReasonMinLength = EvidenceHold.NoteMinLength;
    public const int ReasonMaxLength = EvidenceHold.NoteMaxLength;

    /// <summary>The longest a kept item waits before it is looked at again, in years.</summary>
    public const int MaxYearsToReview = 10;

    /// <summary>The request names an order by its court and number.</summary>
    public bool NamesAnOrder => !string.IsNullOrWhiteSpace(OrderCourt) && !string.IsNullOrWhiteSpace(OrderNumber);

    /// <summary>The first thing wrong with these terms for a disposition of this kind, with the term it is about, or null.</summary>
    public (string Term, string Message)? ProblemFor(EvidenceDispositionKind kind, DateOnly today)
    {
        if (EvidenceHoldText.WordsProblem(Reason, "reason") is { } words)
            return (nameof(Reason), words);
        if (string.IsNullOrWhiteSpace(Reason))
            return (nameof(Reason), $"Say why, in at least {ReasonMinLength} characters.");

        var toAParty = kind is EvidenceDispositionKind.TransferPermanently or EvidenceDispositionKind.DeliverForDisposition or EvidenceDispositionKind.KeptByParty;
        if (toAParty != !string.IsNullOrWhiteSpace(PartyCode))
            return (nameof(PartyCode), toAParty ? "Choose the outside party." : "Only a transfer, a delivery or an item a party kept names an outside party.");
        // A hold the records give does not stop it, so it is no way round one: anyone else is given the item for good by a transfer.
        if (kind == EvidenceDispositionKind.KeptByParty && !EvidenceParties.IsCourtOrLaboratory(PartyCode?.Trim()))
            return (nameof(PartyCode), "Only a court or a crime laboratory keeps an item it was sent. Use a permanent transfer for anyone else.");
        if (EvidenceHoldText.LineProblem(PartyReference, EvidenceCustodyEvent.ExternalReferenceMaxLength, "party's reference") is { } reference)
            return (nameof(PartyReference), reference);
        if ((kind == EvidenceDispositionKind.KeptByParty) != !string.IsNullOrWhiteSpace(PartyReference))
            return (nameof(PartyReference), kind == EvidenceDispositionKind.KeptByParty
                ? "Give the party's own reference for keeping the item." : "A party's reference goes with an item the party kept.");
        if ((kind == EvidenceDispositionKind.Destroy) != !string.IsNullOrWhiteSpace(DestructionMethodCode))
            return (nameof(DestructionMethodCode), kind == EvidenceDispositionKind.Destroy
                ? "Choose how the items are destroyed." : "A method of destruction goes with a destruction.");
        if (kind == EvidenceDispositionKind.Retain)
        {
            if (ReviewOn is not { } day || day <= today || day > today.AddYears(MaxYearsToReview))
                return (nameof(ReviewOn), $"Give the day to look at the items again: after today, and within {MaxYearsToReview} years.");
        }
        else if (ReviewOn is not null)
        {
            return (nameof(ReviewOn), "A day to look again goes with items that are kept.");
        }
        if (CourtOrderId is not null && !EvidenceDispositionRules.TakesAnOrder(kind))
            return (nameof(CourtOrderId), "This kind of disposition does not rest on a court's order.");
        if (OrderDirectsDisposition && CourtOrderId is null)
            return (nameof(OrderDirectsDisposition), "Name the order that directs what becomes of the items.");
        if (EvidenceHoldText.LineProblem(OrderCourt, EvidenceHold.CourtMaxLength, "court") is { } court)
            return (nameof(OrderCourt), court);
        if (EvidenceHoldText.LineProblem(OrderNumber, EvidenceHold.NumberMaxLength, "order's number") is { } number)
            return (nameof(OrderNumber), number);
        if (string.IsNullOrWhiteSpace(OrderCourt) != string.IsNullOrWhiteSpace(OrderNumber))
            return string.IsNullOrWhiteSpace(OrderCourt)
                ? (nameof(OrderCourt), "Give the court whose order it is.") : (nameof(OrderNumber), "Give the order's number.");
        if (NamesAnOrder && !EvidenceDispositionRules.TakesAnOrder(kind))
            return (nameof(OrderNumber), "This kind of disposition does not rest on a court's order.");
        if ((kind == EvidenceDispositionKind.ReturnToOwner) != (RecipientNameId is { } recipient && recipient != Guid.Empty))
            return (nameof(RecipientNameId), kind == EvidenceDispositionKind.ReturnToOwner
                ? "Say who the items go back to." : "Only a return says who the items go back to.");
        if (EvidenceHoldText.WordsProblem(OrderCondition, "order's condition") is { } condition)
            return (nameof(OrderCondition), condition);
        if (!string.IsNullOrWhiteSpace(OrderCondition) && !(kind == EvidenceDispositionKind.ReturnToOwner && NamesAnOrder))
            return (nameof(OrderCondition), "A condition goes with a return on an order named by its court and number.");
        return State?.ProblemFor(kind, today) is { } state ? ($"{nameof(State)}.{state.Term}", state.Message) : null;
    }

    /// <summary>These terms as they are kept: each text trimmed, and nothing for one left blank.</summary>
    internal EvidenceDispositionTerms Trimmed()
    {
        static string? Text(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        return this with
        {
            Reason = Text(Reason), PartyCode = Text(PartyCode), PartyReference = Text(PartyReference), DestructionMethodCode = Text(DestructionMethodCode),
            OrderCourt = Text(OrderCourt), OrderNumber = Text(OrderNumber), OrderCondition = Text(OrderCondition), State = State is { IsEmpty: false } ? State : null,
        };
    }
}

/// <summary>What the prosecutor sent (roadmap 1.11, D15): who signed the items off, of which office, on what day and in what document.</summary>
/// <param name="AttestsGround">
/// The document says what the law of the agency's state asks of it (<see cref="EvidenceDispositionVerdict.ProsecutorAttests"/>).
/// </param>
public sealed record EvidenceProsecutorSignOff(
    string? ProsecutorName, string? ProsecutorOffice, DateOnly? SignedOn, string? DocumentReference, bool AttestsGround = false)
{
    public const int NameMaxLength = EvidenceCustodyEvent.NameMaxLength;
    public const int DocumentReferenceMaxLength = 100;

    /// <summary>The first thing wrong with it, with the field it is about, or null.</summary>
    /// <param name="today">The agency's date now: a document is not dated in the future.</param>
    public (string Field, string Message)? Problem(DateOnly today)
    {
        foreach (var (field, text, max, what) in new[]
                 {
                     (nameof(ProsecutorName), ProsecutorName, NameMaxLength, "prosecutor's name"),
                     (nameof(ProsecutorOffice), ProsecutorOffice, NameMaxLength, "prosecutor's office"),
                     (nameof(DocumentReference), DocumentReference, DocumentReferenceMaxLength, "document's reference"),
                 })
        {
            if (string.IsNullOrWhiteSpace(text))
                return (field, $"Give the {what}.");
            if (EvidenceHoldText.LineProblem(text, max, what) is { } problem)
                return (field, problem);
        }
        return SignedOn is null ? (nameof(SignedOn), "Give the day the prosecutor signed.")
            : SignedOn > today ? (nameof(SignedOn), "The prosecutor cannot have signed in the future.")
            : SignedOn < EvidenceHoldRelease.EarliestConclusion ? (nameof(SignedOn), "Check the year the prosecutor signed.")
            : null;
    }
}

/// <summary>
/// One version of a request's terms (roadmap 1.11, D14), with who set it. Inserted once and never changed (D6): a sign-off and a decision name
/// the version they are about, so what was approved can always be read, and a new version sets those of the last one aside.
/// </summary>
public sealed class EvidenceDispositionTermsVersion : IMultiTenant, IAgencyOwned
{
    /// <summary>The width of the recipient's name as copied: the name index's longest, last, first and middle.</summary>
    public const int RecipientNameMaxLength = 500;

    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid EvidenceDispositionRequestId { get; private set; }

    /// <summary>1 for the terms the request was opened with, then one more for each change.</summary>
    public int Version { get; private set; }

    public string Reason { get; private set; } = string.Empty;
    public string? PartyCode { get; private set; }
    public string? PartyReference { get; private set; }
    public string? DestructionMethodCode { get; private set; }
    public DateOnly? ReviewOn { get; private set; }
    public Guid? CourtOrderId { get; private set; }
    public bool OrderDirectsDisposition { get; private set; }
    public string? OrderCourt { get; private set; }
    public string? OrderNumber { get; private set; }
    public string? OrderCondition { get; private set; }

    /// <summary>
    /// The name record the recipient was named by, for good: whom it is now, after a merge of names, is the request's
    /// (<see cref="EvidenceDispositionRequest.RecipientNameId"/>). A version that keeps the recipient keeps this too.
    /// </summary>
    public Guid? RecipientNameId { get; private set; }

    /// <summary>The recipient's name as it was when these terms were set: what is signed off and approved, and the receipt prints.</summary>
    public string? RecipientName { get; private set; }

    /// <summary>Why the recipient's record was corrected, where this version is a relink of the name; its reason for the return stays.</summary>
    public string? RelinkReason { get; private set; }

    // What the state's law asks for (EvidenceStateTerms), all null where it asks for nothing.
    public EvidenceReleaseGround? Ground { get; private set; }
    public DateOnly? DefendantNoticeProvedOn { get; private set; }
    public DateOnly? AttorneyNoticeMailedOn { get; private set; }
    public DateOnly? CourtNoticeMailedOn { get; private set; }
    public DateOnly? RetentionNoticeOn { get; private set; }
    public EvidenceOwnerNotice? OwnerNotice { get; private set; }
    public DateOnly? OwnerNoticeOn { get; private set; }
    public decimal? FairMarketValue { get; private set; }
    public DateOnly? SaleNoticeOn { get; private set; }
    public DateOnly? ReturnNoticeOn { get; private set; }
    public DateOnly? ReturnRequestedOn { get; private set; }
    public bool? OwnershipContested { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }
    public Guid RecordedByUserId { get; private set; }
    public string RecordedByName { get; private set; } = string.Empty;

    private EvidenceDispositionTermsVersion() { } // EF Core materialization

    public EvidenceDispositionTerms Terms => new(
        Reason, PartyCode, PartyReference, DestructionMethodCode, ReviewOn, CourtOrderId, OrderDirectsDisposition, OrderCourt, OrderNumber,
        StateTerms is { IsEmpty: false } state ? state : null, RecipientNameId, OrderCondition);

    private EvidenceStateTerms StateTerms => new(Ground, DefendantNoticeProvedOn, AttorneyNoticeMailedOn, CourtNoticeMailedOn, RetentionNoticeOn,
        OwnerNotice, OwnerNoticeOn, FairMarketValue, SaleNoticeOn, ReturnNoticeOn, ReturnRequestedOn, OwnershipContested);

    internal static EvidenceDispositionTermsVersion Create(EvidenceDispositionRequest request, int version, EvidenceDispositionTerms terms,
        string? recipientName, string? relinkReason, EvidencePerson by, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        JurisdictionId = request.JurisdictionId,
        AgencyId = request.AgencyId,
        EvidenceDispositionRequestId = request.Id,
        Version = version,
        Reason = terms.Reason!,
        PartyCode = terms.PartyCode,
        PartyReference = terms.PartyReference,
        DestructionMethodCode = terms.DestructionMethodCode,
        ReviewOn = terms.ReviewOn,
        CourtOrderId = terms.CourtOrderId,
        OrderDirectsDisposition = terms.OrderDirectsDisposition,
        OrderCourt = terms.OrderCourt,
        OrderNumber = terms.OrderNumber,
        OrderCondition = terms.OrderCondition,
        RecipientNameId = terms.RecipientNameId,
        RecipientName = recipientName,
        RelinkReason = relinkReason,
        Ground = terms.State?.Ground,
        DefendantNoticeProvedOn = terms.State?.DefendantNoticeProvedOn,
        AttorneyNoticeMailedOn = terms.State?.AttorneyNoticeMailedOn,
        CourtNoticeMailedOn = terms.State?.CourtNoticeMailedOn,
        RetentionNoticeOn = terms.State?.RetentionNoticeOn,
        OwnerNotice = terms.State?.OwnerNotice,
        OwnerNoticeOn = terms.State?.OwnerNoticeOn,
        FairMarketValue = terms.State?.FairMarketValue,
        SaleNoticeOn = terms.State?.SaleNoticeOn,
        ReturnNoticeOn = terms.State?.ReturnNoticeOn,
        ReturnRequestedOn = terms.State?.ReturnRequestedOn,
        OwnershipContested = terms.State?.OwnershipContested,
        RecordedAtUtc = nowUtc,
        RecordedByUserId = by.UserId,
        RecordedByName = by.Name,
    };
}

/// <summary>Where an item stands on a request. Stored by name.</summary>
public enum EvidenceDispositionItemState
{
    /// <summary>Waiting for its sign-offs, its decision or its carrying out: an item is so on one request at most.</summary>
    Open = 0,

    /// <summary>Taken off the request.</summary>
    Removed = 1,

    /// <summary>An approver denied it.</summary>
    Denied = 2,

    /// <summary>The request was cancelled while it was open.</summary>
    Cancelled = 3,

    /// <summary>What was asked for was done (<see cref="EvidenceDispositionOutcome"/>).</summary>
    CarriedOut = 4,
}

/// <summary>
/// An item on a request (roadmap 1.11, D14). Never deleted: it ends once, by being carried out, removed, denied or cancelled, and is kept with
/// who ended it. An item open on one request is not taken by another (a filtered unique index).
/// </summary>
public sealed class EvidenceDispositionItem : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid EvidenceDispositionRequestId { get; private set; }
    public Guid EvidenceItemId { get; private set; }

    public DateTime AddedAtUtc { get; private set; }
    public Guid AddedByUserId { get; private set; }

    /// <summary>
    /// When what was signed off and approved about it here was last set aside by what happened to it (<see cref="EvidenceDispositionRequest.SetAside"/>),
    /// or null. Kept because a hold the records give has no time of its own.
    /// </summary>
    public DateTime? SetAsideAtUtc { get; private set; }

    public EvidenceDispositionItemState State { get; private set; }
    public DateTime? EndedAtUtc { get; private set; }
    public Guid? EndedByUserId { get; private set; }
    public string? EndedByName { get; private set; }

    private EvidenceDispositionItem() { } // EF Core materialization

    internal static EvidenceDispositionItem Create(EvidenceDispositionRequest request, Guid evidenceItemId, EvidencePerson by, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        JurisdictionId = request.JurisdictionId,
        AgencyId = request.AgencyId,
        EvidenceDispositionRequestId = request.Id,
        EvidenceItemId = evidenceItemId,
        AddedAtUtc = nowUtc,
        AddedByUserId = by.UserId,
    };

    internal void SetAside(DateTime nowUtc)
    {
        if (State != EvidenceDispositionItemState.Open)
            throw new InvalidOperationException("An item that left a request is kept as it was.");
        SetAsideAtUtc = nowUtc;
    }

    internal void End(EvidenceDispositionItemState state, EvidencePerson by, DateTime nowUtc)
    {
        if (State != EvidenceDispositionItemState.Open)
            throw new InvalidOperationException("An item's place on a request ends once.");
        State = state;
        EndedAtUtc = nowUtc;
        EndedByUserId = by.UserId;
        EndedByName = by.Name;
    }
}

/// <summary>
/// A sign-off of one item (roadmap 1.11, D14 and D15): the case officer's own, or the prosecutor's as someone recorded it from their
/// document. Inserted once and never changed (D6). Whether it stands is <see cref="EvidenceDispositionRequest.Stands(EvidenceDispositionSignOff)"/>'s:
/// one set aside is given again, as another row.
/// </summary>
public sealed class EvidenceDispositionSignOff : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid EvidenceDispositionRequestId { get; private set; }
    public Guid EvidenceItemId { get; private set; }
    public int TermsVersion { get; private set; }
    public EvidenceSignOffKind Kind { get; private set; }

    /// <summary>A supervisor gave it because the case officer has left the agency (D15).</summary>
    public bool ForOfficerWhoLeft { get; private set; }

    public string? ProsecutorName { get; private set; }
    public string? ProsecutorOffice { get; private set; }

    /// <summary>The day the prosecutor signed, as their document says.</summary>
    public DateOnly? SignedOn { get; private set; }
    public string? DocumentReference { get; private set; }

    /// <summary>The document says what the state's law asks of the prosecutor for the ground the request names.</summary>
    public bool AttestsGround { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }

    /// <summary>The case officer who gave it, or whoever recorded the prosecutor's.</summary>
    public Guid RecordedByUserId { get; private set; }
    public string RecordedByName { get; private set; } = string.Empty;

    private EvidenceDispositionSignOff() { } // EF Core materialization

    internal static EvidenceDispositionSignOff Create(EvidenceDispositionRequest request, Guid evidenceItemId, EvidenceSignOffKind kind,
        bool forOfficerWhoLeft, EvidenceProsecutorSignOff? prosecutor, EvidencePerson by, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        JurisdictionId = request.JurisdictionId,
        AgencyId = request.AgencyId,
        EvidenceDispositionRequestId = request.Id,
        EvidenceItemId = evidenceItemId,
        TermsVersion = request.TermsVersion,
        Kind = kind,
        ForOfficerWhoLeft = forOfficerWhoLeft,
        ProsecutorName = prosecutor?.ProsecutorName?.Trim(),
        ProsecutorOffice = prosecutor?.ProsecutorOffice?.Trim(),
        SignedOn = prosecutor?.SignedOn,
        DocumentReference = prosecutor?.DocumentReference?.Trim(),
        AttestsGround = prosecutor?.AttestsGround ?? false,
        RecordedAtUtc = nowUtc,
        RecordedByUserId = by.UserId,
        RecordedByName = by.Name,
    };
}

/// <summary>
/// An approver's decision on one item (roadmap 1.11, D14). It names the version of the terms it is on, so it says what was approved, and is
/// made again only once the last one was set aside. Inserted once and never changed (D6). A denial stays on file, and is shown when the item is
/// asked for again.
/// </summary>
public sealed class EvidenceDispositionDecision : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid EvidenceDispositionRequestId { get; private set; }
    public Guid EvidenceItemId { get; private set; }
    public int TermsVersion { get; private set; }
    public bool Approved { get; private set; }

    /// <summary>Why: required for a denial.</summary>
    public string? Note { get; private set; }

    public DateTime DecidedAtUtc { get; private set; }
    public Guid DecidedByUserId { get; private set; }
    public string DecidedByName { get; private set; } = string.Empty;

    private EvidenceDispositionDecision() { } // EF Core materialization

    internal static EvidenceDispositionDecision Create(EvidenceDispositionRequest request, Guid evidenceItemId, bool approved, string? note,
        EvidencePerson by, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        JurisdictionId = request.JurisdictionId,
        AgencyId = request.AgencyId,
        EvidenceDispositionRequestId = request.Id,
        EvidenceItemId = evidenceItemId,
        TermsVersion = request.TermsVersion,
        Approved = approved,
        Note = note,
        DecidedAtUtc = nowUtc,
        DecidedByUserId = by.UserId,
        DecidedByName = by.Name,
    };
}

/// <summary>
/// What became of one item of a request (roadmap 1.11, D14 and D15): who carried out what was approved, by which event of its chain, and for a
/// destruction with a witness when they confirmed it. Made once the disposition has taken effect, inserted once and never changed (D6).
/// </summary>
public sealed class EvidenceDispositionOutcome : IMultiTenant, IAgencyOwned
{
    public Guid Id { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid EvidenceDispositionRequestId { get; private set; }
    public Guid EvidenceItemId { get; private set; }

    /// <summary>The version of the terms that was approved and carried out.</summary>
    public int TermsVersion { get; private set; }

    /// <summary>The event of the item's chain that carries it out.</summary>
    public Guid EvidenceCustodyEventId { get; private set; }

    /// <summary>When it was done, as that event says.</summary>
    public DateTime CarriedOutAtUtc { get; private set; }
    public Guid CarriedOutByUserId { get; private set; }
    public string CarriedOutByName { get; private set; } = string.Empty;

    /// <summary>The second person at a destruction, and when they confirmed it in their own session.</summary>
    public Guid? WitnessUserId { get; private set; }
    public string? WitnessName { get; private set; }
    public DateTime? WitnessConfirmedAtUtc { get; private set; }

    public DateTime RecordedAtUtc { get; private set; }

    private EvidenceDispositionOutcome() { } // EF Core materialization

    internal static EvidenceDispositionOutcome Create(EvidenceDispositionRequest request, EvidenceCustodyEvent act,
        EvidenceCustodyEvent? witnessConfirmed, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        JurisdictionId = request.JurisdictionId,
        AgencyId = request.AgencyId,
        EvidenceDispositionRequestId = request.Id,
        EvidenceItemId = act.EvidenceItemId,
        TermsVersion = request.TermsVersion,
        EvidenceCustodyEventId = act.Id,
        CarriedOutAtUtc = act.OccurredAtUtc,
        CarriedOutByUserId = act.RecordedByUserId,
        CarriedOutByName = act.RecordedByName,
        WitnessUserId = act.WitnessUserId,
        WitnessName = act.WitnessName,
        WitnessConfirmedAtUtc = witnessConfirmed?.OccurredAtUtc,
        RecordedAtUtc = nowUtc,
    };
}

/// <summary>One item's act on a request (<see cref="EvidenceDispositionRequest.CarryOut"/>), with what the rules say of the item now.</summary>
/// <param name="Act">The event that carries it out (<see cref="EvidenceItem.CarryOut"/>).</param>
/// <param name="WitnessConfirmed">For a destruction with a witness, their confirmation; none yet when it is only recorded.</param>
/// <param name="People">Who handled, signed off and freed the item, on any request.</param>
/// <param name="On">The agency's date of the act, which the law's days are counted to.</param>
public sealed record EvidenceCarriedOut(
    EvidenceCustodyEvent Act, EvidenceCustodyEvent? WitnessConfirmed, EvidenceDispositionVerdict Verdict, EvidenceItemPeople People, DateOnly On)
{
    /// <summary>The act as <see cref="EvidenceDispositionRequest.CarryOutProblems"/> is asked about it.</summary>
    public EvidenceCarryOutAct Asked => new(Act.RecordedByUserId, Act.WitnessUserId, Act.OccurredAtUtc, On, Act.Attested);
}

/// <summary>An act that carries an item out, as it is asked about (<see cref="EvidenceDispositionRequest.CarryOutProblems"/>).</summary>
/// <param name="By">Who does it; at a witness's confirmation, who recorded it.</param>
/// <param name="Witness">The second person at a destruction, or null.</param>
/// <param name="AtUtc">When it was done.</param>
/// <param name="On">The agency's date then, which the law's days are counted to.</param>
/// <param name="Attested">What whoever does it says is so.</param>
public sealed record EvidenceCarryOutAct(
    Guid By, Guid? Witness, DateTime AtUtc, DateOnly On, IReadOnlyCollection<EvidenceAttestation> Attested);
