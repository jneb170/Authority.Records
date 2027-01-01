using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;

namespace Modules.Records.Application.Admin.Queries.GetAuditStatus;

/// <summary>
/// The audit trail's integrity as the agency's audit readers see it (roadmap 1.4 PR 5e; D20): its own access log in full
/// (how far it is sealed, verified and trimmed by retention, its breaks, open and acknowledged, and its open alerts; what the
/// integrity checks found and who acknowledged what, and why, only for an audit manager, as the log shows Integrity rows),
/// and,
/// for the logs it shares with other agencies and the system (its jurisdiction's change log, the system's change and access
/// logs, the integrity records, the audit trail as a whole), only whether each is healthy. Their breaks and alerts are
/// Super's to see and acknowledge (<see cref="GetSuperAuditStatusQuery"/>), so one agency learns nothing of another's
/// records or of who is looking into them, and cannot silence what concerns them all.
/// <para>
/// How many entries the log has is told to a custodian of records alone (roadmap 1.20 PR 10d; 3.3 D21, D25): an attempt to open a sealed
/// record writes one entry more than an attempt on a number that is no record's, so whoever reads the numbers before and after their own
/// attempt would learn which it was.
/// </para>
/// </summary>
[RequiresPermission(Permissions.AuditRead)]
[Audited(AuditKind.AuditRead)]
public sealed record GetAuditStatusQuery : IRequest<AuditStatusView>;

/// <summary>The audit trail's integrity across every jurisdiction and agency, for Super (D20): every log in full, every open alert.</summary>
[RequiresPermission(Permissions.SuperAuditRead)]
[Audited(AuditKind.AuditRead)]
public sealed record GetSuperAuditStatusQuery : IRequest<AuditStatusView>;

/// <param name="Healthy">Every log shown, and every shared one, has no open break and no open alert.</param>
/// <param name="LastVerificationUtc">When the scheduled verification last completed a run over every chain.</param>
/// <param name="Logs">The logs the reader sees in full.</param>
/// <param name="SharedLogs">The logs the reader sees only as healthy or not.</param>
/// <param name="Alerts">The open alerts on the logs the reader sees in full.</param>
/// <param name="ShowsEntryNumbers">
/// The reader is told the numbers of the entries: a custodian of records, and Super. For everybody else each is empty, whether or not the
/// agency has a sealed record.
/// </param>
public sealed record AuditStatusView(
    bool Healthy,
    DateTime CheckedUtc,
    DateTime? LastVerificationUtc,
    IReadOnlyList<AuditLogStatus> Logs,
    IReadOnlyList<AuditSharedLogStatus> SharedLogs,
    IReadOnlyList<AuditAlertView> Alerts,
    bool ShowsEntryNumbers);

/// <param name="SealedThrough">The last entry sealed into the chain (its head in the current epoch); see <see cref="AuditStatusView.ShowsEntryNumbers"/>.</param>
/// <param name="VerifiedThrough">The last entry the verifier checked; the same.</param>
/// <param name="PurgedThrough">The last entry retention removed from the chain's start, behind a checkpoint; the same.</param>
/// <param name="OpenBreaks">Breaks not acknowledged, or whose record does not check out.</param>
/// <param name="AcknowledgedBreaks">Breaks acknowledged as known exceptions: still reported, no longer counted against the log.</param>
public sealed record AuditLogStatus(
    string ChainId,
    string Name,
    Guid? JurisdictionId,
    Guid? AgencyId,
    bool Healthy,
    long? SealedThrough,
    DateTime? SealedUtc,
    long? VerifiedThrough,
    DateTime? VerifiedUtc,
    DateTime? FullVerifiedUtc,
    long? PurgedThrough,
    IReadOnlyList<AuditBreakView> OpenBreaks,
    IReadOnlyList<AuditBreakView> AcknowledgedBreaks);

/// <param name="Sequence">The entry it was found at; see <see cref="AuditStatusView.ShowsEntryNumbers"/>.</param>
/// <param name="ThroughSequence">For a gap, the last entry it is recorded as taking in; the same.</param>
/// <param name="Detail">What was found; only for an audit manager.</param>
/// <param name="AcknowledgedByUserId">Who acknowledged it; only for an audit manager.</param>
/// <param name="AcknowledgedReason">Why; only for an audit manager.</param>
/// <param name="RecordAltered">The break's record in the accounts database does not match its MAC: its acknowledgement, if any, is not trusted.</param>
public sealed record AuditBreakView(
    Guid Id,
    string Kind,
    long? Sequence,
    long? ThroughSequence,
    DateTime DetectedUtc,
    string? Detail,
    DateTime? AcknowledgedUtc,
    Guid? AcknowledgedByUserId,
    string? AcknowledgedReason,
    bool RecordAltered);

/// <summary>A log shared with other agencies or the system, as an agency's reader sees it: its name, and whether it is healthy.</summary>
public sealed record AuditSharedLogStatus(string Name, bool Healthy);

/// <param name="Detail">What was seen first; only for an audit manager.</param>
/// <param name="Acknowledgeable">The reader's scope may acknowledge it (an agency its own access log's alerts, Super the shared ones).</param>
/// <param name="RecordAltered">The alert's record does not match its MAC (or was opened when no key could be read).</param>
public sealed record AuditAlertView(
    Guid Id,
    string Kind,
    string Description,
    string? ChainId,
    string Log,
    Guid? BreakId,
    string? Detail,
    DateTime OpenedUtc,
    DateTime LastSeenUtc,
    int Count,
    bool Acknowledgeable,
    bool RecordAltered);

public sealed class GetAuditStatusHandler(IAuditIntegrity integrity, ITenantProvider tenant, ICurrentUserContext? currentUser = null)
    : IRequestHandler<GetAuditStatusQuery, AuditStatusView>
{
    public async Task<AuditStatusView> Handle(GetAuditStatusQuery request, CancellationToken cancellationToken)
    {
        var scope = AuditIntegrityScope.Agency(tenant.GetJurisdictionId(), tenant.GetAgencyId());
        return AuditStatusViews.For(scope, await integrity.ReadAsync(scope, cancellationToken), currentUser);
    }
}

public sealed class GetSuperAuditStatusHandler(IAuditIntegrity integrity, ICurrentUserContext? currentUser = null)
    : IRequestHandler<GetSuperAuditStatusQuery, AuditStatusView>
{
    public async Task<AuditStatusView> Handle(GetSuperAuditStatusQuery request, CancellationToken cancellationToken) =>
        AuditStatusViews.For(AuditIntegrityScope.Everything, await integrity.ReadAsync(AuditIntegrityScope.Everything, cancellationToken), currentUser);
}

/// <summary>
/// What a reader is shown of the integrity snapshot (D20). An agency sees its own access log in full and the logs it shares
/// only as healthy or not; Super sees every log in full. A log is healthy with no open break (one not acknowledged, or
/// whose record does not check out) and no open alert. What the checks found (a break's or an alert's detail, which can name
/// an audit-read request) and who acknowledged what and why are the content of Integrity rows, which only those who manage the
/// log see (D20, AU-9(4)): a reader without <c>audit.manage</c> (Command) is shown that a break or alert is there, not those.
/// The number of an entry is a count of them, so an agency's reader is given none unless they are its custodian of records
/// (roadmap 1.20 PR 10d). The words of a break or an alert can hold one: they are there only while something is wrong, for who has to act on it.
/// </summary>
public static class AuditStatusViews
{
    /// <summary>The shared logs an agency's reader is told the health of, in the order shown.</summary>
    internal static readonly string[] SharedOrder =
    [
        "the jurisdiction's change log",
        "the system's change log",
        "the system's access log",
        "the integrity records",
        "the audit trail as a whole",
    ];

    public static AuditStatusView For(AuditIntegrityScope scope, AuditIntegritySnapshot snapshot, ICurrentUserContext? reader = null)
    {
        var managesAudit = reader?.HasPermission(scope.IsEverything ? Permissions.SuperAuditManage : Permissions.AuditManage) == true;
        var showsNumbers = scope.IsEverything || reader?.HasPermission(Permissions.RestrictedSealed) == true;
        long? Number(long? entry) => showsNumbers ? entry : null;

        // Healthy: no open alert on it, no break without an acknowledgement (counted in full), and none whose
        // acknowledgement cannot be trusted among those read.
        bool Healthy(string? chainId) =>
            !snapshot.Alerts.Any(a => a.Open && a.ChainId == chainId)
            && !snapshot.Chains.Where(c => c.ChainId == chainId).Any(c => c.UnacknowledgedBreaks > 0 || c.Breaks.Any(b => !b.Acknowledged));

        var full = snapshot.Chains.Where(c => scope.IsEverything || AuditChainNames.IsAgencyLog(c.ChainId)).ToList();
        var logs = full.Select(c =>
        {
            var (jurisdictionId, agencyId) = AuditChainNames.Owner(c.ChainId);
            return new AuditLogStatus(
                c.ChainId, AuditChainNames.Describe(c.ChainId), jurisdictionId, agencyId, Healthy(c.ChainId),
                Number(c.SealedThrough), c.SealedUtc, Number(c.VerifiedThrough), c.VerifiedUtc, c.FullVerifiedUtc, Number(c.PurgedThrough),
                c.Breaks.Where(b => !b.Acknowledged).Select(View).ToList(),
                c.Breaks.Where(b => b.Acknowledged).Select(View).ToList());
        }).ToList();

        AuditBreakView View(AuditBreakState b) => new(
            b.Id, b.Kind, Number(b.Sequence), Number(b.ThroughSequence), b.DetectedUtc, managesAudit ? b.Detail : null, b.AcknowledgedUtc,
            managesAudit ? b.AcknowledgedByUserId : null, managesAudit ? b.AcknowledgedReason : null,
            RecordAltered: !b.RecordChecksOut);

        var alerts = snapshot.Alerts
            .Where(a => a.Open && (scope.IsEverything || AuditChainNames.IsAgencyLog(a.ChainId)))
            .OrderByDescending(a => a.OpenedUtc)
            .Select(a => new AuditAlertView(
                a.Id, a.Kind, AuditAlertKinds.Describe(a.Kind), a.ChainId, AuditChainNames.Describe(a.ChainId), a.BreakId,
                managesAudit ? a.Detail : null,
                a.OpenedUtc, a.LastSeenUtc, a.Count,
                // One whose record does not check out is Super's to close, whatever log it names now.
                Acknowledgeable: a.RecordChecksOut ? scope.Acknowledges(a.ChainId) : scope.IsEverything,
                RecordAltered: !a.RecordChecksOut))
            .ToList();

        // An agency's reader: the shared logs by name only, healthy when none of the chains under that name has an open break
        // or alert (the audit trail as a whole: the sealer, the verifier and the keys, whose alerts name no log).
        IReadOnlyList<AuditSharedLogStatus> shared = [];
        if (!scope.IsEverything)
        {
            var sharedChains = snapshot.Chains.Select(c => c.ChainId)
                .Concat(snapshot.Alerts.Select(a => a.ChainId))
                .Where(c => !AuditChainNames.IsAgencyLog(c))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            shared = SharedOrder
                .Select(name => new AuditSharedLogStatus(
                    Capitalized(name),
                    sharedChains.Where(c => AuditChainNames.Describe(c) == name).All(Healthy)))
                .ToList();
        }

        var healthy = logs.All(l => l.Healthy) && alerts.Count == 0 && shared.All(s => s.Healthy);
        return new AuditStatusView(healthy, snapshot.AtUtc, snapshot.LastVerificationUtc, logs, shared, alerts, showsNumbers);
    }

    private static string Capitalized(string name) => char.ToUpperInvariant(name[0]) + name[1..];
}
