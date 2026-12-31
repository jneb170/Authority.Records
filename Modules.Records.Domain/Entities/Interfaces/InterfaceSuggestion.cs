using System.Text.Json;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>What a suggestion proposes (roadmap 1G.0, D13, D14). Stored by name; a new name is appended.</summary>
public enum InterfaceSuggestionKind
{
    /// <summary>
    /// A kind a later release stored, which this one does not know (automatic acceptance, A26). Never written: such a suggestion is left alone,
    /// and the queries leave it out by its stored text (<c>QueryFilterNames.KnownNames</c>).
    /// </summary>
    Unknown = 0,

    /// <summary>A report started from a call dispatch says needs one.</summary>
    NewReport = 1,

    /// <summary>A change to a report that took something from its call, which dispatch has corrected since.</summary>
    ReportChange,
}

/// <summary>Where a suggestion stands (D15, D16). Stored by name; a new name is appended.</summary>
public enum InterfaceSuggestionStatus
{
    Waiting = 0,

    /// <summary>
    /// A reviewer's accept is running. It ends in the save that makes the record (<see cref="Accepted"/>), or back in
    /// <see cref="Waiting"/>; one that ended in neither is free again after <see cref="InterfaceSuggestion.AcceptTimeout"/>.
    /// </summary>
    BeingAccepted,

    Accepted,
    Rejected,

    /// <summary>Accepted, then undone by a person (D16).</summary>
    Undone,

    /// <summary>What it proposed no longer holds: dispatch took it back, or the report no longer has what it took from the call.</summary>
    Withdrawn,

    /// <summary>A status a later release stored, which this one does not know (A26). Never written, and left alone as an unknown kind is.</summary>
    Unknown,
}

/// <summary>Why a reviewer rejected a suggestion (D15): a short list, so it can be counted, and no free text about a person.</summary>
public enum InterfaceSuggestionRejection
{
    /// <summary>A reason a later release stored, which this one does not know (A26): shown as "another reason", never chosen and never written.</summary>
    AnotherReason = 0,

    /// <summary>The call needs no report.</summary>
    NoReportNeeded = 1,

    /// <summary>A report of it was written already.</summary>
    AlreadyReported,

    /// <summary>The call is a duplicate of another call.</summary>
    DuplicateCall,

    /// <summary>The call is another agency's to report.</summary>
    OtherAgency,

    /// <summary>What the report says stands; dispatch's change is not taken.</summary>
    ReportStands,

    /// <summary>What dispatch sent is wrong.</summary>
    WrongInformation,
}

/// <summary>
/// Why an accept was refused, kept on the suggestion for the next reviewer (D15). A fixed list: the refusal's own message can
/// name a person or quote what was typed, and goes only to who made the request.
/// </summary>
public enum InterfaceSuggestionRefusal
{
    /// <summary>A refusal a later release stored, which this one does not know (A26): shown as "another reason" and never written.</summary>
    AnotherReason = 0,

    /// <summary>The reviewer may not make or change the report.</summary>
    NotPermitted = 1,

    /// <summary>Someone else is editing the report.</summary>
    Locked,

    /// <summary>The report waits for its supervisor's review.</summary>
    WaitingForReview,

    /// <summary>The report is approved: it takes an amendment first.</summary>
    NeedsAmendment,

    /// <summary>The report was changed while the reviewer looked at it.</summary>
    ChangedMeanwhile,

    /// <summary>A value was not one the report can hold.</summary>
    NotValid,

    /// <summary>The demo's limit on new records was reached.</summary>
    LimitReached,

    /// <summary>Another rule of the report's own refused it (it is closed, archived or voided).</summary>
    RuleRefused,
}

/// <summary>
/// Why the engine did not answer a suggestion it was asked to (D17): it made no draft of a call that needs a report, though the connection's
/// rule for drafts is on (<see cref="InterfaceConnectionAcceptance"/>), or did not make the change to a report, though its rule for
/// corrections is. The suggestion waits for a person. A fixed list, stored by name; a new name is appended.
/// </summary>
/// <remarks>
/// The release before PR 22 reads the stored name with a converter that fails on one it lacks, for the whole queue and for every later message of
/// the call. So a name added since <see cref="UploaderCannotChange"/> is never stored in the column that release reads: it goes to
/// <see cref="InterfaceSuggestion.LeftReason"/>, with <see cref="NotMade"/> in the old column (A26; <see cref="InterfaceSuggestion.Reason"/>).
/// </remarks>
public enum InterfaceNoDraftReason
{
    /// <summary>Dispatch named no officer the agency's codes match to an account.</summary>
    OfficerNotMatched = 1,

    /// <summary>The officer may not be named on a report nobody started: their account is off or has no name (an email is none), or may
    /// not write reports or see the call.</summary>
    OfficerCannotStart,

    /// <summary>A report of the call may be written already, or was, and was deleted or voided.</summary>
    ReportMayExist,

    /// <summary>The call is older than the agency has drafts made for (<c>InterfaceCallDraftDays</c>).</summary>
    CallTooOld,

    /// <summary>An error on our side, tried more than once.</summary>
    NotMade,

    /// <summary>For a change, dispatch corrected the address: a person chooses the place of the location index (D14).</summary>
    PlaceToChoose,

    /// <summary>For a change, someone was editing the report.</summary>
    ReportLocked,

    /// <summary>For a change, the report was waiting for its supervisor's review.</summary>
    ReportInReview,

    /// <summary>For a change, the report is approved, or was: what a supervisor approved changes only by a person's hand.</summary>
    ReportApproved,

    /// <summary>For a change, the report is closed or archived.</summary>
    ReportFinished,

    /// <summary>For a change, the report no longer says what it took from the call: someone has written something else.</summary>
    ReportDiffers,

    /// <summary>For a change, the report cannot hold what dispatch says (a time to come, or before the event began).</summary>
    ValueNotValid,

    /// <summary>For a change, a person rejected or undid an earlier one to the same report, or gave it another value than the last accepted one said.</summary>
    DecidedBefore,

    /// <summary>For a change, it came in a file whose uploader may not change the report themselves.</summary>
    UploaderCannotChange,

    // From here on: PR 22's, stored in LeftReason (see the remarks above).

    /// <summary>For a change, the report carries a restriction (juvenile, sensitive, internal): a person who may see it decides.</summary>
    ReportRestricted,

    /// <summary>For a change, the call, or another call the report is linked to, is one the agency's codes mark as about a child, or do not answer.</summary>
    CallAboutChild,

    /// <summary>For a change, the corrected time is further from the report's than the connection's rule lets through: more often a wrong date than a correction.</summary>
    LargeChange,

    /// <summary>For a change, the corrected call number is another call's, or another report's, of about the same time.</summary>
    NumberInUse,

    /// <summary>For a change, the report took three automatic corrections from its call in a day already: a value that keeps changing is not settled.</summary>
    CorrectedOften,

    /// <summary>For a new report, the connection started a draft for the same officer at the same address within half an hour: it may be the same event.</summary>
    CallMayRepeat,
}

/// <summary>Which reasons a release before PR 22 can read (<see cref="InterfaceNoDraftReason"/>).</summary>
public static class InterfaceNoDraftReasons
{
    /// <summary>True for a reason every release knows, which is stored in the old column; false for one of PR 22 or later.</summary>
    public static bool ReadByEveryRelease(InterfaceNoDraftReason reason) =>
        reason is >= InterfaceNoDraftReason.OfficerNotMatched and <= InterfaceNoDraftReason.UploaderCannotChange;

    /// <summary>
    /// The reason a stored name of the newer column stands for. One this release does not know, a later release's, reads as
    /// <see cref="InterfaceNoDraftReason.NotMade"/>: it says no more than that the engine left it.
    /// </summary>
    public static InterfaceNoDraftReason FromStoredName(string name) =>
        Enum.TryParse<InterfaceNoDraftReason>(name, ignoreCase: false, out var reason) && Enum.IsDefined(reason) && reason.ToString() == name
            ? reason
            : InterfaceNoDraftReason.NotMade;
}

/// <summary>
/// One value a suggestion proposes, in the message type's own field (<c>call-number</c>, <c>received-at</c>, <c>address</c>), as text
/// in the form a mapping makes it (a time is <c>yyyy-MM-ddTHH:mm:ssZ</c>).
/// </summary>
/// <param name="Value">What dispatch says now; null when it emptied the field.</param>
/// <param name="Earlier">For a change, what it said when the report took it; null for a new report, or when it said nothing.</param>
public sealed record InterfaceProposedValue(string Field, string? Value, string? Earlier = null);

/// <summary>
/// A suggestion (roadmap 1G.0 PR 5b, D13 to D17; <c>Documents/specs/1G.0-interface-engine.md</c>, "As built: PR 5b"): what a
/// message proposes for the agency's own records, and nothing else until it is accepted, as a rule by a person as themselves. Made by the inbound
/// worker in the message's own save; it changes no record. On a connection whose rule for its kind is on, the engine itself answers one where
/// it can do so cleanly (D17): a new report with its officer's draft (<see cref="AcceptAsDraft"/>), a change by writing it
/// (<see cref="AcceptAsChange"/>).
/// </summary>
/// <remarks>
/// <para>
/// It holds the proposed values in the message's own fields and no match against an index (D14): matches are found when a
/// reviewer opens it, under that reviewer's visibility. It is about a call, so it is shown to nobody who may not see the call,
/// and never holds the call's caller or remarks, nor says that they changed (D11).
/// </para>
/// <para>
/// One waits per call for a new report, and per call and report for a change: a newer message of the call refreshes the one that
/// waits, or withdraws it, instead of adding another. <see cref="Revision"/> moves with what it proposes, so an accept is of
/// what its reviewer read; the row version (<c>RowVersion</c>) lets one of two accepts, or an accept and a newer message, win.
/// </para>
/// </remarks>
public sealed class InterfaceSuggestion : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int KindMaxLength = 16;
    public const int StatusMaxLength = 16;
    public const int RejectionMaxLength = 24;
    public const int RefusalMaxLength = 24;
    public const int RecordTypeMaxLength = 32;
    public const int NoDraftReasonMaxLength = 24;
    public const int LeftReasonMaxLength = 40;

    /// <summary>How often the engine tries to make a draft, or a change, before it leaves the suggestion to a person.</summary>
    public const int MaxDraftTries = 3;

    /// <summary>
    /// How long a try to make a draft has before the next: a try that ended without an answer, its process stopped or an error on our
    /// side, is made again then.
    /// </summary>
    public static readonly TimeSpan DraftTryWait = TimeSpan.FromMinutes(1);

    /// <summary>The record type of <see cref="RecordId"/>: a report. An arrest or a citation comes with the messages about them.</summary>
    public const string IncidentRecordType = "Incident";

    /// <summary>How long an accept may take before another may be made: far longer than one takes, short enough to wait for.</summary>
    public static readonly TimeSpan AcceptTimeout = TimeSpan.FromMinutes(2);

    /// <summary>The refusal of an answer to a suggestion that has one.</summary>
    public const string AnsweredCode = "interface.suggestion.answered";

    /// <summary>The refusal while another accept of it runs.</summary>
    public const string BeingAcceptedCode = "interface.suggestion.being-accepted";

    /// <summary>The refusal of an answer to one that needs none any more: the report was started, deleted or voided another way.</summary>
    public const string SettledCode = "interface.suggestion.settled";

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }

    /// <summary>The message that says what it proposes: while it waits, the newest one that changed that, or that the connected system sent itself (<see cref="AskEngine"/>).</summary>
    public Guid MessageId { get; private set; }

    /// <summary>The call it is about. It goes when the call goes.</summary>
    public Guid CallId { get; private set; }

    public InterfaceSuggestionKind Kind { get; private set; }

    /// <summary>For a change, the record it is for; for a new report, the report accepting it made, null until then.</summary>
    public string? RecordType { get; private set; }
    public Guid? RecordId { get; private set; }

    public InterfaceSuggestionStatus Status { get; private set; }

    /// <summary>The proposed values, as JSON (<see cref="Proposed"/>).</summary>
    public string ProposedJson { get; private set; } = "[]";

    /// <summary>Which version of what it proposes this is, from 1. An answer names the one its reviewer read.</summary>
    public int Revision { get; private set; }

    public DateTime MadeUtc { get; private set; }

    /// <summary>When a newer message last changed what it proposes.</summary>
    public DateTime? RefreshedUtc { get; private set; }

    /// <summary>Whose accept is running, and since when.</summary>
    public Guid? ClaimedByUserId { get; private set; }
    public DateTime? ClaimedUtc { get; private set; }

    /// <summary>
    /// Who accepted or rejected it, and when; null for one withdrawn. Nobody accepted one the engine answered itself: it made a draft
    /// (<see cref="DraftedForUserId"/>) or changed the report.
    /// </summary>
    public Guid? AnsweredByUserId { get; private set; }
    public DateTime? AnsweredUtc { get; private set; }

    public InterfaceSuggestionRejection? Rejection { get; private set; }

    public Guid? UndoneByUserId { get; private set; }
    public DateTime? UndoneUtc { get; private set; }

    /// <summary>Why the last accept of what it now proposes was refused, whose it was and when (D15).</summary>
    public InterfaceSuggestionRefusal? LastRefusal { get; private set; }
    public Guid? LastRefusedByUserId { get; private set; }
    public DateTime? LastRefusedUtc { get; private set; }

    /// <summary>When the engine is to make the draft or the change of it, or try again (D17); null when it is not to.</summary>
    public DateTime? DraftDueUtc { get; private set; }

    /// <summary>
    /// Whether the message that last asked the engine was live traffic, which the connected system sent with its key, or came in a batch: a file a
    /// person uploaded, or messages processed again (roadmap 1G.0 PR 23, A16, A28): only live traffic is held to the limit within an hour. It can differ from who sent
    /// <see cref="MessageId"/>, where a file repeats what the system sent before it, or the other way round. Null where it was last asked
    /// by a release before PR 23: <see cref="MessageId"/> then says it.
    /// </summary>
    public bool? AskedLive { get; private set; }

    /// <summary>
    /// The batch it is of (A28, <see cref="InterfaceAcceptanceBatch"/>), by the message that last asked the engine; null for live traffic. The engine
    /// acts on it only once the batch is let through, or once a person confirmed it with the batch's count (<see cref="BatchConfirmedUtc"/>).
    /// </summary>
    public Guid? AcceptanceBatchId { get; private set; }

    /// <summary>When a person confirmed the count this one was in; null when nobody has. A newer message of the call clears it.</summary>
    public DateTime? BatchConfirmedUtc { get; private set; }

    /// <summary>How many times the engine has begun to, since it was last asked.</summary>
    public int DraftTries { get; private set; }

    /// <summary>
    /// When a try last ended in an error on our side (PR 23, <see cref="NoteTryFailed"/>): tries that fail one after another stop the connection's
    /// acceptance, and in a large file the next is made before the first is tried again.
    /// </summary>
    public DateTime? TryFailedUtc { get; private set; }

    /// <summary>
    /// Why it did not, and left this to a person, as every release reads it: one of the names the release before PR 22 knows, and
    /// <see cref="InterfaceNoDraftReason.NotMade"/> where the reason is a newer one (<see cref="LeftReason"/>). Read <see cref="Reason"/>.
    /// </summary>
    public InterfaceNoDraftReason? NoDraftReason { get; private set; }

    /// <summary>
    /// The exact reason, by name, where it is one the release before PR 22 does not know (A26). It counts only while
    /// <see cref="NoDraftReason"/> says <see cref="InterfaceNoDraftReason.NotMade"/>: that release changes and clears the old column and
    /// does not know this one, so after a rollback a name can stand here beside another reason, or beside none. One case shows the wrong
    /// reason: that release leaves the same suggestion with <see cref="InterfaceNoDraftReason.NotMade"/> of its own, and this name, from
    /// before, is read again after the next upgrade, until the suggestion is answered or asked for anew. It changes nothing that is done.
    /// </summary>
    public string? LeftReason { get; private set; }

    /// <summary>
    /// Since when the engine has found the report of a change being edited (PR 22): while it still tries again, and once it left the change to a
    /// person for that, so that a later message that proposes the same does not begin another wait. Null otherwise: cleared by any other
    /// outcome, and when dispatch says something new.
    /// </summary>
    public DateTime? LockedSinceUtc { get; private set; }

    /// <summary>The officer whose draft the engine made of it, their report from the start; null when a person accepted it.</summary>
    public Guid? DraftedForUserId { get; private set; }

    private InterfaceSuggestion() { } // EF Core materialization.

    /// <summary>What it proposes, in the order the message type lists its fields.</summary>
    public IReadOnlyList<InterfaceProposedValue> Proposed =>
        JsonSerializer.Deserialize<List<InterfaceProposedValue>>(ProposedJson, Json) ?? [];

    /// <summary>
    /// Why the engine left it to a person: the one accessor everything that shows or tests a reason reads. The newer column counts only
    /// while the old one says <see cref="InterfaceNoDraftReason.NotMade"/> (<see cref="LeftReason"/>).
    /// </summary>
    public InterfaceNoDraftReason? Reason =>
        NoDraftReason == InterfaceNoDraftReason.NotMade && LeftReason is { } name ? InterfaceNoDraftReasons.FromStoredName(name) : NoDraftReason;

    /// <summary>True while it waits for a person's answer, an accept of it running or not.</summary>
    public bool IsOpen => Status is InterfaceSuggestionStatus.Waiting or InterfaceSuggestionStatus.BeingAccepted;

    /// <summary>"New report from call" (D13).</summary>
    public static InterfaceSuggestion NewReport(
        InterfaceMessage message, CallForService call, IReadOnlyList<InterfaceProposedValue> proposed, DateTime nowUtc) =>
        Make(InterfaceSuggestionKind.NewReport, message, call, null, proposed, nowUtc);

    /// <summary>A change to <paramref name="incidentId"/>, a report linked to the call, of what it took from it (D13).</summary>
    public static InterfaceSuggestion ReportChange(
        InterfaceMessage message, CallForService call, Guid incidentId, IReadOnlyList<InterfaceProposedValue> proposed, DateTime nowUtc)
    {
        if (incidentId == Guid.Empty)
            throw new ArgumentException("A change is for a report.", nameof(incidentId));
        if (proposed.Count == 0)
            throw new ArgumentException("A change proposes something.", nameof(proposed));
        return Make(InterfaceSuggestionKind.ReportChange, message, call, incidentId, proposed, nowUtc);
    }

    private static InterfaceSuggestion Make(
        InterfaceSuggestionKind kind, InterfaceMessage message, CallForService call, Guid? incidentId,
        IReadOnlyList<InterfaceProposedValue> proposed, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(call);
        if (message.TestMode)
            throw new InvalidOperationException("A test message makes no suggestion (D4).");
        if (message.AgencyId != call.AgencyId || message.JurisdictionId != call.JurisdictionId || message.ConnectionId != call.ConnectionId)
            throw new ArgumentException("A suggestion is about a call of its message's own connection.");
        return new InterfaceSuggestion
        {
            Id = Guid.NewGuid(),
            JurisdictionId = call.JurisdictionId,
            AgencyId = call.AgencyId,
            ConnectionId = call.ConnectionId,
            MessageId = message.Id,
            CallId = call.Id,
            Kind = kind,
            RecordType = incidentId is null ? null : IncidentRecordType,
            RecordId = incidentId,
            Status = InterfaceSuggestionStatus.Waiting,
            ProposedJson = ToJson(proposed),
            Revision = 1,
            MadeUtc = nowUtc,
        };
    }

    /// <summary>
    /// A newer message of the call says otherwise: what waits is replaced, an accept of the older values that is still running
    /// loses its claim (its save then fails), and the last refusal, which was of those, goes. False when nothing of it changed.
    /// </summary>
    public bool Refresh(InterfaceMessage message, IReadOnlyList<InterfaceProposedValue> proposed, DateTime nowUtc)
    {
        EnsureOpen();
        var json = ToJson(proposed);
        if (json == ProposedJson)
            return false;
        MessageId = message.Id;
        ProposedJson = json;
        Revision++;
        RefreshedUtc = nowUtc;
        Status = InterfaceSuggestionStatus.Waiting;
        ClearClaim();
        LastRefusal = null;
        LastRefusedByUserId = null;
        LastRefusedUtc = null;
        LockedSinceUtc = null;
        return true;
    }

    /// <summary>What it proposed no longer holds: it leaves the queue unanswered.</summary>
    public void Withdraw(DateTime nowUtc)
    {
        EnsureOpen();
        Status = InterfaceSuggestionStatus.Withdrawn;
        RefreshedUtc = nowUtc;
        ClearClaim();
        DraftDueUtc = null;
        LockedSinceUtc = null;
    }

    /// <summary>
    /// The engine is to answer it itself (D17), with a draft or by changing the report: asked by each applied message of the call that proposes it,
    /// on a connection whose rule for its kind is on, so one left to a person is looked at again with the call's next message. Nothing changes
    /// while a person's accept of it runs, which a write here would end: that accept answers it, and if it is refused, what was asked before
    /// still stands. A wait for a report's lock goes on counting (<see cref="LockedSinceUtc"/>), also one that ended: a message that proposes the
    /// same has the engine look once more, and is no reason to wait longer.
    /// </summary>
    /// <param name="saidBy">
    /// The message that asks. Whether the connected system sent it or a person did in a file is kept (<see cref="AskedLive"/>). A change the
    /// system sent itself stands behind what is proposed from then on, also where a file proposed the same first (<see cref="MessageId"/>):
    /// whose word a correction is decides whether the engine may write it.
    /// </param>
    /// <param name="ruleSetUtc">
    /// When the rule it is asked under came to be as it is. What the system sent before that and is of no batch (a backlog that was being worked through
    /// with every kind off) is no live traffic and waits for a person: a kind switched on answers no backlog (A14).
    /// </param>
    public void AskEngine(DateTime nowUtc, InterfaceMessage? saidBy = null, DateTime? ruleSetUtc = null)
    {
        EnsureOpen();
        if (Status == InterfaceSuggestionStatus.BeingAccepted && !ClaimIsOver(nowUtc))
            return;
        var bySystem = saidBy is { ReceivedByUserId: null };
        AskedLive = saidBy is null ? null : bySystem && saidBy.AcceptanceBatchId is null && !(saidBy.ReceivedUtc < ruleSetUtc);
        AcceptanceBatchId = saidBy?.AcceptanceBatchId;
        BatchConfirmedUtc = null;
        if (bySystem && Kind == InterfaceSuggestionKind.ReportChange)
            MessageId = saidBy!.Id;
        Ask(nowUtc);
    }

    /// <summary>
    /// It becomes one of <paramref name="batch"/> (A28): what waited while its connection was paused, or what a stop left when acceptance is started
    /// again. It is no live traffic any more, and the engine acts on it only once the batch is let through.
    /// </summary>
    public void JoinBatch(InterfaceAcceptanceBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        EnsureOpen();
        if (batch.ConnectionId != ConnectionId || batch.AgencyId != AgencyId)
            throw new ArgumentException("A batch of the suggestion's own connection.", nameof(batch));
        AcceptanceBatchId = batch.Id;
        BatchConfirmedUtc = null;
        AskedLive = false;
    }

    /// <summary>
    /// A person confirmed the count of its batch, and it was in that count (A28): the engine is asked again, decides it afresh and may act on it. False, and
    /// nothing changed, while a person's own accept of it runs.
    /// </summary>
    public bool ConfirmWithBatch(Guid batchId, DateTime nowUtc)
    {
        EnsureOpen();
        if (AcceptanceBatchId != batchId || batchId == Guid.Empty)
            throw new ArgumentException("Not a suggestion of this batch.", nameof(batchId));
        if (Status != InterfaceSuggestionStatus.Waiting)
            return false;
        BatchConfirmedUtc = nowUtc;
        Ask(nowUtc);
        return true;
    }

    private void Ask(DateTime nowUtc)
    {
        DraftDueUtc = nowUtc;
        DraftTries = 0;
        TryFailedUtc = null;
        NoDraftReason = null;
        LeftReason = null;
    }

    /// <summary>
    /// The try that is running ended in an error on our side: noted, in a save of its own, so the next acceptance of the connection counts it at once
    /// (<see cref="InterfaceAcceptanceStopReasons.OurErrors"/>). The try itself was counted when it began, and is made again after its wait.
    /// </summary>
    public void NoteTryFailed(DateTime nowUtc)
    {
        if (IsOpen && TryHasBegun)
            TryFailedUtc = nowUtc;
    }

    /// <summary>True when the engine may answer it now: it is to, and no person's accept of it is running.</summary>
    public bool DraftIsDue(DateTime nowUtc) =>
        DraftDueUtc is { } due && due <= nowUtc
        && (Status == InterfaceSuggestionStatus.Waiting
            || (Status == InterfaceSuggestionStatus.BeingAccepted && ClaimIsOver(nowUtc)));

    /// <summary>True when the accept that claimed it never ended, and so gives way.</summary>
    private bool ClaimIsOver(DateTime nowUtc) => ClaimedUtc is { } since && nowUtc - since >= AcceptTimeout;

    /// <summary>
    /// A try to make the draft or the change begins: counted and saved before anything else, so of two workers one goes on, and a try that never
    /// ends is made again after <see cref="DraftTryWait"/>. False, and left to a person, once <see cref="MaxDraftTries"/> have.
    /// </summary>
    public bool BeginDraftTry(DateTime nowUtc)
    {
        if (!DraftIsDue(nowUtc))
            throw new InvalidOperationException("The engine is not to answer this suggestion now.");
        if (DraftTries >= MaxDraftTries)
        {
            LeaveToPerson(InterfaceNoDraftReason.NotMade);
            return false;
        }
        DraftTries++;
        DraftDueUtc = nowUtc + DraftTryWait;
        return true;
    }

    /// <summary>
    /// The engine does not answer it. With a <paramref name="reason"/> the queue says why; without one there is nothing to say, since
    /// the call has its report, or the engine is not to answer any more.
    /// </summary>
    public void LeaveToPerson(InterfaceNoDraftReason? reason)
    {
        EnsureOpen();
        if (reason is { } given && !Enum.IsDefined(given))
            throw new ArgumentOutOfRangeException(nameof(reason), reason, "Not a reason of the queue's list.");
        DraftDueUtc = null;
        if (reason != InterfaceNoDraftReason.ReportLocked)
            LockedSinceUtc = null;
        // A26: a reason the release before PR 22 does not know never goes into the column it reads.
        var everyRelease = reason is null || InterfaceNoDraftReasons.ReadByEveryRelease(reason.Value);
        NoDraftReason = everyRelease ? reason : InterfaceNoDraftReason.NotMade;
        LeftReason = everyRelease ? null : reason!.Value.ToString();
    }

    /// <summary>
    /// The report of a change was being edited when the engine looked (PR 22): it looks again after <see cref="DraftTryWait"/>, until
    /// <paramref name="wait"/> has passed since it first found the report so, then leaves the change to a person
    /// (<see cref="InterfaceNoDraftReason.ReportLocked"/>). True while it is to look again. Such a look is not one of the
    /// <see cref="MaxDraftTries"/>, which count errors on our side: the try that found the lock is taken off the count. The engine never
    /// takes, breaks or waits out a lock by force.
    /// </summary>
    public bool TryAgainAfterLock(DateTime nowUtc, TimeSpan wait)
    {
        EnsureOpen();
        if (Kind != InterfaceSuggestionKind.ReportChange || !TryHasBegun)
            throw new InvalidOperationException("The engine waits for a report's lock in a try that began, for a change to that report.");
        LockedSinceUtc ??= nowUtc;
        if (nowUtc - LockedSinceUtc >= wait)
        {
            LeaveToPerson(InterfaceNoDraftReason.ReportLocked);
            return false;
        }
        DraftDueUtc = nowUtc + DraftTryWait;
        DraftTries = Math.Max(0, DraftTries - 1);
        return true;
    }

    /// <summary>
    /// Accepted by the engine, in the save that makes the draft <paramref name="incidentId"/> (D17): the report is
    /// <paramref name="officerUserId"/>'s to finish, and nobody accepted it. Only in a try that began (<see cref="BeginDraftTry"/>).
    /// </summary>
    public void AcceptAsDraft(Guid incidentId, Guid officerUserId, DateTime nowUtc)
    {
        EnsureOpen();
        if (Kind != InterfaceSuggestionKind.NewReport || !TryHasBegun)
            throw new InvalidOperationException("The engine makes a draft of a new report it was asked for, in a try that began.");
        if (incidentId == Guid.Empty || officerUserId == Guid.Empty)
            throw new ArgumentException("A draft is a report, and an officer's.");
        SetAccepted(incidentId, null, nowUtc);
        DraftedForUserId = officerUserId;
    }

    /// <summary>
    /// Accepted by the engine, in the save that makes the change to its report (D17): nobody accepted it. Only in a try that began
    /// (<see cref="BeginDraftTry"/>).
    /// </summary>
    public void AcceptAsChange(DateTime nowUtc)
    {
        EnsureOpen();
        if (Kind != InterfaceSuggestionKind.ReportChange || !TryHasBegun)
            throw new InvalidOperationException("The engine makes a change to a report it was asked for, in a try that began.");
        SetAccepted(RecordId!.Value, null, nowUtc);
    }

    private bool TryHasBegun => DraftDueUtc is not null && DraftTries > 0;

    /// <summary>
    /// An accept begins (D15): marked first and saved, so of two at once one goes on. Refused when it was answered, and while
    /// another accept is running (<see cref="AcceptTimeout"/>).
    /// </summary>
    public void Claim(Guid userId, DateTime nowUtc)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("A person accepts a suggestion.", nameof(userId));
        EnsureFree(nowUtc);
        Status = InterfaceSuggestionStatus.BeingAccepted;
        ClaimedByUserId = userId;
        ClaimedUtc = nowUtc;
    }

    /// <summary>The accept ended without a record: it waits again, with why, when the record's own rules refused it.</summary>
    public void Release(Guid userId, InterfaceSuggestionRefusal? refusal, DateTime nowUtc)
    {
        if (Status != InterfaceSuggestionStatus.BeingAccepted || ClaimedByUserId != userId)
            return;
        Status = InterfaceSuggestionStatus.Waiting;
        ClearClaim();
        if (refusal is null)
            return;
        if (refusal == InterfaceSuggestionRefusal.AnotherReason)
            throw new ArgumentOutOfRangeException(nameof(refusal), "A stand-in for a name this release does not know is never written.");
        LastRefusal = refusal;
        LastRefusedByUserId = userId;
        LastRefusedUtc = nowUtc;
    }

    /// <summary>
    /// Accepted, in the save that makes or changes the record <paramref name="incidentId"/> (D15): only by the user whose accept
    /// was marked, so no save makes a second record of it.
    /// </summary>
    public void Accept(Guid userId, Guid incidentId, DateTime nowUtc)
    {
        EnsureMarkedBy(userId);
        if (Kind == InterfaceSuggestionKind.ReportChange && RecordId != incidentId)
            throw new ArgumentException("The change is for another report.", nameof(incidentId));
        SetAccepted(incidentId, userId, nowUtc);
    }

    private void SetAccepted(Guid incidentId, Guid? userId, DateTime nowUtc)
    {
        Status = InterfaceSuggestionStatus.Accepted;
        RecordType = IncidentRecordType;
        RecordId = incidentId;
        AnsweredByUserId = userId;
        AnsweredUtc = nowUtc;
        ClearClaim();
        DraftDueUtc = null;
        NoDraftReason = null;
        LeftReason = null;
        LockedSinceUtc = null;
        LastRefusal = null;
        LastRefusedByUserId = null;
        LastRefusedUtc = null;
    }

    /// <summary>Refused unless <paramref name="userId"/>'s accept of it is the one running.</summary>
    public void EnsureMarkedBy(Guid userId)
    {
        if (Status != InterfaceSuggestionStatus.BeingAccepted || ClaimedByUserId != userId)
            throw Answered();
    }

    /// <summary>Rejected, with a reason that fits what it proposes (<see cref="ReasonsFor"/>).</summary>
    public void Reject(Guid userId, InterfaceSuggestionRejection reason, DateTime nowUtc)
    {
        if (userId == Guid.Empty)
            throw new ArgumentException("A person rejects a suggestion.", nameof(userId));
        EnsureFree(nowUtc);
        if (!ReasonsFor(Kind).Contains(reason))
            throw new DomainException("interface.suggestion.reason", "Choose a reason that fits this suggestion.");
        Status = InterfaceSuggestionStatus.Rejected;
        Rejection = reason;
        AnsweredByUserId = userId;
        AnsweredUtc = nowUtc;
        ClearClaim();
        DraftDueUtc = null;
        LockedSinceUtc = null;
    }

    /// <summary>Its accept was undone (D16).</summary>
    public void Undo(Guid userId, DateTime nowUtc)
    {
        EnsureAccepted();
        Status = InterfaceSuggestionStatus.Undone;
        UndoneByUserId = userId;
        UndoneUtc = nowUtc;
    }

    /// <summary>Refused unless it stands accepted: only that can be undone.</summary>
    public void EnsureAccepted()
    {
        if (Status != InterfaceSuggestionStatus.Accepted)
            throw new DomainException("interface.suggestion.not-accepted", "Only an accepted suggestion can be undone.");
    }

    /// <summary>The reasons a suggestion of <paramref name="kind"/> may be rejected for.</summary>
    public static IReadOnlyList<InterfaceSuggestionRejection> ReasonsFor(InterfaceSuggestionKind kind) => kind switch
    {
        InterfaceSuggestionKind.NewReport =>
        [
            InterfaceSuggestionRejection.NoReportNeeded, InterfaceSuggestionRejection.AlreadyReported,
            InterfaceSuggestionRejection.DuplicateCall, InterfaceSuggestionRejection.OtherAgency,
            InterfaceSuggestionRejection.WrongInformation,
        ],
        InterfaceSuggestionKind.ReportChange => [InterfaceSuggestionRejection.ReportStands, InterfaceSuggestionRejection.WrongInformation],
        _ => [],
    };

    /// <summary>A person never deletes a suggestion: it is answered, and goes with its call.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("interface.suggestion.never-deleted", "A suggestion is answered, never deleted.");

    private void EnsureOpen()
    {
        if (!IsOpen)
            throw Answered();
    }

    /// <summary>Refused once it was answered, and while another accept of it runs.</summary>
    public void EnsureFree(DateTime nowUtc)
    {
        EnsureOpen();
        if (Status == InterfaceSuggestionStatus.BeingAccepted && ClaimedUtc is { } since && nowUtc - since < AcceptTimeout)
            throw new DomainException(BeingAcceptedCode, "This suggestion is being accepted now. Look again in a moment.");
    }

    private DomainException Answered() => new(AnsweredCode, Status switch
    {
        InterfaceSuggestionStatus.Accepted => "This suggestion was accepted already.",
        InterfaceSuggestionStatus.Rejected => "This suggestion was rejected already.",
        InterfaceSuggestionStatus.Undone => "This suggestion was accepted, and that was undone.",
        InterfaceSuggestionStatus.Withdrawn => "This suggestion no longer holds: dispatch has changed the call, or the report was changed.",
        _ => "This suggestion changed while you were answering it. Look at it again.",
    });

    private void ClearClaim()
    {
        ClaimedByUserId = null;
        ClaimedUtc = null;
    }

    private static string ToJson(IReadOnlyList<InterfaceProposedValue> proposed) => JsonSerializer.Serialize(proposed, Json);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
}
