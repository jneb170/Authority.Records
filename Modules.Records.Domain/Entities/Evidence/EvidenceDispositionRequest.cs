using System.Globalization;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>Where a disposition request stands. Stored by name.</summary>
public enum EvidenceDispositionStatus
{
    /// <summary>Waiting for sign-offs or a decision on at least one item.</summary>
    Requested = 0,

    /// <summary>Every item still on it is approved. Others may have been carried out already.</summary>
    Approved = 1,

    /// <summary>Every item decided was denied, so nothing is left on it.</summary>
    Denied = 2,

    /// <summary>Cancelled before any item was carried out.</summary>
    Cancelled = 3,

    /// <summary>
    /// Nothing is left on it, and at least one item was carried out. The rest may have been taken off, denied or cancelled: each item says.
    /// </summary>
    Completed = 4,
}

/// <summary>
/// A request to end the custody of evidence in one way, or to keep it (roadmap 1.11, D14 to D16): asked for, signed off, then approved or
/// denied for each item by someone who had no part in it, and carried out. It never moves an item itself: carrying an approval out is a custody
/// act of the item (<see cref="EvidenceItem.CarryOut"/>), checked again then (<see cref="CarryOut"/>). Never deleted.
/// </summary>
/// <remarks>
/// <para>
/// <b>What an approval covers.</b> The kind never changes. The rest of what is asked for is a row of its own for each version
/// (<see cref="EvidenceDispositionTermsVersion"/>), and a sign-off and a decision name the version they are about. A change makes a new
/// version, so whatever was signed or approved before it no longer stands, and the request waits again: whom a return goes back to included,
/// but not a merge of their name records (<see cref="MoveRecipient"/>). An act names the version its
/// caller read, and is refused when another has come since: nobody approves terms they have not seen. Once an item has been carried out the
/// terms are fixed: they say what was done.
/// </para>
/// <para>
/// <b>What happens to the item sets them aside too</b> (<see cref="SetAside"/>): a hold that begins, though it ends again, another class or
/// custody reason, or a missing item found. It was signed off and approved as things stood before, so it is asked again.
/// </para>
/// <para>
/// <b>Separation of duties</b> (<see cref="EvidenceSeparation"/>) is checked here, for each item, on user ids alone. Whoever may not approve
/// an item may not deny it either; they can cancel the request.
/// </para>
/// <para>
/// Every act raises an event, which moves the row version: of two at once, one wins and the other reads again.
/// </para>
/// </remarks>
public sealed class EvidenceDispositionRequest : AggregateRoot, IMultiTenant, IAgencyOwned
{
    /// <summary>The most items one request takes (D14).</summary>
    public const int MaxItems = 500;

    public const int NoteMaxLength = EvidenceHold.NoteMaxLength;

    public const string ClosedCode = "evidence.disposition.closed";
    public const string ItemCode = "evidence.disposition.item";
    public const string ItemsFixedCode = "evidence.disposition.items-fixed";
    public const string DecidedCode = "evidence.disposition.decided";
    public const string SignedOffCode = "evidence.disposition.signed-off";
    public const string NoteCode = "evidence.disposition.note";
    public const string TermsCode = "evidence.disposition.terms";
    public const string TermsFixedCode = "evidence.disposition.terms-fixed";
    public const string NotApprovedCode = "evidence.disposition.not-approved";
    public const string BeforeApprovalCode = "evidence.disposition.before-approval";
    public const string RecipientCode = "evidence.disposition.recipient";

    private readonly List<EvidenceDispositionTermsVersion> _termsVersions = [];
    private readonly List<EvidenceDispositionItem> _items = [];
    private readonly List<EvidenceDispositionSignOff> _signOffs = [];
    private readonly List<EvidenceDispositionDecision> _decisions = [];
    private readonly List<EvidenceDispositionOutcome> _outcomes = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The number users see.</summary>
    public long RecordNumber { get; private set; }

    public EvidenceDispositionKind Kind { get; private set; }
    public EvidenceDispositionStatus Status { get; private set; }

    /// <summary>The version of the terms in force: sign-offs and decisions on an earlier one are set aside.</summary>
    public int TermsVersion { get; private set; }

    /// <summary>
    /// Whom a return gives the items back to (D17), by their name record as it is now: null for any other kind. A column of its own, as the terms'
    /// rows never change and a merge of names moves this (<see cref="MoveRecipient"/>).
    /// </summary>
    public Guid? RecipientNameId { get; private set; }

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByName { get; private set; } = string.Empty;
    public DateTime RequestedAtUtc { get; private set; }

    public DateTime? CancelledAtUtc { get; private set; }
    public Guid? CancelledByUserId { get; private set; }
    public string? CancelledByName { get; private set; }
    public string? CancelReason { get; private set; }

    public IReadOnlyCollection<EvidenceDispositionTermsVersion> TermsVersions => _termsVersions.AsReadOnly();
    public IReadOnlyCollection<EvidenceDispositionItem> Items => _items.AsReadOnly();
    public IReadOnlyCollection<EvidenceDispositionSignOff> SignOffs => _signOffs.AsReadOnly();
    public IReadOnlyCollection<EvidenceDispositionDecision> Decisions => _decisions.AsReadOnly();
    public IReadOnlyCollection<EvidenceDispositionOutcome> Outcomes => _outcomes.AsReadOnly();

    /// <summary>What is asked for now, with the recipient by the record they have now.</summary>
    public EvidenceDispositionTerms Terms => TermsInForce.Terms with { RecipientNameId = RecipientNameId };

    /// <summary>The version of the terms in force, as it was set.</summary>
    public EvidenceDispositionTermsVersion TermsInForce => _termsVersions.Single(t => t.Version == TermsVersion);

    public bool IsClosed => Status is EvidenceDispositionStatus.Denied or EvidenceDispositionStatus.Cancelled or EvidenceDispositionStatus.Completed;

    private bool AnyCarriedOut => _items.Any(i => i.State == EvidenceDispositionItemState.CarriedOut);

    /// <summary>The items still on the request, in the order they were put on it.</summary>
    public IReadOnlyList<Guid> OpenItemIds => _items.Where(i => i.State == EvidenceDispositionItemState.Open).Select(i => i.EvidenceItemId).ToList();

    private EvidenceDispositionRequest() { } // EF Core materialization: must not raise events.

    /// <summary>
    /// Asks for a disposition of <paramref name="itemIds"/>. The caller has checked each item against the rules
    /// (<see cref="EvidenceDispositionRules"/>) and that none is open on another request.
    /// </summary>
    /// <param name="today">The agency's date now.</param>
    /// <param name="recipientName">The name on the record of whom a return goes back to.</param>
    public static EvidenceDispositionRequest Open(Guid jurisdictionId, Guid agencyId, EvidenceDispositionKind kind,
        IReadOnlyCollection<Guid> itemIds, EvidenceDispositionTerms terms, EvidencePerson by, DateTime nowUtc, DateOnly today, string? recipientName = null)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty)
            throw new ArgumentException("A disposition request belongs to an agency.");
        if (!Enum.IsDefined(kind))
            throw new DomainException(TermsCode, "Choose what should happen to the items.");
        RequirePerson(by);
        var request = new EvidenceDispositionRequest
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            Kind = kind,
            Status = EvidenceDispositionStatus.Requested,
            RequestedByUserId = by.UserId,
            RequestedByName = by.Name,
            RequestedAtUtc = nowUtc,
        };
        request.SetTerms(terms, recipientName, relinkReason: null, by, nowUtc, today);
        request.Put(itemIds, by, nowUtc);
        request.Record(EvidenceDispositionChanges.Requested, request.OpenItemIds);
        return request;
    }

    /// <summary>
    /// Changes what is asked for: a new version of the terms, which sets every sign-off and decision aside and returns the request to
    /// <see cref="EvidenceDispositionStatus.Requested"/>. The same terms again change nothing.
    /// </summary>
    /// <param name="recipientName">The name on the record of whom a return goes back to.</param>
    /// <returns>Whether anything changed.</returns>
    public bool ChangeTerms(int readVersion, EvidenceDispositionTerms terms, EvidencePerson by, DateTime nowUtc, DateOnly today, string? recipientName = null)
    {
        RequireChangeable(readVersion);
        RequirePerson(by);
        if (terms.Trimmed() == Terms)
            return false;
        SetTerms(terms, recipientName, relinkReason: null, by, nowUtc, today);
        Status = EvidenceDispositionStatus.Requested;
        Record(EvidenceDispositionChanges.TermsChanged, OpenItemIds);
        return true;
    }

    /// <summary>
    /// Corrects whom a return goes back to from the name index (D17): another person or organization, so it is a change of the terms like any
    /// other, and what was signed off and approved is asked again.
    /// </summary>
    /// <param name="from">The recipient as the caller saw them.</param>
    /// <param name="reason">Why: kept with the new version of the terms.</param>
    public void RelinkRecipient(Guid from, Guid to, string recipientName, string? reason, EvidencePerson by, DateTime nowUtc, DateOnly today)
    {
        RequireChangeable(TermsVersion);
        RequirePerson(by);
        if (RecipientNameId is null || RecipientNameId != from)
            throw new DomainException(RecipientCode, "The items no longer go back to that person or organization. Read the request again.");
        if (from == to)
            throw new DomainException(RecipientCode, "The items already go back to that person or organization.");
        var why = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (why?.Length > EvidenceDispositionTerms.ReasonMaxLength)
            throw new DomainException(RecipientCode, $"The reason cannot be longer than {EvidenceDispositionTerms.ReasonMaxLength} characters.");
        SetTerms(Terms with { RecipientNameId = to }, recipientName, why, by, nowUtc, today);
        Status = EvidenceDispositionStatus.Requested;
        Record(EvidenceDispositionChanges.RecipientRelinked, OpenItemIds);
    }

    /// <summary>
    /// The recipient's record was merged into another (D17): the request follows, closed or not, and nothing is set aside, as it is the same
    /// person or organization. The terms' rows keep the record and the name they were approved with.
    /// </summary>
    /// <returns>Whether the request named the retired record.</returns>
    public bool MoveRecipient(Guid retired, Guid survivor)
    {
        if (RecipientNameId != retired || retired == survivor)
            return false;
        RecipientNameId = survivor;
        Record(EvidenceDispositionChanges.RecipientMoved, []);
        return true;
    }

    /// <summary>
    /// The merge was undone: the request goes back to the restored record where that is whom its terms name, by that record or by one merged
    /// into it. Changed since the merge, to the survivor or to someone merged into the survivor too, it stays.
    /// </summary>
    /// <param name="mergedIntoRestored">The records merged into the restored one, at any link of the chain.</param>
    /// <returns>Whether it went back.</returns>
    public bool MoveRecipientBack(Guid survivor, Guid restored, IReadOnlySet<Guid> mergedIntoRestored) =>
        TermsInForce.RecipientNameId is { } named && (named == restored || mergedIntoRestored.Contains(named)) && MoveRecipient(survivor, restored);

    /// <summary>Puts more items on the request: refused once anyone signed off or decided any of it, set aside since or not (D14).</summary>
    public void AddItems(int readVersion, IReadOnlyCollection<Guid> itemIds, EvidencePerson by, DateTime nowUtc)
    {
        RequireChangeable(readVersion);
        RequirePerson(by);
        if (_signOffs.Count > 0 || _decisions.Count > 0)
            throw new DomainException(ItemsFixedCode, "Items cannot be added once anyone has signed off or decided. Make another request for them.");
        Put(itemIds, by, nowUtc);
        Record(EvidenceDispositionChanges.ItemsAdded, itemIds.ToList());
    }

    /// <summary>
    /// Takes items off the request, at any step. The last one is not taken off a request nothing of which was carried out: it is cancelled instead.
    /// </summary>
    public void RemoveItems(IReadOnlyCollection<Guid> itemIds, EvidencePerson by, DateTime nowUtc)
    {
        RequireOpen();
        RequirePerson(by);
        var items = Named(itemIds);
        if (items.Count == OpenItemIds.Count && !AnyCarriedOut)
            throw new DomainException(ItemCode, "Nothing would be left on the request. Cancel it instead.");
        foreach (var item in items)
            item.End(EvidenceDispositionItemState.Removed, by, nowUtc);
        Settle();
        Record(EvidenceDispositionChanges.ItemsRemoved, itemIds.ToList());
    }

    /// <summary>
    /// The case officer signs items off in their own session (D15). The caller has checked that <paramref name="by"/> is the case officer of
    /// each, or may stand in for one who left. Never by whoever approved the item, or they would hold both halves.
    /// </summary>
    public void SignOffAsCaseOfficer(int readVersion, IReadOnlyDictionary<Guid, bool> itemsForOfficerWhoLeft, EvidencePerson by, DateTime nowUtc)
    {
        RequireOpen(readVersion);
        RequirePerson(by);
        foreach (var item in Named(itemsForOfficerWhoLeft.Keys.ToList()))
            SignOff(item.EvidenceItemId, EvidenceSignOffKind.CaseOfficer, itemsForOfficerWhoLeft[item.EvidenceItemId], null, by, nowUtc);
        // Apart, so that the audit trail does not say that a case officer signed who had left.
        foreach (var signed in itemsForOfficerWhoLeft.GroupBy(i => i.Value, i => i.Key).OrderBy(g => g.Key))
            Record(signed.Key ? EvidenceDispositionChanges.SupervisorSignedOff : EvidenceDispositionChanges.CaseOfficerSignedOff, signed.ToList());
    }

    /// <summary>
    /// Records that the prosecutor signed items off, by the document they sent. Never recorded by someone who asked for the items'
    /// disposition (D15) or approved it; whoever records it may not carry the disposition out either, which is checked then. A document from
    /// before an item's sign-offs were set aside says nothing of what set them aside (<see cref="IsOldDocument"/>).
    /// </summary>
    /// <param name="dateOf">The agency's date at a time.</param>
    public void RecordProsecutorSignOff(int readVersion, IReadOnlyCollection<Guid> itemIds, EvidenceProsecutorSignOff prosecutor,
        EvidencePerson by, DateTime nowUtc, Func<DateTime, DateOnly> dateOf)
    {
        RequireOpen(readVersion);
        RequirePerson(by);
        if (prosecutor.Problem(dateOf(nowUtc)) is { } problem)
            throw new DomainException("evidence.disposition.prosecutor", problem.Message);
        foreach (var item in Named(itemIds))
        {
            if (AskedBy(item.EvidenceItemId).Contains(by.UserId))
                throw new DomainException(EvidenceDispositionCodes.SeparationOfDuties,
                    "You asked for this disposition, so someone else records the prosecutor's sign-off.");
            if (IsOldDocument(item.EvidenceItemId, prosecutor, dateOf))
                throw new DomainException(EvidenceDispositionCodes.OldDocument, OldDocumentMessage);
            SignOff(item.EvidenceItemId, EvidenceSignOffKind.Prosecutor, forOfficerWhoLeft: false, prosecutor, by, nowUtc);
        }
        Record(EvidenceDispositionChanges.ProsecutorSignOffRecorded, itemIds.ToList());
    }

    public const string OldDocumentMessage = "The prosecutor signed before the item was held, reclassified or found. Record a sign-off given since.";

    /// <summary>The prosecutor's document is dated before the day the item's sign-offs were set aside.</summary>
    public bool IsOldDocument(Guid itemId, EvidenceProsecutorSignOff prosecutor, Func<DateTime, DateOnly> dateOf) =>
        RowOf(itemId)?.SetAsideAtUtc is { } setAside && prosecutor.SignedOn < dateOf(setAside);

    /// <summary>The part <paramref name="userId"/> had in an item, which bars them from deciding it, or null (D15).</summary>
    public EvidenceSeparationRule? WhyNotDecider(Guid itemId, Guid userId, EvidenceItemPeople people)
    {
        var signedHere = _signOffs.Where(s => s.EvidenceItemId == itemId).Select(s => s.RecordedByUserId);
        return EvidenceSeparation.WhyNotDecider(userId, AskedBy(itemId), people with { SignedOffBy = people.SignedOffBy.Union(signedHere).ToHashSet() });
    }

    /// <summary>
    /// Why <paramref name="by"/> may not decide an item now, everything that stands in the way at once, or nothing. A denial is asked only who
    /// makes it: an item on hold can be denied.
    /// </summary>
    /// <param name="verdict">What the rules say of the item now.</param>
    /// <param name="people">Who handled, signed off and freed the item, on any request.</param>
    public IReadOnlyList<EvidenceDispositionProblem> DecisionProblems(Guid itemId, bool approve, EvidencePerson by,
        EvidenceDispositionVerdict verdict, EvidenceItemPeople people)
    {
        var problems = new List<EvidenceDispositionProblem>();
        if (WhyNotDecider(itemId, by.UserId, people) is { } rule)
            problems.Add(EvidenceSeparation.Refusal(rule));
        if (IsApproved(itemId, people))
            problems.Add(new EvidenceDispositionProblem(DecidedCode, "The item is already approved on these terms."));
        if (approve)
            problems.AddRange(RuleProblems(itemId, verdict));
        return problems;
    }

    /// <summary>What the rules have against the item's going now, and the sign-offs they still ask for.</summary>
    private IEnumerable<EvidenceDispositionProblem> RuleProblems(Guid itemId, EvidenceDispositionVerdict verdict)
    {
        var missing = MissingSignOffs(itemId, verdict);
        return missing.Count == 0
            ? verdict.Problems
            : verdict.Problems.Append(new EvidenceDispositionProblem(EvidenceDispositionCodes.SignOffRequired,
                $"The item still needs {string.Join(" and ", missing.Select(k => k == EvidenceSignOffKind.CaseOfficer ? "the case officer's sign-off" : "the prosecutor's sign-off"))}."
                + (missing.Contains(EvidenceSignOffKind.Prosecutor) && verdict.ProsecutorAttests is { } attests ? $" The prosecutor's document must say that {attests}." : string.Empty)));
    }

    /// <summary>
    /// Approves or denies items (D14). A denied item leaves the request, with the reason on file. Refused, for the first item it is wrong for,
    /// when <see cref="DecisionProblems"/> has anything to say.
    /// </summary>
    public void Decide(int readVersion, bool approve, IReadOnlyDictionary<Guid, (EvidenceDispositionVerdict Verdict, EvidenceItemPeople People)> items,
        string? note, EvidencePerson by, DateTime nowUtc)
    {
        RequireOpen(readVersion);
        RequirePerson(by);
        var words = EvidenceHoldText.Words(note, NoteCode, "note");
        if (!approve && words is null)
            throw new DomainException(NoteCode, $"Say why it is denied, in at least {EvidenceHold.NoteMinLength} characters.");
        foreach (var item in Named(items.Keys.ToList()))
        {
            var (verdict, people) = items[item.EvidenceItemId];
            if (DecisionProblems(item.EvidenceItemId, approve, by, verdict, people) is [var problem, ..])
                throw new DomainException(problem.Code, problem.Message);
            _decisions.Add(EvidenceDispositionDecision.Create(this, item.EvidenceItemId, approve, words, by, nowUtc));
            if (!approve)
                item.End(EvidenceDispositionItemState.Denied, by, nowUtc);
        }
        Settle();
        Record(approve ? EvidenceDispositionChanges.Approved : EvidenceDispositionChanges.Denied, items.Keys.ToList());
    }

    /// <summary>
    /// Why an item may not be carried out now, everything that stands in the way at once, or nothing (D14, D15): the rules as they are now, a
    /// sign-off they ask for, no approval that counts, or one given only after the act. Whoever approved the item, or recorded the prosecutor's
    /// sign-off on it, one set aside included, neither carries it out nor witnesses it. Whoever asked for it may do both.
    /// </summary>
    public IReadOnlyList<EvidenceDispositionProblem> CarryOutProblems(Guid itemId, EvidenceCarryOutAct act,
        EvidenceDispositionVerdict verdict, EvidenceItemPeople people)
    {
        var problems = new List<EvidenceDispositionProblem>();
        if (LetItGo(itemId, act.By))
            problems.Add(new EvidenceDispositionProblem(EvidenceDispositionCodes.SeparationOfDuties,
                "Whoever approved the item or recorded the prosecutor's sign-off on it does not carry it out."));
        if (act.Witness is { } second && LetItGo(itemId, second))
            problems.Add(new EvidenceDispositionProblem(EvidenceDispositionCodes.SeparationOfDuties,
                "Whoever approved the item or recorded the prosecutor's sign-off on it is not the witness."));
        problems.AddRange(RuleProblems(itemId, verdict));
        if (act.On < verdict.NotBefore)
            problems.Add(new EvidenceDispositionProblem(EvidenceDispositionCodes.State,
                $"The time the law gives before the item may go has not passed. The first day is {verdict.NotBefore.Value.ToString("d MMMM yyyy", CultureInfo.InvariantCulture)}."));
        foreach (var attestation in verdict.Attestations.Except(act.Attested).Order())
            problems.Add(new EvidenceDispositionProblem(EvidenceDispositionCodes.AttestationRequired, EvidenceAttestations.Asks(attestation)));
        if (!IsApproved(itemId, people))
            problems.Add(new EvidenceDispositionProblem(NotApprovedCode, "The item has no approval that counts now. It must be approved again."));
        // The event's time is kept to the millisecond, an approval's is not.
        else if (act.AtUtc.AddMilliseconds(1) <= StandingDecision(itemId)!.DecidedAtUtc)
            problems.Add(new EvidenceDispositionProblem(BeforeApprovalCode, "It cannot have been done before it was approved."));
        return problems;
    }

    /// <summary>They approved the item here or recorded a prosecutor's sign-off on it, whether or not that still counts.</summary>
    private bool LetItGo(Guid itemId, Guid userId) =>
        _decisions.Any(d => d.EvidenceItemId == itemId && d.Approved && d.DecidedByUserId == userId)
        || _signOffs.Any(s => s.EvidenceItemId == itemId && s.Kind == EvidenceSignOffKind.Prosecutor && s.RecordedByUserId == userId);

    /// <summary>
    /// Takes the events that carry items out (D14), each with its outcome, and ends the items' places here. A destruction whose witness has not
    /// confirmed it leaves the item on the request, for this to be called again with their confirmation. Refused, for the first item it is wrong
    /// for, when <see cref="CarryOutProblems"/> has anything to say.
    /// </summary>
    /// <param name="readVersion">The version of the terms the caller read; null at a witness's confirmation, who confirms what was done.</param>
    public void CarryOut(int? readVersion, IReadOnlyCollection<EvidenceCarriedOut> acts, DateTime nowUtc)
    {
        RequireOpen(readVersion);
        if (acts.Count == 0)
            throw new DomainException(ItemCode, "Name each item once.");
        var awaited = new List<Guid>();
        var done = new List<Guid>();
        foreach (var carriedOut in acts)
        {
            var (act, witnessConfirmed, verdict, people, _) = carriedOut;
            if (act.DispositionRequestId != Id || act.Kind != EvidenceDisposals.KindOf(Kind))
                throw new ArgumentException("The event does not carry this request out.", nameof(acts));
            if (witnessConfirmed is not null && (witnessConfirmed.Kind != EvidenceCustodyKind.WitnessConfirmed
                    || witnessConfirmed.RefersToEventId != act.Id || witnessConfirmed.RecordedByUserId != act.WitnessUserId))
                throw new ArgumentException("The confirmation is not the witness's of that event.", nameof(acts));
            var item = Named([act.EvidenceItemId]).Single();
            if (CarryOutProblems(item.EvidenceItemId, carriedOut.Asked, verdict, people) is [var problem, ..])
                throw new DomainException(problem.Code, problem.Message);
            if (act.WitnessUserId is not null && witnessConfirmed is null)
            {
                awaited.Add(item.EvidenceItemId);
                continue;
            }
            _outcomes.Add(EvidenceDispositionOutcome.Create(this, act, witnessConfirmed, nowUtc));
            item.End(EvidenceDispositionItemState.CarriedOut, act.RecordedBy, nowUtc);
            done.Add(item.EvidenceItemId);
        }
        Settle();
        if (awaited.Count > 0)
            Record(EvidenceDispositionChanges.WitnessAwaited, awaited);
        if (done.Count > 0)
            Record(EvidenceDispositionChanges.CarriedOut, done);
    }

    /// <summary>
    /// Cancels the request, with the reason. What was signed and decided on it stays on file, and so does what was carried out: a request in part
    /// carried out is then completed, and says who cancelled the rest.
    /// </summary>
    public void Cancel(string? reason, EvidencePerson by, DateTime nowUtc)
    {
        RequireOpen();
        RequirePerson(by);
        var open = _items.Where(i => i.State == EvidenceDispositionItemState.Open).ToList();
        CancelReason = EvidenceHoldText.Words(reason, NoteCode, "reason")
            ?? throw new DomainException(NoteCode, $"Say why it is cancelled, in at least {EvidenceHold.NoteMinLength} characters.");
        CancelledAtUtc = nowUtc;
        CancelledByUserId = by.UserId;
        CancelledByName = by.Name;
        Status = AnyCarriedOut ? EvidenceDispositionStatus.Completed : EvidenceDispositionStatus.Cancelled;
        foreach (var item in open)
            item.End(EvidenceDispositionItemState.Cancelled, by, nowUtc);
        Record(EvidenceDispositionChanges.Cancelled, open.Select(i => i.EvidenceItemId).ToList());
    }

    /// <summary>
    /// Who asked for an item's disposition on this request: whoever opened it, set any version of its terms, or put the item on it. A version
    /// replaced since counts too, or two people could write each other's terms and approve them. Having asked for the item on another request,
    /// denied or cancelled, is no part in this one.
    /// </summary>
    public IReadOnlySet<Guid> AskedBy(Guid itemId) => _termsVersions.Select(t => t.RecordedByUserId)
        .Concat(_items.Where(i => i.EvidenceItemId == itemId).Select(i => i.AddedByUserId))
        .Append(RequestedByUserId)
        .ToHashSet();

    /// <summary>
    /// Sets aside what was signed off and approved about an item still open here, because of what happened to it: a hold over it began, its
    /// class or the reason it is held for changed, or it was found after it was missing. The request waits again. Whoever saves such a change
    /// calls this in the same save, with the request's row version, so a sign-off or a decision at the same moment conflicts.
    /// </summary>
    /// <param name="item">The item's row, though the rest of the request was not read.</param>
    public void SetAside(EvidenceDispositionItem item, DateTime nowUtc)
    {
        if (item.EvidenceDispositionRequestId != Id)
            throw new ArgumentException("The item is on another request.", nameof(item));
        item.SetAside(nowUtc);
        if (Status == EvidenceDispositionStatus.Approved)
            Status = EvidenceDispositionStatus.Requested;
    }

    /// <summary>Whether a sign-off still counts: it is on the terms in force, and nothing has happened to the item since (<see cref="SetAside"/>).</summary>
    public bool Stands(EvidenceDispositionSignOff signOff) => Stands(signOff.EvidenceItemId, signOff.TermsVersion, signOff.RecordedAtUtc);

    /// <summary>Whether a decision still counts, as a sign-off does.</summary>
    public bool Stands(EvidenceDispositionDecision decision) => Stands(decision.EvidenceItemId, decision.TermsVersion, decision.DecidedAtUtc);

    private bool Stands(Guid itemId, int termsVersion, DateTime madeAtUtc) =>
        termsVersion == TermsVersion && !(madeAtUtc <= RowOf(itemId)?.SetAsideAtUtc);

    /// <summary>
    /// The sign-offs <paramref name="verdict"/> asks for that the item does not have, or no longer (<see cref="Stands(EvidenceDispositionSignOff)"/>).
    /// The prosecutor's is missing too while no document of theirs says what the law asks it to.
    /// </summary>
    public IReadOnlyList<EvidenceSignOffKind> MissingSignOffs(Guid itemId, EvidenceDispositionVerdict verdict) => verdict.SignOffs
        .Where(k => !HasSignOff(itemId, k, attesting: k == EvidenceSignOffKind.Prosecutor && verdict.ProsecutorAttests is not null)).Order().ToList();

    /// <summary>
    /// The last approval of an item that still counts, or null. A denied item is no longer on the request. Whether its approver may still be the
    /// one who approved it is <see cref="IsApproved"/>'s.
    /// </summary>
    public EvidenceDispositionDecision? StandingDecision(Guid itemId) =>
        _decisions.Where(d => d.EvidenceItemId == itemId && Stands(d)).MaxBy(d => d.DecidedAtUtc);

    /// <summary>
    /// The item has an approval that counts, by someone who has had no other part in it since (D15). Where they have, say by moving it, someone
    /// else decides it again.
    /// </summary>
    public bool IsApproved(Guid itemId, EvidenceItemPeople people) =>
        StandingDecision(itemId) is { } approval && WhyNotDecider(itemId, approval.DecidedByUserId, people) is null;

    /// <summary>The approval of the item that counts is this person's, who then signs nothing off on it (D15).</summary>
    public bool HasApproved(Guid itemId, Guid userId) => StandingDecision(itemId)?.DecidedByUserId == userId;

    private bool HasSignOff(Guid itemId, EvidenceSignOffKind kind, bool attesting) =>
        _signOffs.Any(s => s.EvidenceItemId == itemId && s.Kind == kind && (s.AttestsGround || !attesting) && Stands(s));

    /// <summary>The item's place on the request: the open one, else the last it had.</summary>
    private EvidenceDispositionItem? RowOf(Guid itemId) => _items.Where(i => i.EvidenceItemId == itemId)
        .MaxBy(i => (i.State == EvidenceDispositionItemState.Open, i.AddedAtUtc));

    private void SetTerms(EvidenceDispositionTerms terms, string? recipientName, string? relinkReason, EvidencePerson by, DateTime nowUtc, DateOnly today)
    {
        if (terms.ProblemFor(Kind, today) is { } problem)
            throw new DomainException(TermsCode, problem.Message);
        var name = string.IsNullOrWhiteSpace(recipientName) ? null : recipientName.Trim();
        if ((terms.RecipientNameId is null) != (name is null) || name?.Length > EvidenceDispositionTermsVersion.RecipientNameMaxLength)
            throw new ArgumentException("The name on the recipient's record goes with it.", nameof(recipientName));
        var kept = terms.Trimmed();
        // Moved by a merge since and not named again: the record they were named by, with its own name, so that undoing the merge finds them and
        // a change of something else never puts another name into the terms.
        if (TermsVersion > 0 && RecipientNameId is not null && kept.RecipientNameId == RecipientNameId && TermsInForce.RecipientNameId != RecipientNameId)
            (kept, name) = (kept with { RecipientNameId = TermsInForce.RecipientNameId }, TermsInForce.RecipientName);
        RecipientNameId = terms.RecipientNameId;
        TermsVersion++;
        _termsVersions.Add(EvidenceDispositionTermsVersion.Create(this, TermsVersion, kept, name, relinkReason, by, nowUtc));
    }

    private void Put(IReadOnlyCollection<Guid> itemIds, EvidencePerson by, DateTime nowUtc)
    {
        if (itemIds.Count == 0 || itemIds.Contains(Guid.Empty) || itemIds.Distinct().Count() != itemIds.Count)
            throw new DomainException(ItemCode, "Name each item once.");
        if (itemIds.Any(id => _items.Any(i => i.EvidenceItemId == id && i.State == EvidenceDispositionItemState.Open)))
            throw new DomainException(ItemCode, "An item named is already on this request.");
        if (OpenItemIds.Count + itemIds.Count > MaxItems)
            throw new DomainException(ItemCode, $"A request takes at most {MaxItems} items.");
        _items.AddRange(itemIds.Select(id => EvidenceDispositionItem.Create(this, id, by, nowUtc)));
    }

    private void SignOff(Guid itemId, EvidenceSignOffKind kind, bool forOfficerWhoLeft, EvidenceProsecutorSignOff? prosecutor, EvidencePerson by, DateTime nowUtc)
    {
        // A second document of the prosecutor's says what the first did not.
        if (HasSignOff(itemId, kind, attesting: prosecutor?.AttestsGround ?? false))
            throw new DomainException(SignedOffCode, "The item already has this sign-off.");
        if (HasApproved(itemId, by.UserId))
            throw new DomainException(EvidenceDispositionCodes.SeparationOfDuties, "You approved this item, so someone else signs it off.");
        _signOffs.Add(EvidenceDispositionSignOff.Create(this, itemId, kind, forOfficerWhoLeft, prosecutor, by, nowUtc));
    }

    /// <summary>The open items named, each of which must be on the request.</summary>
    private List<EvidenceDispositionItem> Named(IReadOnlyCollection<Guid> itemIds)
    {
        if (itemIds.Count == 0 || itemIds.Distinct().Count() != itemIds.Count)
            throw new DomainException(ItemCode, "Name each item once.");
        var items = _items.Where(i => i.State == EvidenceDispositionItemState.Open && itemIds.Contains(i.EvidenceItemId)).ToList();
        return items.Count == itemIds.Count ? items : throw new DomainException(ItemCode, "An item named is not on this request any more.");
    }

    /// <summary>
    /// The status the items left give: when there is none, completed if any was carried out and else denied; approved when each is, and else as
    /// it waits.
    /// </summary>
    private void Settle()
    {
        var open = OpenItemIds;
        Status = open.Count == 0 ? AnyCarriedOut ? EvidenceDispositionStatus.Completed : EvidenceDispositionStatus.Denied
            : open.All(id => StandingDecision(id) is not null) ? EvidenceDispositionStatus.Approved
            : EvidenceDispositionStatus.Requested;
    }

    /// <summary>
    /// Refuses an act on a closed request, and one whose caller read other terms than those in force. Every act here asks it; a handler asks
    /// it first as well, so that whoever read an old version is told so before anything about the items.
    /// </summary>
    public void RequireOpen(int? readVersion = null)
    {
        if (IsClosed)
            throw new DomainException(ClosedCode, "The request is closed. Make a new one.");
        if (readVersion is { } read && read != TermsVersion)
            throw new DomainException(EvidenceDispositionCodes.TermsChanged, "What is asked for changed since you read it. Read the request again.");
    }

    /// <summary>Refuses a change of what is asked for as <see cref="RequireOpen"/> does, and once any of it was carried out.</summary>
    public void RequireChangeable(int readVersion)
    {
        RequireOpen(readVersion);
        if (AnyCarriedOut)
            throw new DomainException(TermsFixedCode, "Part of the request was carried out, so what it asks for is fixed. Make another request for the rest.");
    }

    private static void RequirePerson(EvidencePerson by)
    {
        if (by.UserId == Guid.Empty)
            throw new UnauthorizedAccessException("Sign in to work on a disposition request.");
    }

    private void Record(string change, IReadOnlyList<Guid> itemIds) => AddDomainEvent(new EvidenceDispositionChangedDomainEvent(
        Id, JurisdictionId, AgencyId, change, Kind.ToString(), TermsVersion, itemIds));
}
