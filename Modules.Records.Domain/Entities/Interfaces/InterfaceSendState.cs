using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Primitives;

namespace Modules.Records.Domain.Entities.Interfaces;

/// <summary>How the last look at a record that was due ended. Stored by name; a new one goes at the end.</summary>
public enum InterfaceSendOutcome
{
    /// <summary>Not looked at yet.</summary>
    None = 0,

    /// <summary>The other system has it.</summary>
    Sent,

    /// <summary>It would say what the other system has already, so nothing was sent.</summary>
    NoChange,

    /// <summary>No live rule is for the record as it stands: nothing was sent, and nothing is written of it.</summary>
    NotMatched,

    /// <summary>The release decision held it back; the ledger says why.</summary>
    Withheld,

    /// <summary>The other system refused the record, or the tries ran out: it waits for a person, or for the record to change.</summary>
    Failed,
}

/// <summary>The message a try hands over.</summary>
/// <param name="MessageId">Ours. The same content handed over again carries the same id, and the other side keeps it once.</param>
/// <param name="Sequence">Its place among the record's messages on the connection, from 1.</param>
/// <param name="IsNew">Not handed over before: the ledger's line is written with it.</param>
public sealed record InterfaceHandOver(Guid MessageId, long Sequence, bool IsNew);

/// <summary>
/// Where one record stands with one connection (roadmap 1G.0 PR 12b, D21, D22): one row per connection, message type and record. A
/// change to the record raises "due"; the delivery worker takes a row that is due and quiet, looks at the record as it stands, and sends it,
/// holds it back or finds nothing to do. Ten edits are one row and one message.
/// </summary>
/// <remarks>
/// <para>
/// One try at a time: a worker claims the row (<see cref="Claim"/>), and the row version decides between two. Whatever the try writes, the
/// ledger's line included, is saved with the row, so a try whose claim was taken over writes nothing.
/// </para>
/// <para>
/// A change that comes during a try raises "due" again (<see cref="Raises"/> counts them), and the try's end leaves the row due. A replay of
/// an old event does so too, and the look then finds the content the other system has already: <see cref="InterfaceSendOutcome.NoChange"/>.
/// </para>
/// <para>
/// It holds the record's id, no number, and of what was sent only a keyed digest. Nothing shows a row to any other user: that a named record waits,
/// failed or was looked at would tell of a court order (the specification, "As built: PR 12b-1"). The monitor counts them, and lists them only to
/// who carries orders out and reads the register (PR 12b-2).
/// </para>
/// </remarks>
public sealed class InterfaceSendState : AggregateRoot, IMultiTenant, IAgencyOwned
{
    public const int RecordTypeMaxLength = InterfaceLedgerEntry.RecordTypeMaxLength;
    public const int OutcomeMaxLength = 16;
    public const int CauseMaxLength = 32;
    public const int ReasonMaxLength = 500;
    public const int ReferenceMaxLength = 200;

    /// <summary>How far a record's numbering goes on past messages that it does not know of: further than a restored backup can have lost.</summary>
    public const int NumbersPastUnknown = 1000;

    /// <summary>The reason of a record that says again what the other system refused, where that refusal's own words are gone.</summary>
    public const string RefusedBeforeReason = "The other system refused just this before, so it was not sent again.";

    public Guid JurisdictionId { get; private set; }
    public Guid AgencyId { get; private set; }
    public Guid ConnectionId { get; private set; }
    public string MessageTypeKey { get; private set; } = string.Empty;

    /// <summary>See <see cref="Common.RestrictableRecordTypes"/>.</summary>
    public string RecordType { get; private set; } = string.Empty;

    public Guid RecordId { get; private set; }

    /// <summary>Since when something about the record may have to go; null when nothing waits.</summary>
    public DateTime? DueSinceUtc { get; private set; }

    /// <summary>When it last changed: the record is quiet from then on.</summary>
    public DateTime? RaisedUtc { get; private set; }

    /// <summary>How many times it was raised.</summary>
    public long Raises { get; private set; }

    /// <summary>One of many that a person had sent again at once: what changes now goes before it (PR 12b).</summary>
    public bool BehindOthers { get; private set; }

    /// <summary>The try under way; null when none is.</summary>
    public Guid? TryId { get; private set; }

    public DateTime? TryingSinceUtc { get; private set; }

    /// <summary><see cref="Raises"/> when the try began: what came later, it did not see.</summary>
    public long TryRaises { get; private set; }

    /// <summary>Failed tries since the record last changed.</summary>
    public int Tries { get; private set; }

    public DateTime? NextTryUtc { get; private set; }
    public InterfaceFailureCause LastCause { get; private set; }

    /// <summary>Why the last try failed, in plain words that carry nothing of the message.</summary>
    public string? LastReason { get; private set; }

    /// <summary>The number of the record's last message on the connection: how many there were, until one of them was found behind theirs (<see cref="KeptALaterOne"/>).</summary>
    public long Messages { get; private set; }

    /// <summary>A message handed over that the other system has not answered: it may have it.</summary>
    public Guid? PendingMessageId { get; private set; }

    public string? PendingDigest { get; private set; }

    /// <summary>
    /// The last message that was handed over, was never answered and gave its place to a later one: the other system may have it, also where it refuses the later one.
    /// Also one they left for a later one that is not known here (<see cref="KeptALaterOne"/>). Null once it took one since.
    /// </summary>
    public Guid? UnansweredMessageId { get; private set; }

    /// <summary>
    /// What the other system says of the record is not heard until it takes a message of it: it may have another person under it still, who is off the record since. Set where that person is
    /// taken off (3.3), whatever is handed over after it and not answered, and where they keep a message that is not known here (<see cref="KeptALaterOne"/>), which can name such a person;
    /// a message that only cancels the record names nobody and ends nothing of it.
    /// </summary>
    public bool UnheardUntilDelivered { get; private set; }

    public Guid? SentMessageId { get; private set; }

    /// <summary>The record's version the last message that arrived was built from.</summary>
    public long? SentVersion { get; private set; }

    /// <summary>The keyed digest of the last message that arrived.</summary>
    public string? SentDigest { get; private set; }

    public DateTime? SentUtc { get; private set; }

    /// <summary>What the other system calls it, when it says.</summary>
    public string? SentReference { get; private set; }

    /// <summary>The keyed digest of a message the other system refused: the same is not sent again by itself.</summary>
    public string? RefusedDigest { get; private set; }

    public InterfaceSendOutcome Outcome { get; private set; }
    public DateTime? OutcomeUtc { get; private set; }

    private InterfaceSendState() { } // EF Core materialization.

    /// <summary>A record that is due on a connection for the first time.</summary>
    public static InterfaceSendState Due(InterfaceConnection connection, string messageTypeKey, string recordType, Guid recordId, DateTime nowUtc)
    {
        if (recordId == Guid.Empty || string.IsNullOrWhiteSpace(recordType) || string.IsNullOrWhiteSpace(messageTypeKey))
            throw new ArgumentException("A send state is about one record and one message.", nameof(recordId));
        var state = new InterfaceSendState
        {
            Id = Guid.NewGuid(),
            JurisdictionId = connection.JurisdictionId,
            AgencyId = connection.AgencyId,
            ConnectionId = connection.Id,
            MessageTypeKey = messageTypeKey,
            RecordType = recordType,
            RecordId = recordId,
        };
        state.Raise(nowUtc);
        return state;
    }

    /// <summary>The record changed: it is looked at once it is quiet, with the agency's full number of tries.</summary>
    public void Raise(DateTime nowUtc)
    {
        Raises++;
        RaisedUtc = nowUtc;
        DueSinceUtc ??= nowUtc;
        BehindOthers = false;
        Tries = 0;
        NextTryUtc = null;
    }

    /// <summary>
    /// A person has it sent again (D9): it is due though nothing changed, and goes though the other system refused just this before. Where
    /// <paramref name="alsoWhatTheyHave"/>, it goes even if the other system has just this already, as a message of its own: they lost it. The release
    /// decision is asked like for any send, and one that was never answered keeps its id, so the other side keeps it once.
    /// </summary>
    /// <param name="behindOthers">It is one of many, and lets what changes now go first.</param>
    public void SendAgain(bool alsoWhatTheyHave, bool behindOthers, DateTime nowUtc)
    {
        // One that waits already because it changed keeps its place.
        var keepsItsPlace = DueSinceUtc is not null && !BehindOthers;
        Raise(nowUtc);
        BehindOthers = behindOthers && !keepsItsPlace;
        RefusedDigest = null;
        if (alsoWhatTheyHave)
            SentDigest = null;
    }

    /// <summary>
    /// Whether a worker may take it now: due; quiet for <paramref name="quiet"/>, or due for <paramref name="longest"/> however busy; its next
    /// try reached; and no try under way, or one older than <paramref name="claimTimeout"/>, which was abandoned.
    /// </summary>
    public bool IsReady(DateTime nowUtc, TimeSpan quiet, TimeSpan longest, TimeSpan claimTimeout) =>
        DueSinceUtc is { } due && (RaisedUtc <= nowUtc - quiet || due <= nowUtc - longest)
        && (NextTryUtc is null || NextTryUtc <= nowUtc)
        && (TryingSinceUtc is null || TryingSinceUtc <= nowUtc - claimTimeout);

    /// <summary>
    /// Claims it for one try. A try that was abandoned counts as a failed one: false, and left <see cref="InterfaceSendOutcome.Failed"/>,
    /// when that was the last of <paramref name="tries"/>.
    /// </summary>
    public bool Claim(int tries, DateTime nowUtc)
    {
        if (DueSinceUtc is null)
            throw new InvalidOperationException($"Send state {Id} is not due.");
        if (TryId is not null)
        {
            LastCause = InterfaceFailureCause.OurError;
            LastReason = InterfaceMessage.AbandonedReason;
            if (++Tries >= tries)
            {
                Fail(nowUtc);
                return false;
            }
        }
        TryId = Guid.NewGuid();
        TryingSinceUtc = nowUtc;
        TryRaises = Raises;
        NextTryUtc = null;
        return true;
    }

    /// <summary>
    /// The try ends, true, when the other system has just this already, or refused just this: there is nothing to send. Never while a message
    /// is unanswered, since the other system may have that one instead; and one that gave its place to a message they refused may be what they have still, so then
    /// what they took before it goes again too.
    /// </summary>
    public bool EndIfNothingNew(string digest, DateTime nowUtc)
    {
        EnsureTrying();
        if (PendingMessageId is not null || (digest != RefusedDigest && (digest != SentDigest || UnansweredMessageId is not null)))
            return false;
        // What it refused, it still refuses: the state goes on saying so, in the other system's words unless a look or a try since then put others there.
        if (digest == RefusedDigest)
        {
            var reason = LastCause == InterfaceFailureCause.RecordRefused ? LastReason : null;
            End(InterfaceSendOutcome.Failed, nowUtc);
            LastCause = InterfaceFailureCause.RecordRefused;
            LastReason = reason ?? RefusedBeforeReason;
            return true;
        }
        RefusedDigest = null;
        End(InterfaceSendOutcome.NoChange, nowUtc);
        return true;
    }

    /// <summary>
    /// The message the try is about to hand over, saved before it is: what may have left is known even if the server stops in the middle. The
    /// same content that was handed over and never answered keeps its id.
    /// </summary>
    public InterfaceHandOver HandOver(string digest)
    {
        EnsureTrying();
        if (PendingMessageId is { } pending && PendingDigest == digest)
            return new InterfaceHandOver(pending, Messages, IsNew: false);
        UnansweredMessageId = PendingMessageId ?? UnansweredMessageId;
        PendingMessageId = Guid.NewGuid();
        PendingDigest = digest;
        return new InterfaceHandOver(PendingMessageId.Value, ++Messages, IsNew: true);
    }

    /// <summary>The try ends with the message in the other system.</summary>
    /// <param name="cancels">It only says that the record is off (<see cref="UnheardUntilDelivered"/>).</param>
    public void Delivered(long recordVersion, string? reference, DateTime nowUtc, bool cancels = false)
    {
        EnsureTrying();
        SentMessageId = PendingMessageId ?? throw new InvalidOperationException("Nothing was handed over.");
        SentDigest = PendingDigest;
        SentVersion = recordVersion;
        SentUtc = nowUtc;
        SentReference = Cut(reference, ReferenceMaxLength);
        UnansweredMessageId = null;
        UnheardUntilDelivered &= cancels;
        PendingMessageId = null;
        PendingDigest = null;
        RefusedDigest = null;
        End(InterfaceSendOutcome.Sent, nowUtc);
    }

    /// <summary>The try ends with the other system refusing the record itself (D27): it is not sent again until the record changes or a person acts.</summary>
    public void Refused(string reason, DateTime nowUtc)
    {
        EnsureTrying();
        RefusedDigest = PendingDigest ?? throw new InvalidOperationException("Nothing was handed over.");
        PendingMessageId = null;
        PendingDigest = null;
        End(InterfaceSendOutcome.Failed, nowUtc);
        LastCause = InterfaceFailureCause.RecordRefused;
        LastReason = Cut(reason, ReasonMaxLength);
    }

    /// <summary>
    /// The try ends with the other system keeping a later message about the record, which this row does not know of: a restored backup has forgotten it. They did not
    /// take ours, so it waits for a person as one they refused does, or for the record to change. Its numbering goes on well past theirs, so the next message is the latest.
    /// Until they take that one, what they say of the record is of the one they keep, which can be about somebody an order took off it (<see cref="UnheardUntilDelivered"/>).
    /// </summary>
    public void KeptALaterOne(string reason, DateTime nowUtc)
    {
        // They have something of it, and not what they took last as far as this row knows: a void is told to them, and what they took before goes again.
        UnansweredMessageId ??= PendingMessageId;
        UnheardUntilDelivered = true;
        Refused(reason, nowUtc);
        Messages += NumbersPastUnknown;
    }

    /// <summary>The try ends with nothing sent and nothing to try again: held back, or matched by no rule.</summary>
    public void NothingSent(InterfaceSendOutcome outcome, DateTime nowUtc)
    {
        EnsureTrying();
        if (outcome is not (InterfaceSendOutcome.NotMatched or InterfaceSendOutcome.Withheld))
            throw new ArgumentException("A look that sent nothing found no rule for it, or that it may not go.", nameof(outcome));
        End(outcome, nowUtc);
    }

    /// <summary>
    /// The try failed for now (D27): it is tried again after <paramref name="wait"/>, until <paramref name="tries"/> are used up. One that a
    /// change overtook starts afresh with the change.
    /// </summary>
    public void TryFailed(InterfaceFailureCause cause, string reason, int tries, TimeSpan wait, DateTime nowUtc)
    {
        EnsureTrying();
        var overtaken = Raises != TryRaises;
        TryId = null;
        TryingSinceUtc = null;
        LastCause = cause;
        LastReason = Cut(reason, ReasonMaxLength);
        if (overtaken)
            return;
        if (++Tries >= tries)
            Fail(nowUtc);
        else
            NextTryUtc = nowUtc + wait;
    }

    /// <summary>Gives the claim back without counting a try: the server is stopping, or the record changed under the try.</summary>
    public void GiveBack()
    {
        EnsureTrying();
        TryId = null;
        TryingSinceUtc = null;
    }

    /// <summary>It is never deleted by a person: it goes with its record (an order that removes it), or stays.</summary>
    public override void SoftDelete(Guid userId) =>
        throw new DomainException("interface.send-state.never-deleted", "Where a record stands with a connection is never deleted by itself.");

    private void End(InterfaceSendOutcome outcome, DateTime nowUtc)
    {
        TryId = null;
        TryingSinceUtc = null;
        Tries = 0;
        NextTryUtc = null;
        LastCause = InterfaceFailureCause.None;
        LastReason = null;
        Outcome = outcome;
        OutcomeUtc = nowUtc;
        // What came during the try, it did not see.
        if (Raises == TryRaises)
            DueSinceUtc = null;
        else
            DueSinceUtc = RaisedUtc;
    }

    private void Fail(DateTime nowUtc)
    {
        TryId = null;
        TryingSinceUtc = null;
        NextTryUtc = null;
        DueSinceUtc = null;
        Outcome = InterfaceSendOutcome.Failed;
        OutcomeUtc = nowUtc;
    }

    private void EnsureTrying()
    {
        if (TryId is null)
            throw new InvalidOperationException($"Send state {Id} is not being tried.");
    }

    private static string? Cut(string? text, int length) => text is null || text.Length <= length ? text : text[..length];
}
