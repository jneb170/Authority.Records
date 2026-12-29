using System.Security.Cryptography;
using System.Text;
using Modules.Records.Application.Abstractions.Audit;

namespace Shared.Infrastructure.Audit.Integrity;

/// <summary>
/// A table of the audit trail's own protection, kept in the accounts database (roadmap 1.4 PR 5, D7): not an account,
/// so <c>AccountAuditInterceptor</c> writes no Account row for it. What changes in these tables is recorded by the
/// Integrity rows the integrity services write (an epoch, a break, a verification).
/// </summary>
public interface IAuditIntegrityRecord;

/// <summary>
/// Why an audit key exists: the row MACs and chain hashes, the identifier tokens (D11), the tokens of user names typed
/// at sign-in, which have a key of their own that no lookup holds (PR 5b), or the keyed digests of evidence custody events
/// that their change rows carry (roadmap 1.11, D21). At most 16 characters (<c>AuditKey.Purpose</c>).
/// </summary>
public static class AuditKeyPurposes
{
    public const string Integrity = "integrity";
    public const string Identifier = "identifier";
    public const string UserName = "username";
    public const string Custody = "custody";
}

/// <summary>Where a key's secret is: generated and stored protected here, or in the host's configuration only.</summary>
public static class AuditKeySources
{
    public const string Generated = "Generated";
    public const string Configured = "Configured";
}

/// <summary>
/// One key of the installation's audit key ring (table <c>AuditKeys</c>), of one purpose (<see cref="AuditKeyPurposes"/>):
/// the integrity key, the identifier key, the user-name key or the custody key. A generated key is stored protected by ASP.NET
/// Data Protection (purpose <c>Authority.Records.Audit.Keys</c>, and for the identifier, user-name and custody keys that
/// purpose's own beneath it), so a copy of this database alone cannot read it; a configured one (<c>Audit:IntegrityKey</c> or
/// <c>Audit:IdentifierKey</c>) is never stored, only a check value that tells it apart. A retired key is kept, so what it
/// made (a row's MAC, a token, a custody digest) still checks out or matches while it can be read.
/// </summary>
public sealed class AuditKey : IAuditIntegrityRecord
{
    public Guid Id { get; private set; }
    public string Purpose { get; private set; } = string.Empty;
    public string Source { get; private set; } = string.Empty;

    /// <summary>The key, protected by Data Protection (see the class). Null for a configured key.</summary>
    public string? ProtectedKey { get; private set; }

    /// <summary>
    /// A configured key's check value (an HMAC of a fixed label under the key): which configured key this is, and how a key
    /// of one purpose is refused for the other.
    /// </summary>
    public string? KeyCheck { get; private set; }

    public DateTime CreatedUtc { get; private set; }
    public DateTime? RetiredUtc { get; private set; }

    private AuditKey() { }

    public static AuditKey Generated(string purpose, string protectedKey, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        Purpose = purpose,
        Source = AuditKeySources.Generated,
        ProtectedKey = protectedKey,
        CreatedUtc = nowUtc,
    };

    public static AuditKey Configured(string purpose, string keyCheck, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        Purpose = purpose,
        Source = AuditKeySources.Configured,
        KeyCheck = keyCheck,
        CreatedUtc = nowUtc,
    };

    public void Retire(DateTime nowUtc) => RetiredUtc ??= nowUtc;
}

/// <summary>Why the chain heads moved to a new epoch.</summary>
public static class AuditEpochReasons
{
    /// <summary>The first epoch of an installation, or of one whose records were there before integrity began.</summary>
    public const string IntegrityStarted = "IntegrityStarted";

    /// <summary>
    /// The records database held no row at all at a start (created afresh by the demo's reset, or a restore onto an empty
    /// database), and the epoch before had heads.
    /// </summary>
    public const string RecordsDatabaseEmpty = "RecordsDatabaseEmpty";

    /// <summary>
    /// No epoch was left in the accounts database although integrity had begun (heads, progress or breaks remained, rows
    /// were MAC'd or sealed, or a key was older than an interrupted first start): reported as a break, and begun again with
    /// no legacy window, under the number its remaining heads carry.
    /// </summary>
    public const string EpochsMissing = "EpochsMissing";

    /// <summary>The current integrity key could not be read (the Data Protection keys were lost), so a new one began.</summary>
    public const string KeyUnavailable = "KeyUnavailable";
}

/// <summary>
/// One epoch of the chain heads (table <c>AuditEpochs</c>). Only the heads of the latest epoch whose MAC checks out are
/// compared with the records database; earlier epochs' heads are kept. The first epoch over records written before
/// integrity began names the moment it began: rows older than that and never MAC'd are sealed as legacy, until the
/// sealer has found them all and closes the window.
/// </summary>
public sealed class AuditEpoch : IAuditIntegrityRecord
{
    public int Number { get; private set; }
    public DateTime StartedUtc { get; private set; }
    public string Reason { get; private set; } = string.Empty;

    /// <summary>Rows written before this instant without a MAC are legacy, not unauthenticated inserts.</summary>
    public DateTime? LegacyBeforeUtc { get; private set; }

    /// <summary>When the sealer had sealed every legacy row: from then on a row without a MAC is an unauthenticated insert.</summary>
    public DateTime? LegacySealedUtc { get; private set; }

    public Guid KeyId { get; private set; }
    public string Mac { get; private set; } = string.Empty;

    private AuditEpoch() { }

    public static AuditEpoch Start(int number, DateTime nowUtc, string reason, DateTime? legacyBeforeUtc, AuditIntegrityKey key)
    {
        var epoch = new AuditEpoch
        {
            Number = number,
            StartedUtc = TruncateToMilliseconds(nowUtc),
            Reason = reason,
            LegacyBeforeUtc = legacyBeforeUtc is { } before ? TruncateToMilliseconds(before) : null,
            LegacySealedUtc = legacyBeforeUtc is null ? TruncateToMilliseconds(nowUtc) : null,
        };
        epoch.Sign(key);
        return epoch;
    }

    /// <summary>True while rows written before integrity began may still be sealed as legacy.</summary>
    public bool LegacyWindowOpen => LegacyBeforeUtc is not null && LegacySealedUtc is null;

    public void CloseLegacyWindow(DateTime nowUtc, AuditIntegrityKey key)
    {
        LegacySealedUtc ??= TruncateToMilliseconds(nowUtc);
        Sign(key);
    }

    public byte[] Canonical(Guid keyId) => new AuditCanonical.Writer(AuditCanonical.EpochLabel)
        .Number("Number", Number)
        .Time("StartedUtc", StartedUtc)
        .Text("Reason", Reason)
        .Time("LegacyBeforeUtc", LegacyBeforeUtc)
        .Time("LegacySealedUtc", LegacySealedUtc)
        .Id("KeyId", keyId)
        .ToArray();

    private void Sign(AuditIntegrityKey key)
    {
        KeyId = key.Id;
        Mac = key.Mac(Canonical(key.Id));
    }

    internal static DateTime TruncateToMilliseconds(DateTime value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
}

/// <summary>
/// How far one chain was sealed in one epoch (table <c>AuditChainHeads</c>): its last sequence and that row's hash, MAC'd.
/// Kept in the other database, so deleting the newest rows of a chain, or a whole chain, from the records database is
/// found: the head is then ahead of the table, or has no table at all. It also keeps the first sequence sealed in the
/// epoch: every row from there on was sealed with a key this epoch can read, so one that names another is altered.
/// </summary>
public sealed class AuditChainHead : IAuditIntegrityRecord
{
    public string ChainId { get; private set; } = string.Empty;
    public int Epoch { get; private set; }

    /// <summary>The first sequence sealed in this epoch. Rows before it were sealed in an earlier one.</summary>
    public long FirstSequence { get; private set; }

    public long Sequence { get; private set; }
    public string Hash { get; private set; } = string.Empty;
    public DateTime UpdatedUtc { get; private set; }
    public Guid KeyId { get; private set; }
    public string Mac { get; private set; } = string.Empty;

    private AuditChainHead() { }

    public static AuditChainHead Create(string chainId, int epoch, long firstSequence) =>
        new() { ChainId = chainId, Epoch = epoch, FirstSequence = firstSequence };

    public void MoveTo(long sequence, string hash, DateTime nowUtc, AuditIntegrityKey key)
    {
        Sequence = sequence;
        Hash = hash;
        UpdatedUtc = AuditEpoch.TruncateToMilliseconds(nowUtc);
        KeyId = key.Id;
        Mac = key.Mac(Canonical(key.Id));
    }

    public byte[] Canonical(Guid keyId) => new AuditCanonical.Writer(AuditCanonical.HeadLabel)
        .Text("ChainId", ChainId)
        .Number("Epoch", Epoch)
        .Number("FirstSequence", FirstSequence)
        .Number("Sequence", Sequence)
        .Text("Hash", Hash)
        .Id("KeyId", keyId)
        .ToArray();
}

/// <summary>
/// How far the verifier has checked one chain in one epoch (table <c>AuditChainVerifications</c>), so a daily run reads
/// only new rows. MAC'd, so a change to it here cannot put off the weekly check in full: one that fails its MAC is a break,
/// and the chain is checked from its start.
/// </summary>
public sealed class AuditChainVerification : IAuditIntegrityRecord
{
    public string ChainId { get; private set; } = string.Empty;
    public int Epoch { get; private set; }
    public long VerifiedSequence { get; private set; }
    public string? VerifiedHash { get; private set; }
    public DateTime VerifiedUtc { get; private set; }
    public DateTime FullVerifiedUtc { get; private set; }
    public Guid KeyId { get; private set; }
    public string Mac { get; private set; } = string.Empty;

    private AuditChainVerification() { }

    public static AuditChainVerification Create(string chainId, int epoch) => new() { ChainId = chainId, Epoch = epoch };

    public void Record(long sequence, string? hash, DateTime nowUtc, bool full, AuditIntegrityKey key)
    {
        VerifiedSequence = sequence;
        VerifiedHash = hash;
        VerifiedUtc = AuditEpoch.TruncateToMilliseconds(nowUtc);
        if (full)
            FullVerifiedUtc = VerifiedUtc;
        KeyId = key.Id;
        Mac = key.Mac(Canonical(key.Id));
    }

    public byte[] Canonical(Guid keyId) => new AuditCanonical.Writer(AuditCanonical.VerificationLabel)
        .Text("ChainId", ChainId)
        .Number("Epoch", Epoch)
        .Number("VerifiedSequence", VerifiedSequence)
        .Text("VerifiedHash", VerifiedHash)
        .Time("VerifiedUtc", VerifiedUtc)
        .Time("FullVerifiedUtc", FullVerifiedUtc)
        .Id("KeyId", keyId)
        .ToArray();
}

/// <summary>
/// How far retention removed the start of one access chain (table <c>AuditChainCheckpoints</c>, roadmap 1.4 PR 5d): every
/// entry up to <see cref="PurgedThroughSequence"/> may be gone, and the entry there had <see cref="HashAtSequence"/>, so the
/// first entry left continues from it. Kept in the accounts database and MAC'd, so rows deleted from the start of a chain
/// with no checkpoint of the application's behind them are still missing rows. Written before the rows are removed, so a
/// purge that stops partway leaves rows the checkpoint covers, never a gap it does not.
/// </summary>
public sealed class AuditChainCheckpoint : IAuditIntegrityRecord
{
    public string ChainId { get; private set; } = string.Empty;

    /// <summary>The epoch it was written in. It holds for the epochs over the same records database (a new key's epoch keeps
    /// the table), never for one that began on an empty records database, whose chains start again at 1.</summary>
    public int Epoch { get; private set; }

    public long PurgedThroughSequence { get; private set; }
    public string HashAtSequence { get; private set; } = string.Empty;

    /// <summary>The entries removed with it: those after the checkpoint before it, up to and including this one's.</summary>
    public long RowsPurged { get; private set; }

    /// <summary>Every entry removed occurred before this, under <see cref="RetentionDays"/>.</summary>
    public DateTime CutoffUtc { get; private set; }

    public int RetentionDays { get; private set; }
    public DateTime PurgedAtUtc { get; private set; }
    public Guid KeyId { get; private set; }
    public string Mac { get; private set; } = string.Empty;

    private AuditChainCheckpoint() { }

    public static AuditChainCheckpoint Create(
        string chainId, int epoch, long purgedThroughSequence, string hashAtSequence, long rowsPurged, DateTime cutoffUtc,
        int retentionDays, DateTime nowUtc, AuditIntegrityKey key)
    {
        var checkpoint = new AuditChainCheckpoint
        {
            ChainId = chainId,
            Epoch = epoch,
            PurgedThroughSequence = purgedThroughSequence,
            HashAtSequence = hashAtSequence,
            RowsPurged = rowsPurged,
            CutoffUtc = AuditEpoch.TruncateToMilliseconds(cutoffUtc),
            RetentionDays = retentionDays,
            PurgedAtUtc = AuditEpoch.TruncateToMilliseconds(nowUtc),
            KeyId = key.Id,
        };
        checkpoint.Mac = key.Mac(checkpoint.Canonical(key.Id));
        return checkpoint;
    }

    public byte[] Canonical(Guid keyId) => new AuditCanonical.Writer(AuditCanonical.CheckpointLabel)
        .Text("ChainId", ChainId)
        .Number("Epoch", Epoch)
        .Number("PurgedThroughSequence", PurgedThroughSequence)
        .Text("HashAtSequence", HashAtSequence)
        .Number("RowsPurged", RowsPurged)
        .Time("CutoffUtc", CutoffUtc)
        .Number("RetentionDays", RetentionDays)
        .Time("PurgedAtUtc", PurgedAtUtc)
        .Id("KeyId", keyId)
        .ToArray();
}

/// <summary>
/// The retention one access chain is kept under (table <c>AuditRetentionStates</c>, roadmap 1.4 PR 5d): the days retention
/// applies, and a cut saved but not yet applied with when retention first saw it. A longer period applies at once; a cut
/// applies once it has waited <see cref="AuditRetention.CutDelay"/>, so nobody can shorten retention and remove their own
/// entries the same day. MAC'd, so the wait cannot be shortened here by hand.
/// </summary>
public sealed class AuditRetentionState : IAuditIntegrityRecord
{
    public string ChainId { get; private set; } = string.Empty;
    public int AppliedDays { get; private set; }
    public int? PendingDays { get; private set; }
    public DateTime? PendingSinceUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public Guid KeyId { get; private set; }
    public string Mac { get; private set; } = string.Empty;

    private AuditRetentionState() { }

    public static AuditRetentionState Create(string chainId) => new() { ChainId = chainId };

    public void Set(int appliedDays, int? pendingDays, DateTime? pendingSinceUtc, DateTime nowUtc, AuditIntegrityKey key)
    {
        AppliedDays = appliedDays;
        PendingDays = pendingDays;
        PendingSinceUtc = pendingSinceUtc is { } since ? AuditEpoch.TruncateToMilliseconds(since) : null;
        UpdatedUtc = AuditEpoch.TruncateToMilliseconds(nowUtc);
        KeyId = key.Id;
        Mac = key.Mac(Canonical(key.Id));
    }

    public byte[] Canonical(Guid keyId) => new AuditCanonical.Writer(AuditCanonical.RetentionLabel)
        .Text("ChainId", ChainId)
        .Number("AppliedDays", AppliedDays)
        .Number("PendingDays", PendingDays)
        .Time("PendingSinceUtc", PendingSinceUtc)
        .Time("UpdatedUtc", UpdatedUtc)
        .Id("KeyId", keyId)
        .ToArray();
}

/// <summary>The kinds of break the sealer and the verifier report (spec, "Breaks").</summary>
public static class AuditBreakKinds
{
    /// <summary>The row's content (record, message, payload, subjects) no longer matches its digest.</summary>
    public const string AlteredContent = "AlteredContent";

    /// <summary>Another column, the digest, the MAC or the chain hash no longer checks out, or the row names no known key.</summary>
    public const string AlteredRow = "AlteredRow";

    /// <summary>A row reached the sealer without a valid MAC: written by something other than this application.</summary>
    public const string UnauthenticatedInsert = "UnauthenticatedInsert";

    /// <summary>Sequence numbers are missing inside the chain, or before its first remaining row.</summary>
    public const string MissingRows = "MissingRows";

    /// <summary>The chain ends before its head in the accounts database: its newest rows were deleted.</summary>
    public const string DeletedTail = "DeletedTail";

    /// <summary>A head names a chain the records database no longer has.</summary>
    public const string DeletedChain = "DeletedChain";

    /// <summary>A head, an epoch or the verifier's progress in the accounts database fails its MAC.</summary>
    public const string AlteredHead = "AlteredHead";

    /// <summary>Rows MAC'd with a key that can no longer be read (the Data Protection keys were lost): they cannot be checked.</summary>
    public const string KeyUnavailable = "KeyUnavailable";
}

/// <summary>
/// A break the sealer or the verifier found (table <c>AuditChainBreaks</c>), once: <c>(ChainId, Epoch, Sequence, Kind)</c>
/// is unique, so a break found again by a later run is not reported twice. MAC'd, so a break cannot be marked acknowledged
/// here by hand. Acknowledging one, with a reason, through its alert (PR 5e: <c>audit.manage</c> for an agency's access log,
/// <c>super.audit-manage</c> for a shared one) records it as a known exception: the verifier keeps checking every row before
/// and after it and reports it as acknowledged, and retention may remove the entries after it once they are past the cutoff
/// (the owner's ruling of 8 December 2026). The record stays.
/// </summary>
public sealed class AuditChainBreak : IAuditIntegrityRecord
{
    public Guid Id { get; private set; }
    public string ChainId { get; private set; } = string.Empty;
    public int Epoch { get; private set; }
    public long Sequence { get; private set; }
    public string Kind { get; private set; } = string.Empty;
    public DateTime DetectedUtc { get; private set; }

    /// <summary>What was found, for the investigator: a row's id, a range, what its MAC was. Never a key.</summary>
    public string? Detail { get; private set; }

    public DateTime? AcknowledgedUtc { get; private set; }
    public Guid? AcknowledgedByUserId { get; private set; }
    public string? AcknowledgedReason { get; private set; }

    /// <summary>
    /// For a gap (missing rows, a deleted tail or chain, PR 5e), the last entry it is known to take in: the entry before the
    /// first one left after it, or the furthest the chain was known to reach. An acknowledgement covers the gap this far and
    /// no further, so rows deleted after it are a break of their own. Null for any other kind, and for a gap recorded
    /// before PR 5e (taken as covering its own entry only). Covered by <see cref="ScopeMac"/>.
    /// </summary>
    public long? ThroughSequence { get; private set; }

    /// <summary>
    /// For a break at an entry (an altered or inserted row, PR 5e), the state of the rows at that place when the break was last
    /// found open (<see cref="AuditIntegrityReads.FingerprintAtAsync"/>): an acknowledgement covers them as they were, and the
    /// rows changed again after it reopen the break. Covered by <see cref="ScopeMac"/>.
    /// </summary>
    public string? EntryFingerprint { get; private set; }

    public Guid KeyId { get; private set; }
    public string Mac { get; private set; } = string.Empty;

    /// <summary>
    /// The MAC of how far the break reaches and of the rows it was found in (<see cref="ScopeCanonical"/>), with
    /// <see cref="KeyId"/>, beside <see cref="Mac"/>, whose form is unchanged since PR 5a: an image from before PR 5e still finds
    /// every record genuine after a rollback, and an acknowledgement whose scope does not check out covers nothing past the
    /// break's own entry.
    /// </summary>
    public string? ScopeMac { get; private set; }

    private AuditChainBreak() { }

    public static AuditChainBreak Detected(
        string chainId, int epoch, long sequence, string kind, string? detail, DateTime nowUtc, AuditIntegrityKey key,
        long? throughSequence = null, string? entryFingerprint = null)
    {
        var found = new AuditChainBreak
        {
            Id = Guid.NewGuid(),
            ChainId = chainId,
            Epoch = epoch,
            Sequence = sequence,
            Kind = kind,
            Detail = Cut(detail),
            DetectedUtc = AuditEpoch.TruncateToMilliseconds(nowUtc),
            ThroughSequence = throughSequence,
            EntryFingerprint = entryFingerprint,
        };
        found.Sign(key);
        return found;
    }

    /// <summary>The last entry the gap takes in: as recorded when its scope checks out, its own entry otherwise.</summary>
    public long ThroughWhen(bool scopeChecksOut) =>
        scopeChecksOut && ThroughSequence is { } through && through > Sequence ? through : Sequence;

    /// <summary>A gap not yet acknowledged found reaching further: the same break, recorded as far as it now reaches.</summary>
    public void Extend(long throughSequence, AuditIntegrityKey key)
    {
        ThroughSequence = throughSequence;
        Sign(key);
    }

    /// <summary>
    /// A break not yet acknowledged whose scope does not check out (altered by hand, or never set: a record from before PR 5e):
    /// its scope is set again from what was found now, never from the values it held, which cannot be trusted.
    /// </summary>
    public void ResetScope(long? throughSequence, string? entryFingerprint, AuditIntegrityKey key)
    {
        ThroughSequence = throughSequence;
        EntryFingerprint = entryFingerprint;
        Sign(key);
    }

    /// <summary>A break not yet acknowledged found again with its rows in another state: recorded as they are now.</summary>
    public void Pin(string entryFingerprint, AuditIntegrityKey key)
    {
        EntryFingerprint = entryFingerprint;
        Sign(key);
    }

    /// <summary>
    /// An acknowledged break whose rows changed after the acknowledgement (or whose scope no longer checks out): open again,
    /// recorded as it is now; the earlier acknowledgement stays in the trail (its <c>AlertAcknowledged</c> row) and its alert.
    /// </summary>
    public void Reopen(string? entryFingerprint, long? throughSequence, string note, AuditIntegrityKey key)
    {
        AcknowledgedUtc = null;
        AcknowledgedByUserId = null;
        AcknowledgedReason = null;
        EntryFingerprint = entryFingerprint;
        ThroughSequence = throughSequence;
        Detail = Cut(note + " " + Detail);
        Sign(key);
    }

    /// <summary>Records the break as a known exception, MAC'd again with the current key.</summary>
    public void Acknowledge(Guid? userId, string reason, DateTime nowUtc, AuditIntegrityKey key)
    {
        AcknowledgedUtc = AuditEpoch.TruncateToMilliseconds(nowUtc);
        AcknowledgedByUserId = userId;
        AcknowledgedReason = reason;
        Sign(key);
    }

    private void Sign(AuditIntegrityKey key)
    {
        KeyId = key.Id;
        Mac = key.Mac(Canonical(key.Id));
        ScopeMac = key.Mac(ScopeCanonical(key.Id));
    }

    private static string? Cut(string? detail) => detail is { Length: > 512 } ? detail[..512] : detail;

    /// <summary>The form <see cref="Mac"/> covers, unchanged since PR 5a.</summary>
    public byte[] Canonical(Guid keyId) => new AuditCanonical.Writer(AuditCanonical.BreakLabel)
        .Id("Id", Id)
        .Text("ChainId", ChainId)
        .Number("Epoch", Epoch)
        .Number("Sequence", Sequence)
        .Text("Kind", Kind)
        .Time("DetectedUtc", DetectedUtc)
        .Text("Detail", Detail)
        .Time("AcknowledgedUtc", AcknowledgedUtc)
        .Id("AcknowledgedByUserId", AcknowledgedByUserId)
        .Text("AcknowledgedReason", AcknowledgedReason)
        .Id("KeyId", keyId)
        .ToArray();

    /// <summary>The form <see cref="ScopeMac"/> covers: the break's place, its extent and rows, and its acknowledgement.</summary>
    public byte[] ScopeCanonical(Guid keyId) => new AuditCanonical.Writer(AuditCanonical.BreakScopeLabel)
        .Id("Id", Id)
        .Text("ChainId", ChainId)
        .Number("Epoch", Epoch)
        .Number("Sequence", Sequence)
        .Text("Kind", Kind)
        .Number("ThroughSequence", ThroughSequence)
        .Text("EntryFingerprint", EntryFingerprint)
        .Time("AcknowledgedUtc", AcknowledgedUtc)
        .Id("KeyId", keyId)
        .ToArray();
}

/// <summary>Why a row was sealed without a write-time MAC that checked out (<c>AuditLogReadModel.SealFlag</c>).</summary>
public static class AuditSealFlags
{
    /// <summary>Written before integrity began; MAC'd when it was sealed, so it cannot change unseen from then on.</summary>
    public const string Legacy = "Legacy";

    /// <summary>
    /// Reached the sealer without a valid MAC: inserted, or changed before it was sealed, by something other than this
    /// application. Sealed all the same, so it cannot be hidden, with a MAC of the row as found, and reported as a break.
    /// </summary>
    public const string Unauthenticated = "Unauthenticated";

    /// <summary>Its MAC was made with a key that cannot be read now, so it could not be checked when it was sealed.</summary>
    public const string Unverified = "Unverified";
}

/// <summary>
/// An alert on the audit trail (table <c>AuditAlerts</c>, roadmap 1.4 PR 5e; spec, "Alerting"; CJIS AU-5): a failed audit
/// write, the sealer behind, a break, an audit key that cannot be read, or the verifier overdue. Kept in the accounts
/// database, so it survives a restart and does not depend on the records database that may be failing. One is open at a
/// time for each kind, log and break, and for each thing told to one agency (<see cref="OpenKey"/>, unique): seen again, it is refreshed (<see cref="LastSeenUtc"/>,
/// <see cref="Count"/>). It stays open until acknowledged with a reason. MAC'd (its identity and acknowledgement), so it
/// cannot be marked acknowledged here by hand: one whose MAC does not check out stays open.
/// </summary>
public sealed class AuditAlert : IAuditIntegrityRecord
{
    public const int DetailLength = 512;
    public const int OpenKeyLength = 200;

    public Guid Id { get; private set; }
    public string Kind { get; private set; } = string.Empty;

    /// <summary>The log it is about (a chain id), or null for the audit trail as a whole (the sealer, the verifier, a key).</summary>
    public string? ChainId { get; private set; }

    /// <summary>The break it is about (<see cref="AuditChainBreak.Id"/>), for a <c>Break</c> alert.</summary>
    public Guid? BreakId { get; private set; }

    /// <summary>What was seen first, for the reader: never a key, a secret, an identifier or an exception's message.</summary>
    public string? Detail { get; private set; }

    public DateTime OpenedUtc { get; private set; }
    public DateTime LastSeenUtc { get; private set; }

    /// <summary>How many times it was seen while open, the first included.</summary>
    public int Count { get; private set; }

    public DateTime? AcknowledgedUtc { get; private set; }
    public Guid? AcknowledgedByUserId { get; private set; }
    public string? AcknowledgedReason { get; private set; }

    /// <summary>While open, its kind, log and break (<see cref="KeyFor"/>): unique, so a second is never opened beside it. Null once acknowledged.</summary>
    public string? OpenKey { get; private set; }

    /// <summary>When the webhook (<c>Audit:AlertWebhookUrl</c>) took it; not MAC'd.</summary>
    public DateTime? NotifiedUtc { get; private set; }

    public int NotifyAttempts { get; private set; }
    public DateTime? NextNotifyUtc { get; private set; }

    /// <summary>The key of <see cref="Mac"/>; empty when no integrity key could be read when it opened.</summary>
    public Guid KeyId { get; private set; }

    public string Mac { get; private set; } = string.Empty;

    private AuditAlert() { }

    /// <summary>
    /// The key under which one alert is open at a time. A kind that says a state (the sealer is behind) has one for each log, and a break one for
    /// each break. A kind that tells an agency of something that happened (<see cref="AuditAlertKinds.IsToldToTheAgencyAlone"/>) has one for each thing it
    /// says: a second would otherwise only raise the first one's count, and what it is about would be lost.
    /// </summary>
    public static string KeyFor(string kind, string? chainId, Guid? breakId, string? detail) =>
        $"{kind}|{chainId}|{(breakId is { } id ? id.ToString("D") : "")}"
        + (AuditAlertKinds.IsToldToTheAgencyAlone(kind) && detail is not null
            ? $"|{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(detail)).AsSpan(0, 16))}"
            : string.Empty);

    /// <summary>
    /// A new alert. With no <paramref name="key"/> (none could be read: an alert must open all the same) it is not MAC'd, and
    /// reads as open until acknowledged under a key.
    /// </summary>
    public static AuditAlert Open(string kind, string? chainId, Guid? breakId, string? detail, DateTime nowUtc, AuditIntegrityKey? key)
    {
        var at = AuditEpoch.TruncateToMilliseconds(nowUtc);
        var alert = new AuditAlert
        {
            Id = Guid.NewGuid(),
            Kind = kind,
            ChainId = chainId,
            BreakId = breakId,
            Detail = detail is { Length: > DetailLength } ? detail[..DetailLength] : detail,
            OpenedUtc = at,
            LastSeenUtc = at,
            Count = 1,
            OpenKey = KeyFor(kind, chainId, breakId, detail),
        };
        alert.Sign(key);
        return alert;
    }

    /// <summary>Seen again while open.</summary>
    public void Refresh(DateTime nowUtc)
    {
        var at = AuditEpoch.TruncateToMilliseconds(nowUtc);
        if (at > LastSeenUtc)
            LastSeenUtc = at;
        Count = Count == int.MaxValue ? Count : Count + 1;
    }

    public void Acknowledge(Guid? userId, string reason, DateTime nowUtc, AuditIntegrityKey key)
    {
        AcknowledgedUtc = AuditEpoch.TruncateToMilliseconds(nowUtc);
        AcknowledgedByUserId = userId;
        AcknowledgedReason = reason;
        OpenKey = null;
        Sign(key);
    }

    /// <summary>
    /// Closes an alert whose record did not check out (altered by hand, or opened unsigned), by Super: signed now with what
    /// it says, so its detail first says that, and nothing it names is taken as the application's.
    /// </summary>
    public void AcknowledgeAltered(Guid? userId, string reason, DateTime nowUtc, AuditIntegrityKey key)
    {
        const string note = "(Its record did not match its MAC when it was acknowledged.) ";
        var marked = note + Detail;
        Detail = marked.Length > DetailLength ? marked[..DetailLength] : marked;
        Acknowledge(userId, reason, nowUtc, key);
    }

    /// <summary>Takes the open key off an alert that is not open (it was put back by hand), so a new one can open.</summary>
    public void ReleaseOpenKey() => OpenKey = null;

    public void Notified(DateTime nowUtc)
    {
        NotifiedUtc = AuditEpoch.TruncateToMilliseconds(nowUtc);
        NextNotifyUtc = null;
    }

    public void NotifyFailed(DateTime nextUtc)
    {
        NotifyAttempts = NotifyAttempts == int.MaxValue ? NotifyAttempts : NotifyAttempts + 1;
        NextNotifyUtc = AuditEpoch.TruncateToMilliseconds(nextUtc);
    }

    public byte[] Canonical(Guid keyId) => new AuditCanonical.Writer(AuditCanonical.AlertLabel)
        .Id("Id", Id)
        .Text("Kind", Kind)
        .Text("ChainId", ChainId)
        .Id("BreakId", BreakId)
        .Text("Detail", Detail)
        .Time("OpenedUtc", OpenedUtc)
        .Time("AcknowledgedUtc", AcknowledgedUtc)
        .Id("AcknowledgedByUserId", AcknowledgedByUserId)
        .Text("AcknowledgedReason", AcknowledgedReason)
        .Id("KeyId", keyId)
        .ToArray();

    private void Sign(AuditIntegrityKey? key)
    {
        KeyId = key?.Id ?? Guid.Empty;
        Mac = key is null ? string.Empty : key.Mac(Canonical(key.Id));
    }
}

/// <summary>
/// When the verifier last completed a run over every chain (table <c>AuditVerifierRuns</c>, roadmap 1.4 PR 5e), so a run
/// that has not completed in 48 hours opens an alert even across restarts. One row per kind of run; MAC'd, so it cannot be
/// moved forward here by hand to put the alert off: one whose MAC does not check out counts as no run.
/// </summary>
public sealed class AuditVerifierRun : IAuditIntegrityRecord
{
    /// <summary>The daily run (and the weekly check in full), over every chain.</summary>
    public const string Scheduled = "scheduled";

    public string Name { get; private set; } = string.Empty;
    public DateTime CompletedUtc { get; private set; }
    public int Epoch { get; private set; }
    public int Chains { get; private set; }
    public long Entries { get; private set; }
    public int Breaks { get; private set; }
    public Guid KeyId { get; private set; }
    public string Mac { get; private set; } = string.Empty;

    private AuditVerifierRun() { }

    public static AuditVerifierRun Create(string name) => new() { Name = name };

    public void Record(int epoch, int chains, long entries, int breaks, DateTime nowUtc, AuditIntegrityKey key)
    {
        CompletedUtc = AuditEpoch.TruncateToMilliseconds(nowUtc);
        Epoch = epoch;
        Chains = chains;
        Entries = entries;
        Breaks = breaks;
        KeyId = key.Id;
        Mac = key.Mac(Canonical(key.Id));
    }

    public byte[] Canonical(Guid keyId) => new AuditCanonical.Writer(AuditCanonical.VerifierRunLabel)
        .Text("Name", Name)
        .Time("CompletedUtc", CompletedUtc)
        .Number("Epoch", Epoch)
        .Number("Chains", Chains)
        .Number("Entries", Entries)
        .Number("Breaks", Breaks)
        .Id("KeyId", keyId)
        .ToArray();
}
