using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Entities.Evidence;

/// <summary>Where a disposition request stands. Stored by name; PR 5a's second part adds the one carried out.</summary>
public enum EvidenceDispositionStatus
{
    /// <summary>Waiting for sign-offs or a decision on at least one item.</summary>
    Requested = 0,

    /// <summary>Every item still on it is approved.</summary>
    Approved = 1,

    /// <summary>Every item decided was denied, so nothing is left on it.</summary>
    Denied = 2,
    Cancelled = 3,
}

/// <summary>
/// A request to end the custody of evidence in one way, or to keep it (roadmap 1.11, D14 to D16): asked for, signed off, then approved or
/// denied for each item by someone who had no part in it. It never moves an item itself: carrying an approval out is a custody act of its
/// own, checked again then (PR 5a's second part). Never deleted.
/// </summary>
/// <remarks>
/// <para>
/// <b>What an approval covers.</b> The kind never changes. The rest of what is asked for is a row of its own for each version
/// (<see cref="EvidenceDispositionTermsVersion"/>), and a sign-off and a decision name the version they are about. A change makes a new
/// version, so whatever was signed or approved before it no longer stands, and the request waits again. An act names the version its
/// caller read, and is refused when another has come since: nobody approves terms they have not seen.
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

    private readonly List<EvidenceDispositionTermsVersion> _termsVersions = [];
    private readonly List<EvidenceDispositionItem> _items = [];
    private readonly List<EvidenceDispositionSignOff> _signOffs = [];
    private readonly List<EvidenceDispositionDecision> _decisions = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The number users see.</summary>
    public long RecordNumber { get; private set; }

    public EvidenceDispositionKind Kind { get; private set; }
    public EvidenceDispositionStatus Status { get; private set; }

    /// <summary>The version of the terms in force: sign-offs and decisions on an earlier one are set aside.</summary>
    public int TermsVersion { get; private set; }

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

    /// <summary>What is asked for now.</summary>
    public EvidenceDispositionTerms Terms => _termsVersions.Single(t => t.Version == TermsVersion).Terms;

    public bool IsClosed => Status is EvidenceDispositionStatus.Denied or EvidenceDispositionStatus.Cancelled;

    /// <summary>The items still on the request, in the order they were put on it.</summary>
    public IReadOnlyList<Guid> OpenItemIds => _items.Where(i => i.State == EvidenceDispositionItemState.Open).Select(i => i.EvidenceItemId).ToList();

    private EvidenceDispositionRequest() { } // EF Core materialization: must not raise events.

    /// <summary>
    /// Asks for a disposition of <paramref name="itemIds"/>. The caller has checked each item against the rules
    /// (<see cref="EvidenceDispositionRules"/>) and that none is open on another request.
    /// </summary>
    /// <param name="today">The agency's date now.</param>
    public static EvidenceDispositionRequest Open(Guid jurisdictionId, Guid agencyId, EvidenceDispositionKind kind,
        IReadOnlyCollection<Guid> itemIds, EvidenceDispositionTerms terms, EvidencePerson by, DateTime nowUtc, DateOnly today)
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
        request.SetTerms(terms, by, nowUtc, today);
        request.Put(itemIds, by, nowUtc);
        request.Record(EvidenceDispositionChanges.Requested, request.OpenItemIds);
        return request;
    }

    /// <summary>
    /// Changes what is asked for: a new version of the terms, which sets every sign-off and decision aside and returns the request to
    /// <see cref="EvidenceDispositionStatus.Requested"/>. The same terms again change nothing.
    /// </summary>
    /// <returns>Whether anything changed.</returns>
    public bool ChangeTerms(int readVersion, EvidenceDispositionTerms terms, EvidencePerson by, DateTime nowUtc, DateOnly today)
    {
        RequireOpen(readVersion);
        RequirePerson(by);
        if (terms.Trimmed() == Terms)
            return false;
        SetTerms(terms, by, nowUtc, today);
        Status = EvidenceDispositionStatus.Requested;
        Record(EvidenceDispositionChanges.TermsChanged, OpenItemIds);
        return true;
    }

    /// <summary>Puts more items on the request: refused once anyone signed off or decided any of it, set aside since or not (D14).</summary>
    public void AddItems(int readVersion, IReadOnlyCollection<Guid> itemIds, EvidencePerson by, DateTime nowUtc)
    {
        RequireOpen(readVersion);
        RequirePerson(by);
        if (_signOffs.Count > 0 || _decisions.Count > 0)
            throw new DomainException(ItemsFixedCode, "Items cannot be added once anyone has signed off or decided. Make another request for them.");
        Put(itemIds, by, nowUtc);
        Record(EvidenceDispositionChanges.ItemsAdded, itemIds.ToList());
    }

    /// <summary>Takes items off the request, at any step. The last one is not taken off: the request is cancelled instead.</summary>
    public void RemoveItems(IReadOnlyCollection<Guid> itemIds, EvidencePerson by, DateTime nowUtc)
    {
        RequireOpen();
        RequirePerson(by);
        var items = Named(itemIds);
        if (items.Count == OpenItemIds.Count)
            throw new DomainException(ItemCode, "Nothing would be left on the request. Cancel it instead.");
        foreach (var item in items)
            item.End(EvidenceDispositionItemState.Removed, by, nowUtc);
        Settle();
        Record(EvidenceDispositionChanges.ItemsRemoved, itemIds.ToList());
    }

    /// <summary>
    /// The case officer signs items off in their own session (D15). The caller has checked that <paramref name="by"/> is the case officer of
    /// each, or may stand in for one who left.
    /// </summary>
    public void SignOffAsCaseOfficer(int readVersion, IReadOnlyDictionary<Guid, bool> itemsForOfficerWhoLeft, EvidencePerson by, DateTime nowUtc)
    {
        RequireOpen(readVersion);
        RequirePerson(by);
        foreach (var item in Named(itemsForOfficerWhoLeft.Keys.ToList()))
            SignOff(item.EvidenceItemId, EvidenceSignOffKind.CaseOfficer, itemsForOfficerWhoLeft[item.EvidenceItemId], null, by, nowUtc);
        Record(EvidenceDispositionChanges.CaseOfficerSignedOff, itemsForOfficerWhoLeft.Keys.ToList());
    }

    /// <summary>
    /// Records that the prosecutor signed items off, by the document they sent. Never recorded by someone who asked for the items'
    /// disposition (D15); whoever records it may not carry the disposition out either, which is checked then.
    /// </summary>
    public void RecordProsecutorSignOff(int readVersion, IReadOnlyCollection<Guid> itemIds, EvidenceProsecutorSignOff prosecutor,
        EvidencePerson by, DateTime nowUtc, DateOnly today)
    {
        RequireOpen(readVersion);
        RequirePerson(by);
        if (prosecutor.Problem(today) is { } problem)
            throw new DomainException("evidence.disposition.prosecutor", problem.Message);
        foreach (var item in Named(itemIds))
        {
            if (AskedBy(item.EvidenceItemId).Contains(by.UserId))
                throw new DomainException(EvidenceDispositionCodes.SeparationOfDuties,
                    "You asked for this disposition, so someone else records the prosecutor's sign-off.");
            SignOff(item.EvidenceItemId, EvidenceSignOffKind.Prosecutor, forOfficerWhoLeft: false, prosecutor, by, nowUtc);
        }
        Record(EvidenceDispositionChanges.ProsecutorSignOffRecorded, itemIds.ToList());
    }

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
        if (StandingDecision(itemId) is not null)
            problems.Add(new EvidenceDispositionProblem(DecidedCode, "The item is already approved on these terms."));
        if (!approve)
            return problems;
        problems.AddRange(verdict.Problems);
        var missing = verdict.SignOffs.Where(k => !StandingSignOffs(itemId).Contains(k)).Order().ToList();
        if (missing.Count > 0)
            problems.Add(new EvidenceDispositionProblem(EvidenceDispositionCodes.SignOffRequired,
                $"The item still needs {string.Join(" and ", missing.Select(k => k == EvidenceSignOffKind.CaseOfficer ? "the case officer's sign-off" : "the prosecutor's sign-off"))}."));
        return problems;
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

    /// <summary>Cancels the request, with the reason. What was signed and decided on it stays on file.</summary>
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
        Status = EvidenceDispositionStatus.Cancelled;
        foreach (var item in open)
            item.End(EvidenceDispositionItemState.Cancelled, by, nowUtc);
        Record(EvidenceDispositionChanges.Cancelled, open.Select(i => i.EvidenceItemId).ToList());
    }

    /// <summary>
    /// Who asked for an item's disposition: whoever opened the request, set any version of its terms, or put the item on it. A version replaced
    /// since counts too, or two people could write each other's terms and approve them.
    /// </summary>
    public IReadOnlySet<Guid> AskedBy(Guid itemId) => _termsVersions.Select(t => t.RecordedByUserId)
        .Concat(_items.Where(i => i.EvidenceItemId == itemId).Select(i => i.AddedByUserId))
        .Append(RequestedByUserId)
        .ToHashSet();

    /// <summary>The sign-offs an item has on the terms in force.</summary>
    public IReadOnlySet<EvidenceSignOffKind> StandingSignOffs(Guid itemId) =>
        _signOffs.Where(s => s.EvidenceItemId == itemId && s.TermsVersion == TermsVersion).Select(s => s.Kind).ToHashSet();

    /// <summary>The approval an item has on the terms in force, or null. A denied item is no longer on the request.</summary>
    public EvidenceDispositionDecision? StandingDecision(Guid itemId) =>
        _decisions.SingleOrDefault(d => d.EvidenceItemId == itemId && d.TermsVersion == TermsVersion);

    private void SetTerms(EvidenceDispositionTerms terms, EvidencePerson by, DateTime nowUtc, DateOnly today)
    {
        if (terms.ProblemFor(Kind, today) is { } problem)
            throw new DomainException(TermsCode, problem.Message);
        TermsVersion++;
        _termsVersions.Add(EvidenceDispositionTermsVersion.Create(this, TermsVersion, terms.Trimmed(), by, nowUtc));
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
        if (StandingSignOffs(itemId).Contains(kind))
            throw new DomainException(SignedOffCode, "The item already has this sign-off.");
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

    /// <summary>The status the items left give: denied when none is, approved when each is, and else as it waits.</summary>
    private void Settle()
    {
        var open = OpenItemIds;
        Status = open.Count == 0 ? EvidenceDispositionStatus.Denied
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

    private static void RequirePerson(EvidencePerson by)
    {
        if (by.UserId == Guid.Empty)
            throw new UnauthorizedAccessException("Sign in to work on a disposition request.");
    }

    private void Record(string change, IReadOnlyList<Guid> itemIds) => AddDomainEvent(new EvidenceDispositionChangedDomainEvent(
        Id, JurisdictionId, AgencyId, change, Kind.ToString(), TermsVersion, itemIds));
}
