namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// The kinds of audit alert (roadmap 1.4 PR 5e; spec, "Alerting"). An alert opens, or refreshes when one of its kind is already
/// open for the same log (and, for a break, the same break), and stays open until an audit manager acknowledges it with a
/// reason (CJIS AU-5).
/// </summary>
public static class AuditAlertKinds
{
    /// <summary>An audit row could not be written: a read was refused (D9) or a change went on without its access row (D10).</summary>
    public const string WriteFailed = "WriteFailed";

    /// <summary>Audit rows have waited more than <see cref="AuditAlertThresholds.SealerBehind"/> for the sealer.</summary>
    public const string SealerBehind = "SealerBehind";

    /// <summary>The sealer or the verifier found a break in a chain.</summary>
    public const string Break = "Break";

    /// <summary>An audit key could not be read (the Data Protection keys were lost, or a configured key changed).</summary>
    public const string KeyUnavailable = "KeyUnavailable";

    /// <summary>The verifier has not completed a run in <see cref="AuditAlertThresholds.VerifierOverdue"/>.</summary>
    public const string VerifierOverdue = "VerifierOverdue";

    /// <summary>
    /// Records that a court order had removed are back, or are without the mark it put on them, as after a restored backup, and somebody has to
    /// know of it, or to deal with them or with the journal of carried-out orders (roadmap 1.20, D29).
    /// </summary>
    public const string RestoredRecords = "RestoredRecords";

    /// <summary>
    /// A case that somebody opened on a report a restored backup had brought back went with that report when the order's removal was repeated
    /// (roadmap 1.20 PR 4d-2; the owner, 28 December 2026). A kind of its own, so that what it says of the case is read while another
    /// <see cref="RestoredRecords"/> alert is open, and one alert for each thing told. Opened on the agency's own log. Its description says nothing of a court order: whoever may read
    /// the log's state reads that, and what the alert says is for those who manage the log.
    /// </summary>
    public const string RestoredCaseRemoved = "RestoredCaseRemoved";

    /// <summary>
    /// Another agency's court order removed a name record, or removed it again after a restore, and this agency's own log of a print of it stays (the same
    /// ruling): a print made while a backup had the record back, or while the order was being carried out. Opened on
    /// this agency's own log, and described as <see cref="RestoredCaseRemoved"/> is.
    /// </summary>
    public const string RemovedRecordInPrintLog = "RemovedRecordInPrintLog";

    public static readonly IReadOnlyList<string> All =
        [WriteFailed, SealerBehind, Break, KeyUnavailable, VerifierOverdue, RestoredRecords, RestoredCaseRemoved, RemovedRecordInPrintLog];

    /// <summary>The kind as a reader sees it.</summary>
    public static string Describe(string kind) => kind switch
    {
        WriteFailed => "An audit entry could not be written",
        SealerBehind => "The audit sealer is behind",
        Break => "A break in an audit log",
        KeyUnavailable => "An audit key cannot be read",
        VerifierOverdue => "The audit verification is overdue",
        RestoredRecords => "Records were not as a court order left them",
        RestoredCaseRemoved => "A case went with its report after a backup was restored",
        RemovedRecordInPrintLog => "A record your agency printed is no longer there",
        _ => kind,
    };

    /// <summary>
    /// Whether what the alert says is for the agency's administrators alone, so that the host's log, which its operator reads, does not repeat it: it
    /// names somebody of the agency, or what the agency printed. Each such alert tells of something that happened, so each thing told has an alert of its own.
    /// </summary>
    public static bool IsToldToTheAgencyAlone(string kind) => kind is RestoredCaseRemoved or RemovedRecordInPrintLog;
}

/// <summary>When a lag becomes an alert (spec, "Alerting").</summary>
public static class AuditAlertThresholds
{
    public static readonly TimeSpan SealerBehind = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan VerifierOverdue = TimeSpan.FromHours(48);
}

/// <summary>
/// The audit chains by name (D8): <c>records:{jurisdiction}</c> and <c>records:system</c> for change, account and integrity
/// rows, <c>access:{jurisdiction}:{agency}</c> for an agency's access rows, <c>access:system</c> for rows with no agency. Any
/// other name a break is filed under (the epochs, a row that cannot be read) is the system's integrity records.
/// </summary>
public static class AuditChainNames
{
    public const string RecordsSystem = "records:system";
    public const string AccessSystem = "access:system";

    /// <summary>What an alert about one audit key (its purpose: integrity, identifier, username, custody) is filed under: no log.</summary>
    public static string Key(string purpose) => $"key:{purpose}";

    /// <summary>
    /// The jurisdiction and agency a chain belongs to. Only a <c>records:</c> or <c>access:</c> chain has one; an agency only
    /// an <c>access:</c> chain of a jurisdiction. Anything else (and no chain at all) is the system's.
    /// </summary>
    public static (Guid? JurisdictionId, Guid? AgencyId) Owner(string? chainId)
    {
        if (chainId is null)
            return (null, null);
        var parts = chainId.Split(':');
        if (parts[0] is not ("records" or "access"))
            return (null, null);
        Guid? jurisdiction = parts.Length > 1 && Guid.TryParse(parts[1], out var j) ? j : null;
        Guid? agency = parts[0] == "access" && parts.Length > 2 && Guid.TryParse(parts[2], out var a) ? a : null;
        return (jurisdiction, jurisdiction is null ? null : agency);
    }

    /// <summary>
    /// True for one agency's own access log, which that agency's audit managers acknowledge (D20). Every other log is shared:
    /// a jurisdiction's change log, the system's logs and the integrity records, whose breaks and alerts Super acknowledges.
    /// </summary>
    public static bool IsAgencyLog(string? chainId) => Owner(chainId).AgencyId is not null;

    /// <summary>The log as a reader sees it, naming no jurisdiction or agency.</summary>
    public static string Describe(string? chainId) => chainId switch
    {
        null => "the audit trail as a whole",
        RecordsSystem => "the system's change log",
        AccessSystem => "the system's access log",
        _ when chainId.StartsWith("records:", StringComparison.Ordinal) => "the jurisdiction's change log",
        _ when chainId.StartsWith("access:", StringComparison.Ordinal) => "the agency's access log",
        _ when chainId.StartsWith("key:", StringComparison.Ordinal) => "the audit trail as a whole",
        _ => "the integrity records",
    };
}

/// <summary>
/// What a status reads or an acknowledgement may touch: one agency's (its own access log, with the shared logs for their
/// health) or, with no agency, everything (Super).
/// </summary>
public sealed record AuditIntegrityScope(Guid? JurisdictionId, Guid? AgencyId)
{
    public static AuditIntegrityScope Everything { get; } = new(null, null);

    public static AuditIntegrityScope Agency(Guid jurisdictionId, Guid agencyId) => new(jurisdictionId, agencyId);

    public bool IsEverything => AgencyId is null;

    /// <summary>True when an alert or break on <paramref name="chainId"/> is this scope's to acknowledge (D20).</summary>
    public bool Acknowledges(string? chainId)
    {
        var (jurisdiction, agency) = AuditChainNames.Owner(chainId);
        return IsEverything ? agency is null : agency == AgencyId && jurisdiction == JurisdictionId;
    }

    /// <summary>
    /// True when a chain is read for this scope at all: everything for Super; for an agency its own access log and the
    /// shared logs it is part of (its jurisdiction's change log, the system's logs, the integrity records), never another
    /// agency's access log or another jurisdiction's change log.
    /// </summary>
    public bool Reads(string? chainId)
    {
        if (IsEverything)
            return true;
        var (jurisdiction, agency) = AuditChainNames.Owner(chainId);
        return jurisdiction is null || (jurisdiction == JurisdictionId && (agency is null || agency == AgencyId));
    }
}

/// <summary>One break as the accounts database records it.</summary>
/// <param name="RecordChecksOut">The record's MAC checks out with a key that can be read: its acknowledgement can be trusted.</param>
/// <param name="ThroughSequence">For a gap, the last entry it is recorded as taking in (an acknowledgement covers it this far).</param>
public sealed record AuditBreakState(
    Guid Id, string ChainId, int Epoch, long Sequence, string Kind, DateTime DetectedUtc, string? Detail,
    DateTime? AcknowledgedUtc, Guid? AcknowledgedByUserId, string? AcknowledgedReason, bool RecordChecksOut,
    long? ThroughSequence = null)
{
    /// <summary>Acknowledged as a known exception, by a record that can be trusted.</summary>
    public bool Acknowledged => AcknowledgedUtc is not null && RecordChecksOut;
}

/// <summary>One chain in the current epoch: how far it is sealed and verified, and where retention removed its start.</summary>
/// <param name="UnacknowledgedBreaks">How many of its breaks have no acknowledgement, counted in full.</param>
/// <param name="Breaks">Its newest breaks, open and acknowledged, as many as are read to be shown.</param>
public sealed record AuditChainState(
    string ChainId, long? SealedThrough, DateTime? SealedUtc, long? VerifiedThrough, DateTime? VerifiedUtc,
    DateTime? FullVerifiedUtc, long? PurgedThrough, int UnacknowledgedBreaks, IReadOnlyList<AuditBreakState> Breaks);

/// <summary>One alert as the accounts database records it.</summary>
/// <param name="RecordChecksOut">The record's MAC checks out with a key that can be read: its acknowledgement can be trusted.</param>
public sealed record AuditAlertState(
    Guid Id, string Kind, string? ChainId, Guid? BreakId, string? Detail, DateTime OpenedUtc, DateTime LastSeenUtc, int Count,
    DateTime? AcknowledgedUtc, Guid? AcknowledgedByUserId, string? AcknowledgedReason, bool RecordChecksOut)
{
    /// <summary>Open until acknowledged by a record that can be trusted: one altered by hand stays open.</summary>
    public bool Open => AcknowledgedUtc is null || !RecordChecksOut;
}

/// <summary>The audit trail's integrity as one scope sees it, before the application decides what the reader is shown.</summary>
/// <param name="Epoch">The current epoch.</param>
/// <param name="Chains">The scope's chains with a head, progress or break in the current epoch.</param>
/// <param name="Alerts">The scope's open alerts.</param>
/// <param name="LastVerificationUtc">When the verifier last completed a run over every chain.</param>
public sealed record AuditIntegritySnapshot(
    DateTime AtUtc, int Epoch, IReadOnlyList<AuditChainState> Chains, IReadOnlyList<AuditAlertState> Alerts,
    DateTime? LastVerificationUtc);

/// <summary>
/// The audit trail's integrity, read and acted on (roadmap 1.4 PR 5e): the chains' status, an on-demand verification and
/// the acknowledgement of an alert. The host implements it over the accounts database (Shared.Infrastructure); without
/// one, the status is empty and nothing can be verified or acknowledged.
/// </summary>
public interface IAuditIntegrity
{
    Task<AuditIntegritySnapshot> ReadAsync(AuditIntegrityScope scope, CancellationToken cancellationToken);

    /// <summary>
    /// Verifies the new entries of the scope's own chains now (an agency's: its access log and its jurisdiction's change log;
    /// Super's: every chain). False when a verification is already running, so none was started.
    /// </summary>
    Task<bool> VerifyAsync(AuditIntegrityScope scope, CancellationToken cancellationToken);

    /// <summary>
    /// Acknowledges an open alert the scope may acknowledge (<see cref="AuditIntegrityScope.Acknowledges"/>), and the break
    /// it is about, as a known exception with <paramref name="reason"/>, after writing its
    /// <see cref="IntegrityActions.AlertAcknowledged"/> row. Says why when it does not (the application words the refusal: "Alert not found." for one that is not there or not the scope's);
    /// throws <see cref="AuditUnavailableException"/> when the row cannot be written, so nothing is acknowledged unrecorded.
    /// </summary>
    Task<AuditAcknowledgement> AcknowledgeAsync(
        AuditIntegrityScope scope, Guid alertId, string reason, Guid? userId, CancellationToken cancellationToken);
}

/// <summary>How an acknowledgement ended.</summary>
public enum AuditAcknowledgementOutcome
{
    Acknowledged,

    /// <summary>No such alert, or not one the scope may acknowledge (said the same way, so nothing is learned of others').</summary>
    NotFound,

    AlreadyAcknowledged,

    /// <summary>The break's record in the accounts database does not match its MAC: it was altered, and is not signed again.</summary>
    BreakRecordAltered,
}

public sealed record AuditAcknowledgement(AuditAcknowledgementOutcome Outcome, AuditAlertState? Alert);

/// <summary>The default when no host provides the audit integrity services (tests, a host without Shared.Infrastructure).</summary>
public sealed class NoAuditIntegrity : IAuditIntegrity
{
    public Task<AuditIntegritySnapshot> ReadAsync(AuditIntegrityScope scope, CancellationToken cancellationToken) =>
        Task.FromResult(new AuditIntegritySnapshot(DateTime.UtcNow, 0, [], [], null));

    public Task<bool> VerifyAsync(AuditIntegrityScope scope, CancellationToken cancellationToken) => Task.FromResult(false);

    public Task<AuditAcknowledgement> AcknowledgeAsync(
        AuditIntegrityScope scope, Guid alertId, string reason, Guid? userId, CancellationToken cancellationToken) =>
        Task.FromResult(new AuditAcknowledgement(AuditAcknowledgementOutcome.NotFound, null));
}
