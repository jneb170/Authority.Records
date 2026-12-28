using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

// "Send again" (roadmap 1G.0 PR 12b, D9): what failed, what was held back for a reason that is gone, what changed before the rule went live, and
// what the other system lost. It only makes records due: the delivery worker looks at each as it stands now, asks the release decision and
// sends it, holds it back or finds nothing to send. So it opens nothing that the rule and the law do not let go by themselves.
// Whoever names a record, or few enough days, and then finds no line of it in the ledger learns that it was held back: so a record and a period are
// sent again only by who both carries court orders out and reads the register (InterfaceSendAgain.RequireMayName). The failures of a cause name none.

/// <summary>How many records are looked at again. Of a period, one a court sealed or holds is not among them, whoever asks; of what failed, every one is.</summary>
/// <param name="Left">How many of the cause did not fit in this one and still wait for a person.</param>
public sealed record InterfaceSendAgainDto(int Records, int Left);

/// <summary>
/// Sends one record again, though the other system refused it or has it already. For who both carries court orders out and reads the register, beside
/// <c>interface.replay</c>. The answer is the same whatever becomes of it.
/// </summary>
/// <remarks>
/// Its audit rows say that one record was sent again, and not which: the audit log is read by people who may not know what a court order holds back, and a
/// record sent again that no row says left would tell them. The row and the ledger's line of one that leaves name it.
/// </remarks>
[RequiresPermission(Permissions.InterfaceReplay)]
[Audited(AuditKind.Admin)]
public sealed record SendInterfaceRecordAgainCommand(Guid ConnectionId, [property: AuditKeep] string RecordType, Guid RecordId) : IRequest;

/// <summary>
/// Sends again every record of one cause of the monitor (<see cref="InterfaceSendFailureDto"/>), the longest failed first, at most
/// <see cref="InterfaceSendAgain.MostAtOnce"/>.
/// </summary>
[RequiresPermission(Permissions.InterfaceReplay)]
[Audited(AuditKind.Admin)]
public sealed record SendInterfaceFailuresAgainCommand(Guid ConnectionId, InterfaceFailureCause Cause, [property: AuditKeep] string ReasonKey)
    : IRequest<InterfaceSendAgainDto>;

/// <summary>
/// Has every record of some days looked at (by when its event happened, as the dry run counts them): those that never went, because they changed before the rule
/// was live or were held back for something that is gone, are sent; those the other system has already are not, unless <paramref name="AlsoWhatTheyHave"/>.
/// For who both carries court orders out and reads the register, as <see cref="SendInterfaceRecordAgainCommand"/>.
/// </summary>
/// <remarks>Its audit rows say that a period was sent again, and neither which days nor how many records, for the reason that the one of a single record names none.</remarks>
/// <param name="From">The first day, on the agency's calendar.</param>
[RequiresPermission(Permissions.InterfaceReplay)]
[Audited(AuditKind.Admin)]
public sealed record SendInterfacePeriodAgainCommand(Guid ConnectionId, DateOnly From, DateOnly To, bool AlsoWhatTheyHave = false) : IRequest<InterfaceSendAgainDto>;

public sealed class SendInterfaceRecordAgainValidator : AbstractValidator<SendInterfaceRecordAgainCommand>
{
    public SendInterfaceRecordAgainValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.RecordId).NotEmpty();
        RuleFor(x => x.RecordType).Equal(RestrictableRecordTypes.Arrest).WithMessage("Choose an arrest: no other record is sent by a rule yet.");
    }
}

public sealed class SendInterfaceFailuresAgainValidator : AbstractValidator<SendInterfaceFailuresAgainCommand>
{
    public SendInterfaceFailuresAgainValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.Cause).IsInEnum();
        RuleFor(x => x.ReasonKey).NotEmpty().MaximumLength(InterfaceMessageReading.ReasonKeyLength);
    }
}

public sealed class SendInterfacePeriodAgainValidator : AbstractValidator<SendInterfacePeriodAgainCommand>
{
    public SendInterfacePeriodAgainValidator()
    {
        RuleFor(x => x.ConnectionId).NotEmpty();
        RuleFor(x => x.From).Must(d => d.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.");
        RuleFor(x => x.To).Must((x, to) => to >= x.From && to.DayNumber - x.From.DayNumber < GetWouldBeSentValidator.MaxDays && to.Year <= 9000)
            .WithMessage($"Choose from 1 to {GetWouldBeSentValidator.MaxDays} days, the last on or after the first.");
    }
}

/// <summary>What the three commands share.</summary>
internal static class InterfaceSendAgain
{
    /// <summary>The most records of a cause that one request makes due.</summary>
    public const int MostAtOnce = 5_000;

    /// <summary>How many records are saved together.</summary>
    private const int PageSize = 500;

    /// <summary>How often a page is read again when a try or a change saved one of its rows at the same moment.</summary>
    private const int SaveTries = 5;

    /// <summary>
    /// Why nothing can be sent again on a connection now, in plain words, or null: a record is made due only where it goes on, so it
    /// never waits unseen behind a switch, nor for what the connection lacks (<paramref name="needs"/>).
    /// </summary>
    public static string? Refusal(InterfaceConnectionStatus status, bool hasLiveRule, IReadOnlyList<string> needs) => status switch
    {
        InterfaceConnectionStatus.Paused => "The connection is paused. Turn it on first.",
        InterfaceConnectionStatus.Retired => "The connection is retired, so nothing is sent on it any more.",
        not InterfaceConnectionStatus.Live => "The connection is not live, so no record is sent on it.",
        _ when !hasLiveRule => "No live rule sends records on this connection.",
        _ => needs.Count > 0 ? $"Nothing can be sent on the connection now: {string.Join("; ", needs)}." : null,
    };

    /// <summary>The connection, live, with the message types that its live rules send.</summary>
    public static async Task<(InterfaceConnection Connection, IReadOnlyList<string> MessageTypes)> SendingAsync(
        IApplicationDbContext db, IInterfaceConnectorRegistry registry, IFieldProtector protector, InterfaceHostOptions host, Guid agencyId, Guid connectionId, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, connectionId, cancellationToken);
        var state = (await AgencySettings.ReadAsync(db, agencyId, cancellationToken)).State;
        var needs = (await InterfaceSending.ToSendAsync(
            db.InterfaceSigningSecrets, protector, host, InterfaceConnectionRules.Available(registry, connection.ConnectorKey, state), connection.Id, agencyId, nowUtc, cancellationToken)).Needs;
        var types = await db.InterfaceRules.AsNoTracking()
            .Where(r => r.ConnectionId == connection.Id && r.AgencyId == agencyId && r.Status == InterfaceRuleStatus.Live)
            .Select(r => r.MessageTypeKey).Distinct().OrderBy(k => k).ToListAsync(cancellationToken);
        return Refusal(connection.Status, types.Count > 0, needs) is { } why ? throw new DomainException("interface.send-again.connection", why) : (connection, types);
    }

    /// <summary>
    /// Makes each of the arrests due on the connection, for each message type, and has the next record go out at once where the connection was waiting
    /// for its other system: a person asked.
    /// </summary>
    public static async Task RaiseAsync(
        IApplicationDbContext db, InterfaceConnection connection, IReadOnlyList<string> messageTypes, IReadOnlyList<Guid> arrestIds, bool alsoWhatTheyHave,
        bool behindOthers, TimeProvider clock, CancellationToken cancellationToken)
    {
        foreach (var type in messageTypes)
            foreach (var page in arrestIds.Chunk(PageSize))
                await RaisePageAsync(type, page);
        await TryNowAsync(db, connection.Id, clock.GetUtcNow().UtcDateTime, cancellationToken);

        async Task RaisePageAsync(string type, Guid[] page)
        {
            for (var attempt = 1; ; attempt++)
            {
                var now = clock.GetUtcNow().UtcDateTime;
                var states = await db.InterfaceSendStates
                    .Where(s => s.ConnectionId == connection.Id && s.MessageTypeKey == type && s.RecordType == RestrictableRecordTypes.Arrest && page.Contains(s.RecordId))
                    .ToListAsync(cancellationToken);
                var known = states.Select(s => s.RecordId).ToHashSet();
                foreach (var id in page.Where(id => !known.Contains(id)))
                {
                    var state = InterfaceSendState.Due(connection, type, RestrictableRecordTypes.Arrest, id, now);
                    db.InterfaceSendStates.Add(state);
                    states.Add(state);
                }
                foreach (var state in states)
                    state.SendAgain(alsoWhatTheyHave, behindOthers, now);
                try
                {
                    await db.SaveChangesAsync(cancellationToken);
                    return;
                }
                catch (DbUpdateException) when (attempt < SaveTries)
                {
                    // One was changed, tried or added at the same moment: the page is read again as it is.
                }
                finally
                {
                    // Not carried into the next page's save, nor a failed one's into its next try.
                    foreach (var state in states)
                        db.Detach(state);
                }
            }
        }
    }

    /// <summary>
    /// The next record of a connection goes out now, not after the wait: somebody turned it on again, or asked. Neither the wait for an other system that was
    /// not answering holds it up, nor a record's own.
    /// </summary>
    public static async Task TryNowAsync(IApplicationDbContext db, Guid connectionId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await db.InterfaceSendStates.Where(s => s.ConnectionId == connectionId).EndWaitsAsync(nowUtc, cancellationToken);
        await db.InterfaceConnectionHealth.Where(h => h.ConnectionId == connectionId && h.NextProbeUtc > nowUtc)
            .ExecuteUpdateAsync(set => set.SetProperty(h => h.NextProbeUtc, nowUtc).SetProperty(h => h.Revision, h => h.Revision + 1), cancellationToken);
    }

    /// <summary>
    /// Refuses, first and whatever there is, who may not know what a court order holds back: the ruling of 23 December 2026 lets nothing tell them that a
    /// record they name was looked at and not sent, and sending it again and finding no line of it would.
    /// </summary>
    public static void RequireMayName(RecordAccess access)
    {
        if (InterfaceReleaseReading.LeavesOutCourtOrders(access))
            throw new UnauthorizedAccessException("A record or a period is sent again only by who carries court orders out and reads the register of them.");
    }

    /// <summary>
    /// Writes the audit row that says how many records (null: it does not say), and which in words: the request's own cannot. A pause at the same moment is a conflict.
    /// </summary>
    public static async Task SayAsync(IApplicationDbContext db, InterfaceConnection connection, string what, int? records, CancellationToken cancellationToken)
    {
        connection.RecordsSentAgain(what, records);
        db.TouchConcurrencyToken(connection);
        await db.SaveChangesAsync(cancellationToken);
    }
}

/// <summary>What the delivery worker shares with "send again".</summary>
public static class InterfaceSendWaits
{
    /// <summary>
    /// Those that wait after a failed try are tried now: what they waited for is over. How often they were tried stays. The row version is left alone: a try
    /// that begins or ends at the same moment says itself when the next one is.
    /// </summary>
    public static Task EndWaitsAsync(this IQueryable<InterfaceSendState> states, DateTime nowUtc, CancellationToken cancellationToken) =>
        states.Where(s => s.DueSinceUtc != null && s.TryId == null && s.NextTryUtc > nowUtc)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.NextTryUtc, nowUtc), cancellationToken);
}

public sealed class SendInterfaceRecordAgainHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptionsMonitor<InterfaceHostOptions> host, TimeProvider clock)
    : IRequestHandler<SendInterfaceRecordAgainCommand>
{
    public async Task Handle(SendInterfaceRecordAgainCommand request, CancellationToken cancellationToken)
    {
        InterfaceSendAgain.RequireMayName(db.Access);
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var (connection, types) = await InterfaceSendAgain.SendingAsync(
            db, registry, protector, host.CurrentValue, agencyId, request.ConnectionId, clock.GetUtcNow().UtcDateTime, cancellationToken);
        // A voided one too, for who may see those: they are on the list of what failed, where a cancel message was refused (PR 13b).
        if (!await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().WhereVisibleTo(db.Access).AnyAsync(a => a.Id == request.RecordId, cancellationToken))
            throw new InvalidOperationException("Arrest not found.");
        await InterfaceSendAgain.SayAsync(db, connection, "a single arrest", 1, cancellationToken);
        await InterfaceSendAgain.RaiseAsync(db, connection, types, [request.RecordId], alsoWhatTheyHave: true, behindOthers: false, clock, cancellationToken);
    }
}

public sealed class SendInterfaceFailuresAgainHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptionsMonitor<InterfaceHostOptions> host, TimeProvider clock)
    : IRequestHandler<SendInterfaceFailuresAgainCommand, InterfaceSendAgainDto>
{
    public async Task<InterfaceSendAgainDto> Handle(SendInterfaceFailuresAgainCommand request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var (connection, _) = await InterfaceSendAgain.SendingAsync(
            db, registry, protector, host.CurrentValue, agencyId, request.ConnectionId, clock.GetUtcNow().UtcDateTime, cancellationToken);
        // Those the monitor counts for this reader: no sealed record they may not know of, which would be held back again anyway.
        var failed = db.InterfaceSendStates.AsNoTracking().Failed().Where(s => s.ConnectionId == connection.Id && s.AgencyId == agencyId && s.LastCause == request.Cause)
            .WithoutSealed(db.RestrictedRecords.SealsClosedTo(db.Access));
        var reason = (await failed.Where(s => s.LastReason != null).Select(s => s.LastReason!).Distinct().ToListAsync(cancellationToken))
            .FirstOrDefault(r => InterfaceMessageReading.ReasonKeyOf(r) == request.ReasonKey);
        // None left of it: somebody else had them sent, or they changed.
        if (reason is null)
            return new InterfaceSendAgainDto(0, 0);
        var found = await failed.Where(s => s.LastReason == reason).OrderBy(s => s.OutcomeUtc).ThenBy(s => s.Id)
            .Select(s => new { s.MessageTypeKey, s.RecordId }).ToListAsync(cancellationToken);
        var now = found.Take(InterfaceSendAgain.MostAtOnce).ToList();
        await InterfaceSendAgain.SayAsync(db, connection, $"they failed: {InterfaceKindLabels.Of(request.Cause).ToLowerInvariant()}", now.Count, cancellationToken);
        foreach (var type in now.GroupBy(f => f.MessageTypeKey))
            await InterfaceSendAgain.RaiseAsync(db, connection, [type.Key], type.Select(f => f.RecordId).ToList(), alsoWhatTheyHave: false, behindOthers: true, clock, cancellationToken);
        return new InterfaceSendAgainDto(now.Count, found.Count - now.Count);
    }
}

public sealed class SendInterfacePeriodAgainHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptionsMonitor<InterfaceHostOptions> host, TimeProvider clock)
    : IRequestHandler<SendInterfacePeriodAgainCommand, InterfaceSendAgainDto>
{
    public async Task<InterfaceSendAgainDto> Handle(SendInterfacePeriodAgainCommand request, CancellationToken cancellationToken)
    {
        InterfaceSendAgain.RequireMayName(db.Access);
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var (connection, types) = await InterfaceSendAgain.SendingAsync(
            db, registry, protector, host.CurrentValue, agencyId, request.ConnectionId, clock.GetUtcNow().UtcDateTime, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var access = db.Access;
        List<Guid> ids;
        int told;
        // Every arrest of the days, those hidden from the person asking too, as a rule sends them. What a court sealed or holds stays as it is: it would only be
        // held back again, and nobody is told of it by a number. A deleted one is not sent.
        using (SystemAccess.Begin())
        {
            const RecordRestrictions courts = RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder;
            var arrests = InterfaceReleaseReading.ArrestsOf(db, agencyId, settings, request.From, request.To)
                .Where(a => !db.RestrictedRecords.Any(r => r.RecordId == a.Id && (r.Restrictions & (int)courts) != 0));
            ids = await arrests.OrderBy(a => a.Id).Select(a => a.Id).ToListAsync(cancellationToken);
            told = InterfaceReleaseReading.HidesNondisclosed(access)
                ? await arrests.CountAsync(a => !db.RestrictedRecords.Any(r => r.RecordId == a.Id && (r.Restrictions & (int)RecordRestrictions.Nondisclosed) != 0), cancellationToken)
                : ids.Count;
        }
        // Neither which days nor how many: with both, a reader of the audit log who may not know of an order would find the one arrest that has no line after it.
        await InterfaceSendAgain.SayAsync(db, connection, request.AlsoWhatTheyHave ? "arrests of a period, those the other system has too" : "arrests of a period", records: null,
            cancellationToken);
        await InterfaceSendAgain.RaiseAsync(db, connection, types, ids, request.AlsoWhatTheyHave, behindOthers: true, clock, cancellationToken);
        return new InterfaceSendAgainDto(told, 0);
    }
}
