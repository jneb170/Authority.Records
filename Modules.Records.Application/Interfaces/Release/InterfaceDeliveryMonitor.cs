using System.Collections.Concurrent;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

// The sending half of the monitor (roadmap 1G.0 PR 12b, D9, D27): how each connection's other system answers, how many records wait and how many could not be
// sent, by cause. Counts, never records: that a named record waits, failed or was looked at and not sent would tell of a court order
// (rulings/1G.0.md, 23 December 2026). The one list of records is for who carries orders out and reads the register, whom it tells nothing new.

/// <summary>
/// What is wrong between a connection and its other system: its records wait, and one goes out after each wait to see. As the last try found it, for the
/// agency's days in the alert after that: with nothing left to try, nobody would see the system answer again.
/// </summary>
/// <param name="FailuresInRow">Tries that failed since the other system last answered. Null, as <paramref name="NextTryUtc"/> is, when the reader is not told.</param>
/// <param name="NextTryUtc">
/// When the next record goes out. Null to a reader who does not both carry orders out and read the register: that its time went by with no failure would
/// say that the one record they know of was looked at and held back.
/// </param>
public sealed record InterfaceSendProblemDto(InterfaceFailureCause Cause, string Label, DateTime SinceUtc, int? FailuresInRow, DateTime? NextTryUtc);

/// <summary>Records that could not be sent for one cause and wait for a person, or for the record to change.</summary>
/// <param name="ReasonKey">Names the cause's reason in a request to send them again.</param>
public sealed record InterfaceSendFailureDto(
    InterfaceFailureCause Cause, string Label, string? Reason, string ReasonKey, int Records, DateTime FirstUtc, DateTime LastUtc);

/// <summary>How a connection's sending stands.</summary>
/// <param name="Waiting">
/// Records that wait to be looked at. Null when the reader is not told: to one who does not both carry orders out and read the register, that nothing
/// waits, or one less, would say that a record missing from the ledger was held back. Nor while the other system does not answer or the connection is
/// paused: a record may be looked at before the pause, or when one goes out to see.
/// </param>
/// <param name="Late">Of them, those that should have gone and did not, though the connection is live, lacks nothing (<paramref name="Needs"/>) and the other system answers.</param>
/// <param name="LastSentUtc">When a record last arrived.</param>
/// <param name="SendAgainRefusal">Why nothing can be sent again on it now; null when it can.</param>
/// <param name="Needs">
/// What the connection lacks to send at all (PR 13): an approved address, a signing secret that is not over, a server that allows real traffic. Whether or not anything
/// waits, for every reader.
/// </param>
public sealed record InterfaceDeliveryDto(
    Guid ConnectionId, string ConnectionName, InterfaceConnectionStatus Status, InterfaceSendProblemDto? Problem, int? Waiting, int Late,
    IReadOnlyList<InterfaceSendFailureDto> Failures, DateTime? LastSentUtc, string? SendAgainRefusal, IReadOnlyList<string> Needs);

/// <summary>What the monitor shows of sending.</summary>
/// <param name="CourtOrdersLeftOut">
/// The reader does not both carry orders out and read the register, so they are told that the monitor does not tell them everything of records that a court order may hold. True for
/// such a reader whether or not there are any.
/// </param>
/// <param name="MayListRecords">
/// They may see which records wait and failed (<see cref="GetInterfaceDeliveryRecordsPageQuery"/>), and with <c>interface.replay</c> send a record or a period again.
/// </param>
/// <param name="AllHeldUpSinceUtc">
/// Since when nothing is sent to any system, because the check of the records after a restore has not ended well (1.20, D29); null while it does not hold
/// sending up. Of the whole server, so it says nothing of the agency's records.
/// </param>
public sealed record InterfaceDeliveriesDto(
    IReadOnlyList<InterfaceDeliveryDto> Connections, bool CourtOrdersLeftOut, bool MayListRecords, DateTime? AllHeldUpSinceUtc);

/// <summary>How sending stands on each connection that sends by rule, or on one. A retired connection is left out: nobody can do anything about it.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceDeliveriesQuery(Guid? ConnectionId = null) : IRequest<InterfaceDeliveriesDto>;

/// <summary>Which records of a connection the list shows.</summary>
public enum InterfaceDeliveryView
{
    /// <summary>Those that could not be sent and wait for a person.</summary>
    Failed = 0,

    /// <summary>Those that wait to be looked at.</summary>
    Waiting,
}

/// <summary>One record that waits or failed.</summary>
/// <param name="Tries">Failed tries since it last changed.</param>
/// <param name="NextTryUtc">When it is tried again, where a try failed; the connection may wait longer for its other system.</param>
/// <param name="SentUtc">When it last arrived there, if it did.</param>
/// <param name="RecordVoided">The record was voided, so it has no page to open.</param>
public sealed record InterfaceDeliveryRecordDto(
    string RecordType, Guid RecordId, string RecordNumber, bool RecordVoided, string MessageType, DateTime SinceUtc, int Tries, InterfaceFailureCause? Cause, string? CauseLabel, string? Reason,
    DateTime? NextTryUtc, DateTime? SentUtc);

/// <summary>One page of them.</summary>
/// <remarks>
/// Its audit row says who looked and at what, and neither names the records nor says how many: the audit log is read by people who may not know what a court order
/// holds back, and "was on the list of what waits" would tell them (as <see cref="InterfaceLedgerEntryDto.GetAuditSubjects"/> leaves out a line held back for one).
/// </remarks>
public sealed record InterfaceDeliveryRecordPageDto(IReadOnlyList<InterfaceDeliveryRecordDto> Items, int TotalCount, int PageNumber, int PageSize) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [];

    bool IAuditSubjects.SaysHowMany() => false;
}

/// <summary>
/// The records of a connection that wait or failed, the longest first. For who both carries court orders out and reads the register, beside
/// <c>interface.read</c>, and only those records they may see.
/// </summary>
/// <param name="ReasonKey">Of <see cref="InterfaceDeliveryView.Failed"/>: one cause's reason, as the monitor names it.</param>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.List)]
public sealed record GetInterfaceDeliveryRecordsPageQuery(
    Guid ConnectionId, InterfaceDeliveryView View = InterfaceDeliveryView.Failed, InterfaceFailureCause? Cause = null, [property: AuditKeep] string? ReasonKey = null,
    int PageNumber = 1, int PageSize = ListPaging.DefaultPageSize) : IRequest<InterfaceDeliveryRecordPageDto>;

public sealed class GetInterfaceDeliveryRecordsPageValidator : AbstractValidator<GetInterfaceDeliveryRecordsPageQuery>
{
    public GetInterfaceDeliveryRecordsPageValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.View).IsInEnum();
        RuleFor(x => x.Cause).IsInEnum().When(x => x.Cause is not null);
        RuleFor(x => x.ReasonKey).MaximumLength(InterfaceMessageReading.ReasonKeyLength);
        RuleFor(x => x.ReasonKey).Null().When(x => x.View != InterfaceDeliveryView.Failed).WithMessage("Only records that failed are listed by reason.");
    }
}

/// <summary>
/// What this server's delivery worker says of itself, so that what a standing reason held up is not told as late the moment the reason ends: when it started, and when it last
/// passed over a connection it may send nothing on (the module off, the agency inactive, an address, a secret or real traffic lacking), or all of them (the check after a restore had
/// not ended well). Kept in memory: a start begins it anew.
/// </summary>
public sealed class InterfaceDeliveryWatch
{
    private readonly ConcurrentDictionary<Guid, DateTime> _heldUp = new();

    private volatile object? _startedUtc, _allHeldUpUtc, _allHeldUpSinceUtc;

    /// <summary>Null where no worker runs.</summary>
    public DateTime? StartedUtc => (DateTime?)_startedUtc;

    public void Started(DateTime utc) => _startedUtc = utc;

    public void HeldUp(Guid connectionId, DateTime utc) => _heldUp[connectionId] = utc;

    public void AllHeldUp(DateTime utc)
    {
        _allHeldUpUtc = utc;
        _allHeldUpSinceUtc ??= utc;
    }

    /// <summary>The worker looks at what is due again.</summary>
    public void NoLongerAllHeldUp() => _allHeldUpSinceUtc = null;

    /// <summary>At its last look the worker sent nothing, for anybody: the check after a restore had not ended well.</summary>
    public bool IsAllHeldUp => _allHeldUpSinceUtc is not null;

    /// <summary>
    /// Since when that is so, as far as this server knows; null while it is not, and when the worker has not looked after <paramref name="utc"/>: then what is wrong
    /// is that nobody looks, which is told as late (<see cref="InterfaceSendReading.LateSince"/>), and the check may have ended well meanwhile.
    /// </summary>
    public DateTime? AllHeldUpSince(DateTime utc) => (DateTime?)_allHeldUpUtc > utc ? (DateTime?)_allHeldUpSinceUtc : null;

    /// <summary>The worker has not had the time since <paramref name="utc"/> to itself, for any connection.</summary>
    public bool WasHeldUpAfter(DateTime utc) => StartedUtc > utc || (DateTime?)_allHeldUpUtc > utc;

    /// <summary>The connections of any agency that were still held up after <paramref name="utc"/>.</summary>
    public IReadOnlyList<Guid> HeldUpAfter(DateTime utc) => [.. _heldUp.Where(c => c.Value > utc).Select(c => c.Key)];
}

/// <summary>What the monitor, the alert and "send again" share.</summary>
internal static class InterfaceSendReading
{
    /// <summary>What the alert says of a connection's sending. <paramref name="Cause"/> is null when its other system answers.</summary>
    /// <param name="Needs">What the connection lacks to send at all; empty when nothing.</param>
    public sealed record Problem(InterfaceFailureCause? Cause, IReadOnlyList<string> Needs, int NotSent, int Late, DateTime SinceUtc, DateTime LatestUtc);

    /// <summary>A connection nothing goes on, whatever waits, for what it lacks.</summary>
    /// <param name="SinceUtc">When its signing secret ran out; null for what this server lacks, which has no date.</param>
    public sealed record Stop(IReadOnlyList<string> Needs, DateTime? SinceUtc);

    /// <summary>Those of <paramref name="connections"/> that lack what sending takes, as the delivery worker sees them. One that only receives is not among them.</summary>
    public static async Task<IReadOnlyDictionary<Guid, Stop>> StoppedAsync(
        IApplicationDbContext db, IInterfaceConnectorRegistry registry, IFieldProtector protector, InterfaceHostOptions host, StateProfile state, Guid agencyId,
        IEnumerable<InterfaceMessageReading.Connection> connections, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var stopped = new Dictionary<Guid, Stop>();
        foreach (var c in connections.Where(c => registry.Find(c.ConnectorKey) is null or IInterfaceSender))
        {
            var setUp = await InterfaceSending.ToSendAsync(
                db.InterfaceSigningSecrets, protector, host, InterfaceConnectionRules.Available(registry, c.ConnectorKey, state), c.Id, agencyId, nowUtc, cancellationToken);
            if (setUp.Needs.Count > 0)
                stopped[c.Id] = new Stop(setUp.Needs, setUp.Stored is { } secret && !secret.WorksAt(nowUtc) ? secret.EndsUtc : null);
        }
        return stopped;
    }

    /// <summary>What every connection lacks while the check after a restore holds all sending up, in words that finish "Nothing can be sent now:".</summary>
    public const string RestoreCheckNeeded = "the check of the records after a restore must end well first";

    /// <summary>
    /// <paramref name="stopped"/>, and every one of <paramref name="connections"/> once the check after a restore has held all sending up since <paramref name="byUtc"/> or longer:
    /// one that ends as a matter of course after a start is no news. For the alert, which then tells of those that a live rule sends on.
    /// </summary>
    public static IReadOnlyDictionary<Guid, Stop> WithTheRestoreHold(
        IReadOnlyDictionary<Guid, Stop> stopped, IEnumerable<InterfaceMessageReading.Connection> connections, InterfaceDeliveryWatch watch, DateTime byUtc) =>
        watch.AllHeldUpSince(byUtc) is { } since && since <= byUtc
            ? connections.ToDictionary(c => c.Id, c => stopped.GetValueOrDefault(c.Id) is { } lacks
                ? new Stop([RestoreCheckNeeded, .. lacks.Needs], lacks.SinceUtc ?? since)
                : new Stop([RestoreCheckNeeded], since))
            : stopped;

    /// <summary>
    /// The states less those of records in <paramref name="sealedRecords"/>: a number of what waits, failed or was sent tells of a sealed record to nobody it
    /// is closed to (roadmap 1.20; 3.3 D25), as the list of them does not. What is counted for one reader takes the seals closed to them, and what is said once
    /// for everybody takes them all.
    /// </summary>
    public static IQueryable<InterfaceSendState> WithoutSealed(this IQueryable<InterfaceSendState> states, IQueryable<Guid> sealedRecords) =>
        states.Where(s => !sealedRecords.Contains(s.RecordId));

    /// <summary>Those that could not be sent and wait for a person: one that changed since is due again, and is not among them.</summary>
    public static IQueryable<InterfaceSendState> Failed(this IQueryable<InterfaceSendState> states) =>
        states.Where(s => s.Outcome == InterfaceSendOutcome.Failed && s.DueSinceUtc == null);

    /// <summary>
    /// Those due that should have been looked at by <paramref name="byUtc"/> though nothing holds them up: not one of many sent again at once, which take
    /// their time, nor of a connection whose other system does not answer (unless the time to try again went by as long ago: nobody tries), or that was turned on,
    /// given a signing secret or answered again since then. For live connections: what is due on a paused one waits for it to be turned on, and what is due on one of
    /// <paramref name="stopped"/> for what that lacks. Every reader is told how many, so nothing that a standing reason holds up may be among them: the count
    /// would fall as it is taken up again, and by one more than was sent where a record was held back. So nothing is late either until the worker has had as long
    /// since it started or last had to pass the connection, or all of them, over (<paramref name="watch"/>): what waited goes in the first moments after.
    /// </summary>
    public static IQueryable<InterfaceSendState> LateSince(
        this IQueryable<InterfaceSendState> states, IApplicationDbContext db, InterfaceDeliveryWatch watch, IReadOnlyDictionary<Guid, Stop> stopped, DateTime byUtc)
    {
        if (watch.WasHeldUpAfter(byUtc))
            return states.Where(_ => false);
        var heldUp = stopped.Keys.Union(watch.HeldUpAfter(byUtc)).ToList();
        return states.Where(s => s.DueSinceUtc != null && !s.BehindOthers && (s.TryingSinceUtc ?? s.NextTryUtc ?? s.RaisedUtc) <= byUtc
                                 && !heldUp.Contains(s.ConnectionId)
                                 && !db.InterfaceConnectionHealth.Any(h => h.ConnectionId == s.ConnectionId && (h.NextProbeUtc > byUtc || h.AnsweredAgainUtc > byUtc))
                                 && !db.InterfaceConnectionChanges.Any(c => c.AgencyId == s.AgencyId && c.ConnectionId == s.ConnectionId
                                                                            && (c.Kind == InterfaceConnectionChangeKinds.StatusChanged
                                                                                || c.Kind == InterfaceConnectionChangeKinds.SecretStored) && c.ChangedAtUtc > byUtc));
    }

    /// <summary>
    /// Those with a problem to tell of: a live rule sends on the connection, and the last try was after <paramref name="recentUtc"/>. Not whether anything waits, for any
    /// reader: a problem that went away with no answer would say that what waited was held back.
    /// </summary>
    public static IQueryable<InterfaceConnectionHealth> NotAnswering(this IQueryable<InterfaceConnectionHealth> health, IApplicationDbContext db, DateTime recentUtc) =>
        health.Where(h => h.NextProbeUtc >= recentUtc
                          && db.InterfaceRules.Any(r => r.AgencyId == h.AgencyId && r.ConnectionId == h.ConnectionId && r.Status == InterfaceRuleStatus.Live));

    /// <summary>
    /// What is wrong with the agency's sending since <paramref name="byUtc"/> or longer, by connection: an other system that does not answer, records that could not be sent since
    /// <paramref name="recentUtc"/>, records that are late, and at once what a connection with a live rule lacks to send at all (<paramref name="stopped"/>), for as long as it does:
    /// a person can mend it, and it is told whether or not anything waits.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, Problem>> ProblemsAsync(
        IApplicationDbContext db, InterfaceDeliveryWatch watch, Guid agencyId, IReadOnlyDictionary<Guid, Stop> stopped, DateTime byUtc, DateTime recentUtc, CancellationToken cancellationToken)
    {
        // One alert for everybody it goes to, so no sealed record is in its numbers for anybody.
        var states = db.InterfaceSendStates.AsNoTracking().Where(s => s.AgencyId == agencyId).WithoutSealed(SealedRecords.Ids(db));
        var health = await db.InterfaceConnectionHealth.AsNoTracking()
            .Where(h => h.AgencyId == agencyId && h.FailingSinceUtc <= byUtc).NotAnswering(db, recentUtc)
            .Select(h => new { h.ConnectionId, h.Cause, Since = h.FailingSinceUtc!.Value })
            .ToDictionaryAsync(h => h.ConnectionId, cancellationToken);
        var failed = await states.Failed().Where(s => s.OutcomeUtc >= recentUtc)
            .GroupBy(s => s.ConnectionId)
            .Select(g => new { ConnectionId = g.Key, Records = g.Count(), Since = g.Min(s => s.OutcomeUtc)!.Value, Latest = g.Max(s => s.OutcomeUtc)!.Value })
            .Where(g => g.Since <= byUtc)
            .ToDictionaryAsync(g => g.ConnectionId, cancellationToken);
        var late = await states.LateSince(db, watch, stopped, byUtc)
            .GroupBy(s => s.ConnectionId)
            .Select(g => new
            {
                ConnectionId = g.Key,
                Records = g.Count(),
                Since = g.Min(s => s.TryingSinceUtc ?? s.NextTryUtc ?? s.RaisedUtc)!.Value,
                Latest = g.Max(s => s.TryingSinceUtc ?? s.NextTryUtc ?? s.RaisedUtc)!.Value,
            })
            .ToDictionaryAsync(g => g.ConnectionId, cancellationToken);

        // What the server lacks has no date of its own: since the connection last changed or the server started, whichever was later. An alert that was dismissed
        // before is then news again.
        var stops = (await db.InterfaceConnectionChanges.AsNoTracking()
                .Where(c => c.AgencyId == agencyId && stopped.Keys.Contains(c.ConnectionId)
                            && db.InterfaceRules.Any(r => r.AgencyId == agencyId && r.ConnectionId == c.ConnectionId && r.Status == InterfaceRuleStatus.Live))
                .GroupBy(c => c.ConnectionId).Select(g => new { ConnectionId = g.Key, Last = g.Max(c => (DateTime?)c.ChangedAtUtc) }).ToListAsync(cancellationToken))
            .ToDictionary(c => c.ConnectionId, c => (stopped[c.ConnectionId].Needs, Since: stopped[c.ConnectionId].SinceUtc ?? new[] { c.Last, watch.StartedUtc }.Max()));

        return health.Keys.Union(failed.Keys).Union(late.Keys).Union(stops.Keys).ToDictionary(id => id, id =>
        {
            var (h, f, l) = (health.GetValueOrDefault(id), failed.GetValueOrDefault(id), late.GetValueOrDefault(id));
            var (needs, stop) = stops.TryGetValue(id, out var s) ? s : ([], null);
            return new Problem(h?.Cause, needs, f?.Records ?? 0, l?.Records ?? 0,
                new[] { h?.Since, f?.Since, l?.Since, stop }.Min()!.Value, new[] { h?.Since, f?.Latest, l?.Latest, stop }.Max()!.Value);
        });
    }
}

public sealed class GetInterfaceDeliveriesHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptionsMonitor<InterfaceHostOptions> host,
    InterfaceDeliveryWatch watch, TimeProvider clock)
    : IRequestHandler<GetInterfaceDeliveriesQuery, InterfaceDeliveriesDto>
{
    public async Task<InterfaceDeliveriesDto> Handle(GetInterfaceDeliveriesQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var leavesOut = InterfaceReleaseReading.LeavesOutCourtOrders(db.Access);
        var agency = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var settings = InterfaceSettings.From(agency);
        var now = clock.GetUtcNow().UtcDateTime;
        var by = now.AddMinutes(-settings.NoAnswerAlertMinutes);
        var connections = (await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken)).Values
            .Where(c => c.Status != InterfaceConnectionStatus.Retired && (request.ConnectionId is not { } only || c.Id == only)).ToList();
        var ids = connections.Select(c => c.Id).ToList();
        var states = db.InterfaceSendStates.AsNoTracking().Where(s => s.AgencyId == agencyId && ids.Contains(s.ConnectionId))
            .WithoutSealed(db.RestrictedRecords.SealsClosedTo(db.Access));

        var ruled = (await db.InterfaceRules.AsNoTracking().Where(r => r.AgencyId == agencyId && r.Status == InterfaceRuleStatus.Live && ids.Contains(r.ConnectionId))
            .Select(r => r.ConnectionId).Distinct().ToListAsync(cancellationToken)).ToHashSet();
        var health = await db.InterfaceConnectionHealth.AsNoTracking().Where(h => h.AgencyId == agencyId && ids.Contains(h.ConnectionId))
            .NotAnswering(db, now.AddDays(-settings.AlertDays)).ToDictionaryAsync(h => h.ConnectionId, cancellationToken);
        var waiting = await states.Where(s => s.DueSinceUtc != null).GroupBy(s => s.ConnectionId)
            .Select(g => new { g.Key, Records = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Records, cancellationToken);
        var stopped = await InterfaceSendReading.StoppedAsync(db, registry, protector, host.CurrentValue, agency.State, agencyId, connections, now, cancellationToken);
        var late = await states.LateSince(db, watch, stopped, by).GroupBy(s => s.ConnectionId)
            .Select(g => new { g.Key, Records = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Records, cancellationToken);
        var sent = await states.Where(s => s.SentUtc != null).GroupBy(s => s.ConnectionId)
            .Select(g => new { g.Key, Last = g.Max(s => s.SentUtc) }).ToDictionaryAsync(g => g.Key, g => g.Last, cancellationToken);
        var failures = (await states.Failed().GroupBy(s => new { s.ConnectionId, s.LastCause, s.LastReason })
                .Select(g => new { g.Key.ConnectionId, g.Key.LastCause, g.Key.LastReason, Records = g.Count(), First = g.Min(s => s.OutcomeUtc), Last = g.Max(s => s.OutcomeUtc) })
                .ToListAsync(cancellationToken))
            .ToLookup(f => f.ConnectionId, f => new InterfaceSendFailureDto(
                f.LastCause, InterfaceKindLabels.Of(f.LastCause), f.LastReason, InterfaceMessageReading.ReasonKeyOf(f.LastReason ?? string.Empty), f.Records, f.First!.Value, f.Last!.Value));

        return new InterfaceDeliveriesDto(
            connections.Where(c => ruled.Contains(c.Id) || waiting.ContainsKey(c.Id) || failures.Contains(c.Id))
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Id)
                .Select(c =>
                {
                    var problem = health.GetValueOrDefault(c.Id) is { } h
                        ? new InterfaceSendProblemDto(h.Cause, InterfaceKindLabels.ProblemOf(h.Cause), h.FailingSinceUtc!.Value, leavesOut ? null : h.FailuresInRow, leavesOut ? null : h.NextProbeUtc)
                        : null;
                    var needs = ruled.Contains(c.Id) ? stopped.GetValueOrDefault(c.Id)?.Needs ?? [] : [];
                    return new InterfaceDeliveryDto(
                        c.Id, c.Name, c.Status, problem,
                        leavesOut ? null : waiting.GetValueOrDefault(c.Id),
                        c.Status == InterfaceConnectionStatus.Live ? late.GetValueOrDefault(c.Id) : 0,
                        failures[c.Id].OrderByDescending(f => f.LastUtc).ThenBy(f => f.ReasonKey, StringComparer.Ordinal).ToList(),
                        sent.GetValueOrDefault(c.Id),
                        InterfaceSendAgain.Refusal(c.Status, ruled.Contains(c.Id), needs),
                        needs);
                }).ToList(),
            leavesOut, MayListRecords: !leavesOut, watch.AllHeldUpSince(by));
    }
}

public sealed class GetInterfaceDeliveryRecordsPageHandler(IApplicationDbContext db, ITenantProvider tenant)
    : IRequestHandler<GetInterfaceDeliveryRecordsPageQuery, InterfaceDeliveryRecordPageDto>
{
    public async Task<InterfaceDeliveryRecordPageDto> Handle(GetInterfaceDeliveryRecordsPageQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var access = db.Access;
        if (InterfaceReleaseReading.LeavesOutCourtOrders(access))
            throw new UnauthorizedAccessException("Which records wait or failed is shown only to who carries court orders out and reads the register of them.");
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);

        var states = db.InterfaceSendStates.AsNoTracking()
            .Where(s => s.AgencyId == agencyId && s.ConnectionId == connection.Id && s.RecordType == RestrictableRecordTypes.Arrest);
        states = request.View == InterfaceDeliveryView.Failed ? states.Failed() : states.Where(s => s.DueSinceUtc != null);
        if (request.Cause is { } cause)
            states = states.Where(s => s.LastCause == cause);
        if (request.ReasonKey is { Length: > 0 } key)
        {
            var reason = (await states.Where(s => s.LastReason != null).Select(s => s.LastReason!).Distinct().ToListAsync(cancellationToken))
                .FirstOrDefault(r => InterfaceMessageReading.ReasonKeyOf(r) == key);
            if (reason is null)
                return new InterfaceDeliveryRecordPageDto([], 0, 1, request.PageSize);
            states = states.Where(s => s.LastReason == reason);
        }

        // A voided one too, for who may see those: a cancel message that the jail refused is about one, and a person must call about it (PR 13b).
        var visible = db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().WhereVisibleTo(access);
        var (rows, total, page) = await states.Join(visible, s => s.RecordId, a => a.Id, (s, a) => new { State = s, a.ArrestNum, a.IsDeleted })
            .OrderBy(r => r.State.DueSinceUtc ?? r.State.OutcomeUtc).ThenBy(r => r.State.Id)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new InterfaceDeliveryRecordPageDto(
            rows.Select(r => new InterfaceDeliveryRecordDto(
                r.State.RecordType, r.State.RecordId, r.ArrestNum, r.IsDeleted, InterfaceMessageTypes.All.LastOrDefault(t => t.Key == r.State.MessageTypeKey)?.Name ?? r.State.MessageTypeKey,
                (r.State.DueSinceUtc ?? r.State.OutcomeUtc)!.Value, r.State.Tries, r.State.LastCause == InterfaceFailureCause.None ? null : r.State.LastCause,
                r.State.LastCause == InterfaceFailureCause.None ? null : InterfaceKindLabels.Of(r.State.LastCause),
                r.State.LastReason, r.State.NextTryUtc, r.State.SentUtc)).ToList(),
            total, page, request.PageSize);
    }
}
