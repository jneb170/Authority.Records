using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>
/// What became of a message (roadmap 1G.0, D9): a fixed list. <see cref="Waiting"/> is a message not yet processed, or
/// between tries; every other value is final, until a person has a held or failed one processed again
/// (<see cref="InterfaceMessage.ProcessAgain"/>, PR 9).
/// </summary>
public enum InterfaceMessageOutcome
{
    /// <summary>Stored, not yet processed, or waiting for its next try.</summary>
    Waiting = 0,

    /// <summary>A repeat of a message already held: acknowledged, not applied again.</summary>
    Duplicate,

    /// <summary>
    /// A call was added or updated (PR 5a). Of a custody status (PR 13b) it says only that it was read: whether an arrest took it is told by no outcome, since that would tell of an order.
    /// </summary>
    Stored,

    /// <summary>A suggestion was made (PR 5b).</summary>
    Suggested,

    /// <summary>Older than what is already held for that call (PR 5a).</summary>
    Superseded,

    /// <summary>Needs a person: unreadable, an unmatched code, a required field missing, nothing to apply it yet (<see cref="InterfaceHeldCause"/>).</summary>
    Held,

    /// <summary>Our own error, after the agency's tries setting (<c>InterfaceSettings.SendTries</c>).</summary>
    Failed,

    /// <summary>
    /// A crosswalk answer said to skip it (a test call, D9's "skip this message"; PR 4): acknowledged and not applied. Never
    /// "other": only an answer a person chose skips a message.
    /// </summary>
    Skipped,

    /// <summary>
    /// Received in test (D4), read, mapped and found ready to apply (PR 5a): it added nothing, and is deleted with the other
    /// test messages. Never "stored", so nobody takes a test for a call that is in the list.
    /// </summary>
    Tested,
}

/// <summary>Why a message is held (D9), so the monitor can group held messages by cause (PR 9).</summary>
public enum InterfaceHeldCause
{
    None = 0,

    /// <summary>The connector could not read it.</summary>
    Unreadable,

    /// <summary>Its connector is mapped and no mapping of its message type is live on the connection (PR 4).</summary>
    NoMapping,

    /// <summary>A code the crosswalk has no answer for yet: the value is on the connection's unmatched list (PR 4).</summary>
    UnmatchedCode,

    /// <summary>A field the message type needs came out empty (PR 4).</summary>
    RequiredFieldMissing,

    /// <summary>The connection's connector is not in this release, or does not read messages.</summary>
    ConnectorCannotRead,

    /// <summary>The connection was retired before the message was processed.</summary>
    ConnectionRetired,

    /// <summary>Its content was no longer kept when it came to be processed.</summary>
    ContentGone,

    /// <summary>
    /// A change of the mapping could not read a value (a date not in its pattern, a number out of range, a code that is not
    /// one of ours) (PR 4).
    /// </summary>
    ValueNotRead,

    /// <summary>
    /// It was read (and mapped, where its connector is mapped), and nothing applies its message type in this release: a call
    /// for service is applied (PR 5a), the test bench's items and the loopback's text never are (PR 4).
    /// </summary>
    NotApplied,
}

/// <summary>How one try at a message ended (<see cref="InterfaceMessageAttempt.Result"/>).</summary>
public enum InterfaceAttemptResult
{
    /// <summary>Our own error: tried again later, until the tries run out.</summary>
    Error = 0,

    /// <summary>The try stopped with no outcome (the server stopped or failed): it counts as a try.</summary>
    Abandoned,

    Duplicate,
    Stored,
    Suggested,
    Superseded,
    Held,

    /// <summary>A crosswalk answer said to skip the message (PR 4).</summary>
    Skipped,

    /// <summary>A test message that would have been applied (PR 5a).</summary>
    Tested,
}

/// <summary>
/// One message to or from an outside system (roadmap 1G.0, D8, D9, D32, D39): the row the engine keeps of it, which outlives
/// its content. Its connection, direction, message type and version, whether it ran in test mode (D4), when it arrived, who
/// handed it in (the key, or the person who uploaded it), the source's own identifier (unique per connection, never across),
/// the keyed digest of its content, its outcome, its tries and, once read, a summary that names fields, never values.
/// </summary>
/// <remarks>
/// <para>
/// The content itself is in <see cref="InterfaceMessageContent"/>, encrypted, and is deleted after the agency's content
/// period (D32); a message may have none (D39: an "ask" keeps no answer). A message is a log, not a record: it raises no
/// event, is never soft deleted, and only its own rules clear it (a test-mode message after 7 days, D4).
/// </para>
/// <para>
/// Tries: a worker claims a waiting message for one try (<see cref="Claim"/>), which counts it; a try that ends in our own
/// error waits and is tried again, and a claim left by a try that never finished counts as one, until the agency's tries
/// setting is used up and the message is <see cref="InterfaceMessageOutcome.Failed"/>.
/// </para>
/// </remarks>
public sealed class InterfaceMessage : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int MessageTypeKeyMaxLength = 64;
    public const int SourceMessageIdMaxLength = 200;
    public const int DigestLength = 64;
    public const int ReasonMaxLength = 500;
    public const int SummaryMaxLength = 500;
    public const int OutcomeMaxLength = 16;
    public const int HeldCauseMaxLength = 32;
    public const int DirectionMaxLength = 16;

    /// <summary>The most content one message may carry, before encryption.</summary>
    public const int MaxContentBytes = 8 * 1024 * 1024;

    /// <summary>How long a test-mode message is kept (D4): it is a test result, and nothing of it reaches the records.</summary>
    public static readonly TimeSpan TestMessagesKept = TimeSpan.FromDays(7);

    /// <summary>The longest wait between two tries.</summary>
    public static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    /// <summary>The wait after the first failed try; each later one doubles it, up to <see cref="LongestWait"/>.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromSeconds(30);

    /// <summary>What a try that stopped with no outcome records.</summary>
    public const string AbandonedReason = "The try stopped with no outcome (the server stopped or failed while it ran).";

    private readonly List<InterfaceMessageAttempt> _attempts = [];

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public InterfaceDirection Direction { get; private set; }
    public string MessageTypeKey { get; private set; } = string.Empty;
    public int MessageTypeVersion { get; private set; }

    /// <summary>Received while its connection was in test (D4): it ends as a test result and moves no real record.</summary>
    public bool TestMode { get; private set; }

    public DateTime ReceivedUtc { get; private set; }

    /// <summary>The key a system handed it in with (PR 3, PR 11); null for an upload, and for what the demo's simulator sent before it had a key (PR 10).</summary>
    public Guid? ReceivedByKeyId { get; private set; }

    /// <summary>The person who uploaded it (PR 5a); null for a key, and for what the demo's simulator sent before it had a key (PR 10).</summary>
    public Guid? ReceivedByUserId { get; private set; }

    /// <summary>The source's own identifier, as it sent it: unique per connection, never across connections (D8).</summary>
    public string? SourceMessageId { get; private set; }

    /// <summary>The keyed digest of its content (D8): how a repeat from a source with no identifier is told apart. Null for none (D39).</summary>
    public string? ContentDigest { get; private set; }

    /// <summary>
    /// The file it came in, when a file held several (PR 5a, "a file of many calls is one message per call under one batch"):
    /// the same for every message of one upload. Null for a message handed in on its own.
    /// </summary>
    public Guid? BatchId { get; private set; }

    /// <summary>Its place in the file, from 1, which orders the messages of one batch: they were all received at one moment.</summary>
    public int? BatchPosition { get; private set; }

    /// <summary>
    /// The batch it is accepted with (roadmap 1G.0 PR 23, A28, <see cref="InterfaceAcceptanceBatch"/>): its file's, or that of the messages
    /// processed again with it, or of what a paused connection held. Null for live traffic, for a test, and for one that brings nothing to accept.
    /// </summary>
    public Guid? AcceptanceBatchId { get; private set; }

    /// <summary>
    /// When the file it came in was first uploaded to the connection, when this is the same file again; otherwise null. A file
    /// uploaded again says what it said then, so what it carries is as old as that (<see cref="OrderedAtUtc"/>).
    /// </summary>
    public DateTime? FileFirstReceivedUtc { get; private set; }

    /// <summary>When what it says came to us, for the order of two messages about one record (D10).</summary>
    public DateTime OrderedAtUtc => FileFirstReceivedUtc ?? ReceivedUtc;

    /// <summary>When its content was deleted (its period passed, D32); null while it is kept, and for a message that had none.</summary>
    public DateTime? ContentClearedUtc { get; private set; }

    public InterfaceMessageOutcome Outcome { get; private set; }
    public InterfaceHeldCause HeldCause { get; private set; }

    /// <summary>Why it ended as it did, in plain words: nothing of its content.</summary>
    public string? OutcomeReason { get; private set; }

    /// <summary>What it held, by field name and count, never by value (D32): kept after its content is gone.</summary>
    public string? Summary { get; private set; }

    /// <summary>
    /// For a <see cref="InterfaceMessageOutcome.Duplicate"/>: the message it repeats. A plain id, not a foreign key: in test
    /// mode the first can be deleted (after 7 days, D4) before its repeat is.
    /// </summary>
    public Guid? DuplicateOfMessageId { get; private set; }

    /// <summary>How many tries were started, the one running included.</summary>
    public int Attempts { get; private set; }

    /// <summary>When the try running now was claimed; null when none is.</summary>
    public DateTime? ProcessingStartedUtc { get; private set; }

    /// <summary>When a message waiting after a failed try may be tried again.</summary>
    public DateTime? NextAttemptUtc { get; private set; }

    /// <summary>When it reached its outcome.</summary>
    public DateTime? ProcessedUtc { get; private set; }

    /// <summary>
    /// How many tries had been started when a person last had it processed again (PR 9); 0 when nobody has. They no longer
    /// count toward the agency's tries, and the numbers of the tries go on from them.
    /// </summary>
    public int EarlierAttempts { get; private set; }

    /// <summary>When a person last had it processed again (PR 9); null when nobody has.</summary>
    public DateTime? ProcessAgainUtc { get; private set; }

    /// <summary>Who last had it processed again.</summary>
    public Guid? ProcessAgainByUserId { get; private set; }

    /// <summary>The tries that count toward the agency's limit: those since it was last processed again.</summary>
    public int CountedAttempts => Attempts - EarlierAttempts;

    /// <summary>Its tries, oldest first by number. Not loaded unless asked for; a try adds to it without loading it.</summary>
    public IReadOnlyCollection<InterfaceMessageAttempt> AttemptHistory => _attempts;

    private InterfaceMessage() { } // EF Core materialization.

    /// <summary>
    /// A message received on <paramref name="connectionId"/> (D8 step 2): stored raw, with nothing decided about it yet.
    /// Exactly one of <paramref name="byKeyId"/> and <paramref name="byUserId"/> says who handed it in.
    /// </summary>
    public static InterfaceMessage Receive(
        Guid jurisdictionId,
        Guid agencyId,
        Guid connectionId,
        string messageTypeKey,
        int messageTypeVersion,
        bool testMode,
        DateTime receivedUtc,
        string? sourceMessageId,
        string contentDigest,
        Guid? byKeyId,
        Guid? byUserId,
        InterfaceBatchPlace? batch = null)
    {
        if (jurisdictionId == Guid.Empty || agencyId == Guid.Empty || connectionId == Guid.Empty)
            throw new ArgumentException("A message belongs to an agency's connection.");
        if (string.IsNullOrWhiteSpace(messageTypeKey) || messageTypeKey.Length > MessageTypeKeyMaxLength || messageTypeVersion < 1)
            throw new ArgumentException("A message names its message type and version.");
        if (byKeyId is null == byUserId is null || byKeyId == Guid.Empty || byUserId == Guid.Empty)
            throw new ArgumentException("A message is handed in by a key or by a person, exactly one.");
        if (contentDigest is not { Length: DigestLength } || !contentDigest.All(Uri.IsHexDigit))
            throw new ArgumentException("A received message carries the digest of its content.", nameof(contentDigest));
        if (batch is { } place && (place.BatchId == Guid.Empty || place.Position < 1))
            throw new ArgumentException("A message of a batch has a place in it, from 1.", nameof(batch));

        return new InterfaceMessage
        {
            Id = Guid.NewGuid(),
            JurisdictionId = jurisdictionId,
            AgencyId = agencyId,
            ConnectionId = connectionId,
            Direction = InterfaceDirection.Inbound,
            MessageTypeKey = messageTypeKey,
            MessageTypeVersion = messageTypeVersion,
            TestMode = testMode,
            ReceivedUtc = receivedUtc,
            ReceivedByKeyId = byKeyId,
            ReceivedByUserId = byUserId,
            SourceMessageId = CheckedSourceMessageId(sourceMessageId),
            ContentDigest = contentDigest.ToLowerInvariant(),
            BatchId = batch?.BatchId,
            BatchPosition = batch?.Position,
            AcceptanceBatchId = testMode ? null : batch?.AcceptanceBatchId,
            FileFirstReceivedUtc = batch?.FileFirstReceivedUtc,
            Outcome = InterfaceMessageOutcome.Waiting,
        };
    }

    /// <summary>
    /// The source's identifier trimmed, or null when it gave none; at most <see cref="SourceMessageIdMaxLength"/> characters
    /// and no control character, since the monitor shows it.
    /// </summary>
    public static string? CheckedSourceMessageId(string? sourceMessageId)
    {
        var trimmed = sourceMessageId?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        if (trimmed.Length > SourceMessageIdMaxLength)
            throw new DomainException("interface.message.source-id",
                $"The source's message identifier is at most {SourceMessageIdMaxLength} characters.");
        if (trimmed.Any(char.IsControl))
            throw new DomainException("interface.message.source-id", "The source's message identifier cannot hold a control character.");
        return trimmed;
    }

    /// <summary>
    /// Whether a worker may claim it now: waiting, no try running (or the running one's claim is older than
    /// <paramref name="claimTimeout"/>, so it was abandoned), and its next try due.
    /// </summary>
    public bool IsDue(DateTime nowUtc, TimeSpan claimTimeout) =>
        Outcome == InterfaceMessageOutcome.Waiting
        && (ProcessingStartedUtc is null || ProcessingStartedUtc <= nowUtc - claimTimeout)
        && (NextAttemptUtc is null || NextAttemptUtc <= nowUtc);

    /// <summary>
    /// Claims it for one try, which counts toward <paramref name="tries"/>. A claim left by a try that never finished is
    /// recorded as an abandoned try first. Returns false, and leaves it <see cref="InterfaceMessageOutcome.Failed"/>, when
    /// the tries are used up.
    /// </summary>
    public bool Claim(DateTime nowUtc, int tries)
    {
        EnsureWaiting();
        if (tries < 1)
            throw new ArgumentOutOfRangeException(nameof(tries), "A message is tried at least once.");
        if (ProcessingStartedUtc is { } abandoned)
        {
            AddAttempt(InterfaceAttemptResult.Abandoned, AbandonedReason, abandoned, endedUtc: null, mappingVersion: null);
            ProcessingStartedUtc = null;
        }
        if (CountedAttempts >= tries)
        {
            Fail(nowUtc, $"It was tried {CountedAttempts} times without an outcome, the agency's limit. The reason of each try is in its history.");
            return false;
        }
        Attempts++;
        ProcessingStartedUtc = nowUtc;
        NextAttemptUtc = null;
        return true;
    }

    /// <summary>
    /// Gives back the claim of a try the host stopped before it ended (a shutdown, not a failure): the try does not count, and
    /// the message is taken again at once.
    /// </summary>
    public void GiveBackClaim()
    {
        EnsureTrying();
        Attempts--;
        ProcessingStartedUtc = null;
    }

    /// <summary>
    /// Gives back the claim of a try that could not decide yet (an earlier message of the same content is still being tried,
    /// D8): the try does not count, and the message is looked at again at <paramref name="untilUtc"/>.
    /// </summary>
    public void Defer(DateTime untilUtc)
    {
        EnsureTrying();
        Attempts--;
        ProcessingStartedUtc = null;
        NextAttemptUtc = untilUtc;
    }

    /// <summary>The try found it repeats <paramref name="firstMessageId"/> on the same connection (D8): acknowledged, not applied again.</summary>
    public void MarkDuplicateOf(Guid firstMessageId, DateTime nowUtc)
    {
        EnsureTrying();
        if (firstMessageId == Guid.Empty || firstMessageId == Id)
            throw new ArgumentException("A duplicate repeats another message.", nameof(firstMessageId));
        DuplicateOfMessageId = firstMessageId;
        End(InterfaceMessageOutcome.Duplicate, InterfaceAttemptResult.Duplicate, InterfaceHeldCause.None,
            "The same content arrived before on this connection: it was not applied again.", summary: null, mappingVersion: null, nowUtc);
    }

    /// <summary>The try ends with it held for a person (D9), for <paramref name="cause"/>, with <paramref name="reason"/> in plain words.</summary>
    public void Hold(InterfaceHeldCause cause, string reason, string? summary, int? mappingVersion, DateTime nowUtc)
    {
        EnsureTrying();
        if (cause == InterfaceHeldCause.None || !Enum.IsDefined(cause))
            throw new ArgumentException("A held message says why.", nameof(cause));
        End(InterfaceMessageOutcome.Held, InterfaceAttemptResult.Held, cause, reason, summary, mappingVersion, nowUtc);
    }

    /// <summary>
    /// The try ends with the message skipped, because a crosswalk answer a person chose said so for one of its codes (D9's
    /// "skip this message", PR 4), with <paramref name="reason"/> in plain words and the mapping version it used.
    /// </summary>
    public void Skip(string reason, string? summary, int? mappingVersion, DateTime nowUtc)
    {
        EnsureTrying();
        End(InterfaceMessageOutcome.Skipped, InterfaceAttemptResult.Skipped, InterfaceHeldCause.None, reason, summary, mappingVersion, nowUtc);
    }

    /// <summary>
    /// The try ends with a call stored, a suggestion made, the message older than what is held, or, in test, found ready to
    /// apply (PR 4, PR 5a, PR 5b), with the mapping version it used (D9). A test message ends only as tested, and a live one
    /// never does (D4).
    /// </summary>
    public void Complete(InterfaceMessageOutcome outcome, string? summary, int? mappingVersion, DateTime nowUtc)
    {
        EnsureTrying();
        var result = outcome switch
        {
            InterfaceMessageOutcome.Stored => InterfaceAttemptResult.Stored,
            InterfaceMessageOutcome.Suggested => InterfaceAttemptResult.Suggested,
            InterfaceMessageOutcome.Superseded => InterfaceAttemptResult.Superseded,
            InterfaceMessageOutcome.Tested => InterfaceAttemptResult.Tested,
            _ => throw new ArgumentException("A completed message was stored, suggested, superseded or tested.", nameof(outcome)),
        };
        if (TestMode != (outcome == InterfaceMessageOutcome.Tested))
            throw new InvalidOperationException("A message received in test ends as tested and changes nothing (D4); a live one never does.");
        End(outcome, result, InterfaceHeldCause.None, null, summary, mappingVersion, nowUtc);
    }

    /// <summary>
    /// The try ends in our own error (D9), <paramref name="reason"/> in plain words: it waits and is tried again, each wait
    /// twice the one before from <see cref="FirstWait"/> up to <see cref="LongestWait"/>, until <paramref name="tries"/> are
    /// used up and it is <see cref="InterfaceMessageOutcome.Failed"/>.
    /// </summary>
    public void TryFailed(string reason, int tries, DateTime nowUtc)
    {
        EnsureTrying();
        AddAttempt(InterfaceAttemptResult.Error, reason, ProcessingStartedUtc!.Value, nowUtc, mappingVersion: null);
        ProcessingStartedUtc = null;
        if (CountedAttempts >= tries)
        {
            Fail(nowUtc, $"It was tried {CountedAttempts} times, the agency's limit, and each try ended in an error on our side. The last: {CheckedReason(reason)}");
            return;
        }
        NextAttemptUtc = nowUtc + WaitAfter(CountedAttempts);
    }

    /// <summary>The wait after <paramref name="failedTries"/> failed tries.</summary>
    public static TimeSpan WaitAfter(int failedTries)
    {
        var doublings = Math.Clamp(failedTries - 1, 0, 16);
        var wait = TimeSpan.FromTicks(FirstWait.Ticks << doublings);
        return wait < LongestWait ? wait : LongestWait;
    }

    /// <summary>
    /// The try ends in an error no other try can mend (stored content that fails its integrity check): it is
    /// <see cref="InterfaceMessageOutcome.Failed"/> at once, with <paramref name="reason"/>, whatever tries are left.
    /// </summary>
    public void FailedForGood(string reason, DateTime nowUtc)
    {
        EnsureTrying();
        AddAttempt(InterfaceAttemptResult.Error, reason, ProcessingStartedUtc!.Value, nowUtc, mappingVersion: null);
        Fail(nowUtc, reason);
    }

    /// <summary>
    /// Whether a person may have it processed again (D9, PR 9): it is held or failed, and what it carries is still kept.
    /// Whether its connection takes messages now is the caller's to ask.
    /// </summary>
    public bool CanProcessAgain =>
        Outcome is InterfaceMessageOutcome.Held or InterfaceMessageOutcome.Failed && ContentDigest is not null && ContentClearedUtc is null;

    /// <summary>
    /// Puts a held or failed message back to waiting, because <paramref name="byUserId"/> says its cause is mended (D9): the
    /// worker takes it at once, with the mapping and the crosswalk answers that are live then, and with the agency's full number
    /// of tries. Its earlier tries stay in its history.
    /// </summary>
    /// <param name="batch">The batch of what is processed again with it (A28); null where it brings nothing to accept.</param>
    public void ProcessAgain(Guid byUserId, DateTime nowUtc, InterfaceAcceptanceBatch? batch = null)
    {
        if (byUserId == Guid.Empty)
            throw new ArgumentException("A person has a message processed again.", nameof(byUserId));
        if (Outcome is not (InterfaceMessageOutcome.Held or InterfaceMessageOutcome.Failed))
            throw new DomainException("interface.message.not-held", "Only a message that is held or failed can be processed again.");
        if (!CanProcessAgain)
            throw new DomainException("interface.message.content-gone",
                "What this message carried is no longer kept, so it cannot be processed again. Ask the other system to send it again.");
        Outcome = InterfaceMessageOutcome.Waiting;
        HeldCause = InterfaceHeldCause.None;
        OutcomeReason = null;
        Summary = null; // It says what the last try made of it.
        ProcessedUtc = null;
        NextAttemptUtc = null;
        EarlierAttempts = Attempts;
        ProcessAgainUtc = nowUtc;
        ProcessAgainByUserId = byUserId;
        JoinBatch(batch);
    }

    /// <summary>It waited while its connection was paused, or is processed again: from now it is accepted with <paramref name="batch"/> (A28).</summary>
    public void JoinBatch(InterfaceAcceptanceBatch? batch)
    {
        EnsureWaiting();
        if (batch is not null && (TestMode || batch.ConnectionId != ConnectionId || batch.AgencyId != AgencyId))
            throw new ArgumentException("A batch of the message's own connection, and never of a test message.", nameof(batch));
        AcceptanceBatchId = batch?.Id;
    }

    /// <summary>What it carried is deleted with its outcome (PR 13b), before the agency's content period: it is of a type that says so.</summary>
    public void ContentGoes(DateTime nowUtc)
    {
        if (Outcome == InterfaceMessageOutcome.Waiting)
            throw new InvalidOperationException($"Message {Id} is waiting: what it carries is still needed.");
        if (ContentDigest is not null)
            ContentClearedUtc ??= nowUtc;
    }

    /// <summary>A message is a log, never soft deleted: its own rules clear it.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("interface.message.never-deleted", "A message is never deleted by a person: its own rules clear it.");

    private void Fail(DateTime nowUtc, string reason)
    {
        Outcome = InterfaceMessageOutcome.Failed;
        HeldCause = InterfaceHeldCause.None;
        OutcomeReason = CheckedReason(reason);
        ProcessedUtc = nowUtc;
        ProcessingStartedUtc = null;
        NextAttemptUtc = null;
    }

    private void End(
        InterfaceMessageOutcome outcome, InterfaceAttemptResult result, InterfaceHeldCause cause, string? reason, string? summary,
        int? mappingVersion, DateTime nowUtc)
    {
        AddAttempt(result, reason, ProcessingStartedUtc!.Value, nowUtc, mappingVersion);
        Outcome = outcome;
        HeldCause = cause;
        OutcomeReason = reason is null ? null : CheckedReason(reason);
        if (summary is not null)
            Summary = summary.Length <= SummaryMaxLength ? summary : summary[..(SummaryMaxLength - 1)] + "…";
        ProcessedUtc = nowUtc;
        ProcessingStartedUtc = null;
        NextAttemptUtc = null;
    }

    private void AddAttempt(InterfaceAttemptResult result, string? reason, DateTime startedUtc, DateTime? endedUtc, int? mappingVersion) =>
        _attempts.Add(InterfaceMessageAttempt.For(this, result, reason is null ? null : CheckedReason(reason), startedUtc, endedUtc, mappingVersion));

    private void EnsureWaiting()
    {
        if (Outcome != InterfaceMessageOutcome.Waiting)
            throw new InvalidOperationException($"Message {Id} is {Outcome}, not waiting.");
    }

    private void EnsureTrying()
    {
        EnsureWaiting();
        if (ProcessingStartedUtc is null)
            throw new InvalidOperationException($"Message {Id} is not being tried: claim it first.");
    }

    private static string CheckedReason(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("An outcome or a failed try says why, in plain words.", nameof(reason));
        var trimmed = reason.Trim();
        return trimmed.Length <= ReasonMaxLength ? trimmed : trimmed[..(ReasonMaxLength - 1)] + "…";
    }
}

/// <summary>
/// A message's place in the file it came in (PR 5a): the batch, its position from 1, and, when the same file was uploaded
/// before, when it first was (<see cref="InterfaceMessage.FileFirstReceivedUtc"/>).
/// </summary>
/// <param name="AcceptanceBatchId">The batch its items are accepted with (<see cref="InterfaceMessage.AcceptanceBatchId"/>); null where they bring nothing to accept.</param>
public readonly record struct InterfaceBatchPlace(Guid BatchId, int Position, DateTime? FileFirstReceivedUtc = null, Guid? AcceptanceBatchId = null);

/// <summary>
/// One try at a message (D9): when it ran, how it ended, why, and the mapping version it used (from PR 4). Written by the
/// message's own methods, never changed. It holds nothing of the content.
/// </summary>
public sealed class InterfaceMessageAttempt
{
    public const int ResultMaxLength = 16;

    public Guid Id { get; private set; }
    public Guid MessageId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The try's number, from 1: the message's <see cref="InterfaceMessage.Attempts"/> when it was claimed.</summary>
    public int Number { get; private set; }

    public DateTime StartedUtc { get; private set; }

    /// <summary>When it ended; null for a try abandoned mid-way, whose end nobody saw.</summary>
    public DateTime? EndedUtc { get; private set; }

    public InterfaceAttemptResult Result { get; private set; }
    public string? Reason { get; private set; }

    /// <summary>The mapping version the try used (D9); null until mapping exists (PR 4), and for a try that read nothing.</summary>
    public int? MappingVersion { get; private set; }

    private InterfaceMessageAttempt() { } // EF Core materialization.

    internal static InterfaceMessageAttempt For(
        InterfaceMessage message, InterfaceAttemptResult result, string? reason, DateTime startedUtc, DateTime? endedUtc, int? mappingVersion) => new()
    {
        Id = Guid.NewGuid(),
        MessageId = message.Id,
        AgencyId = message.AgencyId,
        Number = message.Attempts,
        StartedUtc = startedUtc,
        EndedUtc = endedUtc,
        Result = result,
        Reason = reason,
        MappingVersion = mappingVersion,
    };
}

/// <summary>
/// A message's content (D8, D32), in a table of its own so the row of the message outlives it: encrypted by the field
/// protector (roadmap 1.6 D13, built here, D30), bound to this message by <see cref="ProtectionContext"/>, and deleted after
/// the agency's content period. This table holds what was received (court-order class <c>Log</c>); what is sent keeps its
/// own table (class <c>Sent</c>, PR 12b).
/// </summary>
public sealed class InterfaceMessageContent
{
    public Guid MessageId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }

    /// <summary>The content as the field protector stored it: the key's id, a nonce, a tag and the cipher text.</summary>
    public byte[] Protected { get; private set; } = [];

    public DateTime StoredUtc { get; private set; }

    private InterfaceMessageContent() { } // EF Core materialization.

    /// <summary>What the protector binds a message's content to: only this message's row opens it.</summary>
    public static string ProtectionContext(Guid messageId) => $"InterfaceMessageContents:{messageId:D}";

    public static InterfaceMessageContent For(InterfaceMessage message, byte[] protectedContent, DateTime nowUtc)
    {
        if (protectedContent is not { Length: > 0 })
            throw new ArgumentException("Stored content is protected first.", nameof(protectedContent));
        return new InterfaceMessageContent
        {
            MessageId = message.Id,
            JurisdictionId = message.JurisdictionId,
            AgencyId = message.AgencyId,
            Protected = protectedContent,
            StoredUtc = nowUtc,
        };
    }
}

/// <summary>
/// A record a message names (roadmap 1G.0, D36; PR 5a): the call a <c>call-for-service</c> message added, updated or arrived
/// too late for. It lets an expunction or a hold find every message, and so every stored content, that is about a record.
/// Written with the message's outcome, never changed.
/// </summary>
/// <remarks>
/// It names a record without being part of what it says, so the engine's save guard lets a worker write it
/// (<c>InterfaceEngineSaveGuard.NotRecordContent</c>). A test message names none: it moved no record (D4).
/// </remarks>
public sealed class InterfaceMessageRecord
{
    public const int RecordTypeMaxLength = 32;

    /// <summary>The record type of a call for service, as the audit trail names it.</summary>
    public const string CallForServiceType = "CallForService";

    public Guid Id { get; private set; }
    public Guid MessageId { get; private set; }
    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public string RecordType { get; private set; } = string.Empty;
    public Guid RecordId { get; private set; }

    private InterfaceMessageRecord() { } // EF Core materialization.

    public static InterfaceMessageRecord For(InterfaceMessage message, string recordType, Guid recordId)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(recordType) || recordType.Length > RecordTypeMaxLength || recordId == Guid.Empty)
            throw new ArgumentException("A message names a record by its type and id.");
        if (message.TestMode)
            throw new InvalidOperationException("A test message names no record: it moved none (D4).");
        return new InterfaceMessageRecord
        {
            Id = Guid.NewGuid(),
            MessageId = message.Id,
            JurisdictionId = message.JurisdictionId,
            AgencyId = message.AgencyId,
            RecordType = recordType,
            RecordId = recordId,
        };
    }
}
