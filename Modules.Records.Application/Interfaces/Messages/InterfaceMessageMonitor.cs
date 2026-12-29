using System.Security.Cryptography;
using System.Text;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Extensions;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Messages;

// The message monitor (roadmap 1G.0 PR 9): what became of the messages other systems sent, grouped by cause, one message with its
// tries, and the alert. It takes interface.read and shows nothing a message carries: why a message ended as it did names our
// fields and counts, never a value. A message about a call names it only to a reader who may see the call (D11).

/// <summary>Which messages the monitor lists.</summary>
public enum InterfaceMessageView
{
    /// <summary>Held or failed: a person has something to do.</summary>
    NeedsPerson = 0,

    /// <summary>Not processed yet, or between tries: they go on by themselves.</summary>
    Waiting,

    /// <summary>Everything that ended well: used, nothing new in it, skipped as told, or tested.</summary>
    Done,

    All,
}

/// <summary>
/// The messages that ended, or wait, for one cause on one connection: one problem, however many messages it holds up.
/// </summary>
/// <param name="ReasonKey">Tells this reason from the cause's others, to list its messages or have them processed again; null for those that wait.</param>
/// <param name="Reason">Why, in plain words; null for those that wait.</param>
/// <param name="IsKept">What they carried is still kept, of some of them at least: where it is not, only the other system can mend them, by sending them again.</param>
/// <param name="CanProcessAgain">How many of them can be processed again now.</param>
/// <param name="WhyNot">Why none of them can, when it is the connection that stops it; otherwise null.</param>
/// <param name="Retrying">Of those that wait: how many wait for another try after an error on our side.</param>
/// <param name="Late">Of those that wait: how many should have been processed and were not, for longer than the agency's minutes before an alert.</param>
/// <param name="SentBack">Of those that wait: how many a person sent back and the worker has not been through since.</param>
public sealed record InterfaceMessageGroupDto(
    Guid ConnectionId,
    string ConnectionName,
    bool TestMode,
    InterfaceMessageOutcome Outcome,
    InterfaceHeldCause? HeldCause,
    string? ReasonKey,
    string? Reason,
    int Messages,
    DateTime OldestUtc,
    DateTime NewestUtc,
    bool IsKept,
    int CanProcessAgain,
    string? WhyNot,
    int Retrying,
    int Late,
    int SentBack);

/// <summary>One message in the monitor's list.</summary>
/// <param name="MessageTypeKey">Which type it is, for the words that tell what became of one of it; <paramref name="MessageType"/> is its name.</param>
/// <param name="BatchPosition">Its place in the file it came in; null when it came by itself.</param>
/// <param name="Retrying">It waits because its last try met a problem on our side, and is tried again at <paramref name="NextAttemptUtc"/>.</param>
/// <param name="CallId">The call it added, updated or came too late for, when the reader may see that call.</param>
/// <param name="RecordWithheld">It names a record the reader may not see.</param>
public sealed record InterfaceMessageListItemDto(
    Guid Id,
    Guid ConnectionId,
    string ConnectionName,
    string MessageTypeKey,
    string MessageType,
    bool TestMode,
    DateTime ReceivedUtc,
    int? BatchPosition,
    InterfaceMessageOutcome Outcome,
    InterfaceHeldCause? HeldCause,
    string? Reason,
    int Tries,
    DateTime? NextAttemptUtc,
    bool Retrying,
    Guid? CallId,
    string? CallNumber,
    bool RecordWithheld) : IAuditSubjects
{
    /// <summary>For the audit row of what showed it: the message, and the call it names when it is shown.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects()
    {
        yield return AuditSubject.ById(AuditSubjects.InterfaceMessage, Id);
        if (CallId is { } callId)
            yield return AuditSubject.ById(AuditSubjects.CallForService, callId);
    }
}

/// <summary>One page of the monitor's list, and how many days back it looks.</summary>
/// <param name="RecordCallsLeftOut">
/// What the other system says of records of ours (a jail, of an arrest) is not listed or counted unless it needs a person, because the reader is not told of court
/// orders (<see cref="InterfaceMessageReading.ToldTo"/>). True for such a reader whether or not any came.
/// </param>
public sealed record InterfaceMessagePageDto(
    IReadOnlyList<InterfaceMessageListItemDto> Items, int TotalCount, int PageNumber, int PageSize, int Days, bool RecordCallsLeftOut) : IAuditSubjects
{
    /// <summary>Less the calls that <see cref="InterfaceMessageReading.ToldTo"/> keeps from some: the audit row, and its count, would tell its readers of them.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items.Where(i => !InterfaceMessageReading.IsKeptFromSome(i)).SelectMany(i => i.GetAuditSubjects());
}

/// <summary>One try at a message. <paramref name="MappingVersion"/> is the mapping it used; null for a try that got no further than reading.</summary>
public sealed record InterfaceMessageTryDto(
    int Number, DateTime StartedUtc, DateTime? EndedUtc, InterfaceAttemptResult Result, string? Reason, int? MappingVersion);

/// <summary>One message: how it came, what became of it and why, its tries, and what the reader can do about it. Nothing it carries.</summary>
/// <param name="HandedInBy">Who uploaded the file it came in, or "A connected system".</param>
/// <param name="Summary">Which of our fields it filled, by name and count.</param>
/// <param name="ContentKeptUntilUtc">When what it carries is deleted; null when it is gone already.</param>
/// <param name="ProcessAgainRefusal">Why it cannot be processed again now; null when it can.</param>
/// <param name="ContentRefusal">Why the reader cannot open what it carries; null when they can.</param>
public sealed record InterfaceMessageDto(
    InterfaceMessageListItemDto Message,
    string HandedInBy,
    string? Summary,
    DateTime? ProcessedUtc,
    DateTime? ContentKeptUntilUtc,
    Guid? DuplicateOfMessageId,
    DateTime? ProcessAgainUtc,
    string? ProcessAgainBy,
    string? ProcessAgainRefusal,
    string? ContentRefusal,
    IReadOnlyList<InterfaceMessageTryDto> Tries) : IAuditSubjects
{
    /// <summary>For the audit row: the message, and the call it names when it is shown.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Message.GetAuditSubjects();
}

/// <summary>A live connection with a problem a person should look at. <paramref name="SinceUtc"/> is when the oldest of it began.</summary>
/// <param name="NotProcessed">Messages that should have been processed and were not: the engine's worker is behind or stopped.</param>
/// <param name="LatestUtc">When the newest of it began, so a reader who hid the banner sees the next problem.</param>
/// <param name="SendProblem">Why its records wait to be sent: the other system is not answering, or refuses us (PR 12b, D27). Null when they do not.</param>
/// <param name="NotSent">Records that could not be sent and wait for a person.</param>
/// <param name="SendLate">Records that should have been sent and were not, though the other system answers and the connection lacks nothing: the engine's worker is behind or stopped.</param>
/// <param name="SendNeeds">What the connection lacks to send at all (PR 13), or what holds all sending up (the check after a restore, PR 14), in plain words that finish "Nothing can be sent now:"; empty when nothing. Whether or not anything waits.</param>
/// <param name="AcceptanceStopped">
/// Its automatic acceptance stopped itself, or a new matching stopped it (PR 23, A16 to A18): what it brings waits for a person until
/// someone with <c>interface.activate</c> starts it again. Told from the moment it stops, with no wait.
/// </param>
/// <param name="AcceptanceStopReason">Why, by one of <c>InterfaceAcceptanceStopReasons</c>, or a word a later release stored; the page has the words.</param>
public sealed record InterfaceProblemDto(
    Guid ConnectionId, string ConnectionName, int Held, int Failed, int NotProcessed, DateTime SinceUtc, DateTime LatestUtc,
    InterfaceFailureCause? SendProblem, int NotSent, int SendLate, IReadOnlyList<string> SendNeeds,
    bool AcceptanceStopped = false, string? AcceptanceStopReason = null);

/// <summary>What the menu and the banner show: one line per connection, never one per message.</summary>
public sealed record InterfaceAlertDto(IReadOnlyList<InterfaceProblemDto> Problems);

/// <summary>
/// What waits or needs a person, by connection and cause. Each connection's messages are its test ones while it is in set-up or
/// test and its live ones after, over the days the agency keeps what a message carries, as in <see cref="GetInterfaceActivityQuery"/>.
/// A retired connection's are left out unless it is asked for: nobody can do anything about them.
/// </summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceMessageGroupsQuery(Guid? ConnectionId = null) : IRequest<IReadOnlyList<InterfaceMessageGroupDto>>;

/// <summary>One page of messages, newest received first.</summary>
/// <param name="ReasonKey">One of the cause's reasons, as the groups name it.</param>
/// <param name="Day">Messages received on this day of the agency's calendar.</param>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.List)]
public sealed record GetInterfaceMessagesPageQuery(
    Guid? ConnectionId = null,
    InterfaceMessageView View = InterfaceMessageView.NeedsPerson,
    InterfaceMessageOutcome? Outcome = null,
    InterfaceHeldCause? HeldCause = null,
    [property: AuditKeep] string? ReasonKey = null,
    DateOnly? Day = null,
    int PageNumber = 1,
    int PageSize = ListPaging.DefaultPageSize) : IRequest<InterfaceMessagePageDto>;

/// <summary>One message, with its tries. Null when the agency has none of that id.</summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.View, Subject = AuditSubjects.InterfaceMessage, SubjectKey = nameof(MessageId))]
public sealed record GetInterfaceMessageQuery(Guid MessageId) : IRequest<InterfaceMessageDto?>;

/// <summary>
/// The problems of the agency's live connections that have lasted the agency's minutes before an alert, for the menu and the
/// banner, and each one whose automatic acceptance is stopped, from the moment it stops (PR 23). In the application only: it wakes nobody.
/// </summary>
[RequiresPermission(Permissions.InterfaceRead)]
[Audited(AuditKind.Reference)]
public sealed record GetInterfaceAlertQuery : IRequest<InterfaceAlertDto>;

public sealed class GetInterfaceMessagesPageValidator : AbstractValidator<GetInterfaceMessagesPageQuery>
{
    public GetInterfaceMessagesPageValidator()
    {
        this.AddPagingRules(x => x.PageNumber, x => x.PageSize);
        RuleFor(x => x.View).IsInEnum();
        RuleFor(x => x.Outcome).IsInEnum().When(x => x.Outcome is not null);
        RuleFor(x => x.HeldCause).IsInEnum().When(x => x.HeldCause is not null);
        RuleFor(x => x.ReasonKey).MaximumLength(InterfaceMessageReading.ReasonKeyLength);
        RuleFor(x => x.Day).Must(d => d is null || d.Value.Year is >= 1900 and <= 9000).WithMessage("Choose a date from 1900 on.");
    }
}

/// <summary>What the monitor's reads and "process again" share.</summary>
internal static class InterfaceMessageReading
{
    public const string NotFound = "Message not found.";

    public const int ReasonKeyLength = 16;

    /// <summary>A short key of a reason, so an address or a request can name one without carrying its sentence.</summary>
    public static string ReasonKeyOf(string reason) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reason)))[..ReasonKeyLength].ToLowerInvariant();

    /// <summary>One of the agency's connections, as the monitor needs it.</summary>
    public sealed record Connection(Guid Id, string Name, InterfaceConnectionStatus Status, string ConnectorKey)
    {
        /// <summary>It is in set-up or test: what it receives is a test (D4).</summary>
        public bool Testing => Status is InterfaceConnectionStatus.Setup or InterfaceConnectionStatus.Test;

        /// <summary>
        /// Why nothing of it can be processed again now, in plain words, or null: a message goes back only to a connection that
        /// receives, so it never waits unseen behind a switch.
        /// </summary>
        public string? WhyNotAgain => Status switch
        {
            InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Test => null,
            InterfaceConnectionStatus.Paused => "The connection is paused. Turn it on first.",
            InterfaceConnectionStatus.Retired => "The connection is retired, so nothing it received is processed any more.",
            _ => "The connection is still in set-up.",
        };
    }

    public static async Task<IReadOnlyDictionary<Guid, Connection>> ConnectionsAsync(
        IApplicationDbContext db, Guid agencyId, CancellationToken cancellationToken) =>
        await db.InterfaceConnections.AsNoTracking().Where(c => c.AgencyId == agencyId)
            .Select(c => new Connection(c.Id, c.Name, c.Status, c.ConnectorKey))
            .ToDictionaryAsync(c => c.Id, cancellationToken);

    /// <summary>
    /// The messages of <paramref name="connections"/> that count now: test ones of a connection in set-up or test, live ones of the
    /// others, received since <paramref name="fromUtc"/>.
    /// </summary>
    public static IQueryable<InterfaceMessage> Current(
        IApplicationDbContext db, Guid agencyId, IEnumerable<Connection> connections, DateTime fromUtc)
    {
        var all = connections.ToList();
        var testing = all.Where(c => c.Testing).Select(c => c.Id).ToList();
        var others = all.Where(c => !c.Testing).Select(c => c.Id).ToList();
        return db.InterfaceMessages.AsNoTracking().Where(m =>
            m.AgencyId == agencyId && m.ReceivedUtc >= fromUtc
            && ((m.TestMode && testing.Contains(m.ConnectionId)) || (!m.TestMode && others.Contains(m.ConnectionId))));
    }

    /// <summary>
    /// The types whose messages say something of a record of ours, as the other system's own calls about it (a custody status, PR 13b). The audit log's
    /// rows of them are kept from the same readers (<c>AuditLogInterfaceCalls</c>).
    /// </summary>
    internal static readonly IReadOnlyList<string> AboutOurRecords =
        InterfaceMessageTypes.All.Where(t => t is { Direction: InterfaceDirection.Inbound, ContentGoesWithOutcome: true }).Select(t => t.Key).Distinct().ToList();

    /// <summary>
    /// What of <paramref name="messages"/> the reader is told of, by a line or a count. The other system calls about a record it was sent, so a reader who counts its calls
    /// beside the lines of what was sent could tell that a line is kept from them for a court order: such calls are for who carries orders out and reads the register (the
    /// owner's ruling of 23 December 2026 on what names a record). One that is held or failed waits for a person, and is told to all; so is a test one, which is
    /// about no record.
    /// </summary>
    public static IQueryable<InterfaceMessage> ToldTo(this IQueryable<InterfaceMessage> messages, RecordAccess access) =>
        InterfaceReleaseReading.LeavesOutCourtOrders(access)
            ? messages.Where(m => m.TestMode || m.Outcome == InterfaceMessageOutcome.Held || m.Outcome == InterfaceMessageOutcome.Failed
                                  || !AboutOurRecords.Contains(m.MessageTypeKey))
            : messages;

    /// <summary>Whether <see cref="ToldTo"/> leaves the message out for some readers.</summary>
    public static bool IsKeptFromSome(InterfaceMessageListItemDto message) =>
        !message.TestMode && message.Outcome is not (InterfaceMessageOutcome.Held or InterfaceMessageOutcome.Failed) && AboutOurRecords.Contains(message.MessageTypeKey);

    /// <summary>
    /// Whether the reader is to be told that <see cref="ToldTo"/> leaves calls out: a connection's connector takes such calls in this release. Never whether any came.
    /// </summary>
    public static bool LeavesCallsOut(RecordAccess access, IInterfaceConnectorRegistry registry, IEnumerable<string> connectorKeys) =>
        InterfaceReleaseReading.LeavesOutCourtOrders(access)
        && connectorKeys.Any(key => registry.Find(key)?.Descriptor.MessageTypes.Any(t => AboutOurRecords.Contains(t.Key)) == true);

    /// <summary>The message of <paramref name="cause"/> whose reason has the key, or null when none in <paramref name="query"/> has.</summary>
    public static async Task<string?> ReasonOfKeyAsync(IQueryable<InterfaceMessage> query, string key, CancellationToken cancellationToken) =>
        (await query.Where(m => m.OutcomeReason != null).Select(m => m.OutcomeReason!).Distinct().ToListAsync(cancellationToken))
        .FirstOrDefault(r => ReasonKeyOf(r) == key);

    /// <summary>
    /// A waiting message that should have been processed by <paramref name="byUtc"/>: due since then, or in a try begun by then that
    /// has not ended. None of a connection that was turned on (or put in test) later: what waited for that is only now being taken.
    /// </summary>
    public static IQueryable<InterfaceMessage> LateSince(this IQueryable<InterfaceMessage> waiting, IApplicationDbContext db, DateTime byUtc) =>
        waiting.Where(m => m.Outcome == InterfaceMessageOutcome.Waiting
                           && (m.ProcessingStartedUtc ?? m.NextAttemptUtc ?? m.ProcessAgainUtc ?? m.ReceivedUtc) <= byUtc
                           && !db.InterfaceConnectionChanges.Any(c => c.AgencyId == m.AgencyId && c.ConnectionId == m.ConnectionId
                                                                      && c.Kind == InterfaceConnectionChangeKinds.StatusChanged && c.ChangedAtUtc > byUtc));

    /// <summary>How far back the messages of <paramref name="connections"/> are kept whole: as long as content is, test ones a week.</summary>
    public static int DaysKept(IReadOnlyCollection<Connection> connections, int contentDays) =>
        connections.Count > 0 && connections.All(c => c.Testing) ? Math.Min(contentDays, InterfaceMessage.TestMessagesKept.Days) : contentDays;

    /// <summary>
    /// The rows as the list shows them. A call is named only while the reader may see it (D11); otherwise the row says that it
    /// names one, and nothing of it.
    /// </summary>
    public static async Task<IReadOnlyList<InterfaceMessageListItemDto>> ToItemsAsync(
        IApplicationDbContext db, IReadOnlyDictionary<Guid, Connection> connections, IReadOnlyList<InterfaceMessage> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0)
            return [];
        var ids = rows.Select(r => r.Id).ToList();
        var named = await db.InterfaceMessageRecords.AsNoTracking().Where(r => ids.Contains(r.MessageId))
            .Select(r => new { r.MessageId, r.RecordType, r.RecordId }).ToListAsync(cancellationToken);
        var callIds = named.Where(r => r.RecordType == InterfaceMessageRecord.CallForServiceType).Select(r => r.RecordId).Distinct().ToList();
        var calls = await db.CallsForService.AsNoTracking().WhereVisibleTo(db.Access, db).Where(c => callIds.Contains(c.Id))
            .Select(c => new { c.Id, c.CallNumber }).ToDictionaryAsync(c => c.Id, c => c.CallNumber, cancellationToken);
        var records = named.ToLookup(r => r.MessageId, r => r.RecordId);

        return rows.Select(m =>
        {
            var seen = records[m.Id].Where(calls.ContainsKey).Select(id => (Guid?)id).FirstOrDefault();
            return new InterfaceMessageListItemDto(
                m.Id, m.ConnectionId, connections.GetValueOrDefault(m.ConnectionId)?.Name ?? string.Empty,
                m.MessageTypeKey, InterfaceMessageTypes.Find(m.MessageTypeKey, m.MessageTypeVersion)?.Name ?? m.MessageTypeKey, m.TestMode,
                m.ReceivedUtc, m.BatchPosition, m.Outcome, m.HeldCause == InterfaceHeldCause.None ? null : m.HeldCause, m.OutcomeReason,
                m.Attempts, m.NextAttemptUtc, m.Outcome == InterfaceMessageOutcome.Waiting && m.Attempts > m.EarlierAttempts && m.ProcessingStartedUtc is null, seen, seen is { } callId ? calls[callId] : null,
                RecordWithheld: records[m.Id].Any(id => !calls.ContainsKey(id)));
        }).ToList();
    }
}

public sealed class GetInterfaceMessageGroupsHandler(IApplicationDbContext db, ITenantProvider tenant, TimeProvider clock)
    : IRequestHandler<GetInterfaceMessageGroupsQuery, IReadOnlyList<InterfaceMessageGroupDto>>
{
    public async Task<IReadOnlyList<InterfaceMessageGroupDto>> Handle(GetInterfaceMessageGroupsQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var settings = await InterfaceSettings.ReadAsync(db, agencyId, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var connections = await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken);
        var asked = connections.Values
            .Where(c => request.ConnectionId is { } id ? c.Id == id : c.Status != InterfaceConnectionStatus.Retired).ToList();
        var messages = InterfaceMessageReading.Current(db, agencyId, asked, now.AddDays(-settings.ContentDays)).ToldTo(db.Access);

        var ended = await messages
            .Where(m => m.Outcome == InterfaceMessageOutcome.Held || m.Outcome == InterfaceMessageOutcome.Failed)
            .GroupBy(m => new { m.ConnectionId, m.TestMode, m.Outcome, m.HeldCause, m.OutcomeReason })
            .Select(g => new
            {
                g.Key,
                Messages = g.Count(),
                Oldest = g.Min(m => m.ReceivedUtc),
                Newest = g.Max(m => m.ReceivedUtc),
                Kept = g.Count(m => m.ContentClearedUtc == null && m.ContentDigest != null),
            })
            .ToListAsync(cancellationToken);
        var waiting = await messages.Where(m => m.Outcome == InterfaceMessageOutcome.Waiting)
            .GroupBy(m => new { m.ConnectionId, m.TestMode })
            .Select(g => new
            {
                g.Key.ConnectionId,
                g.Key.TestMode,
                Messages = g.Count(),
                Oldest = g.Min(m => m.ReceivedUtc),
                Newest = g.Max(m => m.ReceivedUtc),
                Retrying = g.Count(m => m.Attempts > m.EarlierAttempts && m.ProcessingStartedUtc == null),
                SentBack = g.Count(m => m.ProcessAgainUtc != null && (m.Attempts == m.EarlierAttempts || m.ProcessingStartedUtc != null)),
            })
            .ToListAsync(cancellationToken);
        var late = await messages.LateSince(db, now.AddMinutes(-settings.NoAnswerAlertMinutes))
            .GroupBy(m => m.ConnectionId)
            .Select(g => new { ConnectionId = g.Key, Messages = g.Count() })
            .ToDictionaryAsync(g => g.ConnectionId, g => g.Messages, cancellationToken);

        var needing = ended.Select(g =>
        {
            var connection = connections[g.Key.ConnectionId];
            return new InterfaceMessageGroupDto(
                connection.Id, connection.Name, g.Key.TestMode, g.Key.Outcome,
                g.Key.HeldCause == InterfaceHeldCause.None ? null : g.Key.HeldCause,
                g.Key.OutcomeReason is { } reason ? InterfaceMessageReading.ReasonKeyOf(reason) : null, g.Key.OutcomeReason,
                g.Messages, g.Oldest, g.Newest, IsKept: g.Kept > 0, connection.WhyNotAgain is null ? g.Kept : 0, connection.WhyNotAgain, Retrying: 0, Late: 0, SentBack: 0);
        });
        var going = waiting.Select(g =>
        {
            var connection = connections[g.ConnectionId];
            // A paused connection's wait because it is paused, which is not late.
            var isLate = connection.WhyNotAgain is null ? late.GetValueOrDefault(g.ConnectionId) : 0;
            return new InterfaceMessageGroupDto(
                connection.Id, connection.Name, g.TestMode, InterfaceMessageOutcome.Waiting, null, null, null,
                g.Messages, g.Oldest, g.Newest, IsKept: true, 0, connection.WhyNotAgain, g.Retrying, isLate, g.SentBack);
        });
        return needing
            .OrderByDescending(g => g.Outcome == InterfaceMessageOutcome.Failed).ThenByDescending(g => g.Messages)
            .ThenBy(g => g.ConnectionName, StringComparer.OrdinalIgnoreCase).ThenBy(g => g.HeldCause).ThenBy(g => g.ReasonKey, StringComparer.Ordinal)
            .Concat(going.OrderBy(g => g.ConnectionName, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }
}

public sealed class GetInterfaceMessagesPageHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<GetInterfaceMessagesPageQuery, InterfaceMessagePageDto>
{
    public async Task<InterfaceMessagePageDto> Handle(GetInterfaceMessagesPageQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connections = await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken);
        var asked = connections.Values
            .Where(c => request.ConnectionId is { } id ? c.Id == id : c.Status != InterfaceConnectionStatus.Retired).ToList();
        var days = InterfaceMessageReading.DaysKept(asked, InterfaceSettings.From(settings).ContentDays);
        var query = InterfaceMessageReading.Current(db, agencyId, asked, clock.GetUtcNow().UtcDateTime.AddDays(-days)).ToldTo(db.Access);
        var leftOut = InterfaceMessageReading.LeavesCallsOut(db.Access, registry, asked.Where(c => !c.Testing).Select(c => c.ConnectorKey));

        query = request.View switch
        {
            InterfaceMessageView.NeedsPerson => query.Where(m => m.Outcome == InterfaceMessageOutcome.Held || m.Outcome == InterfaceMessageOutcome.Failed),
            InterfaceMessageView.Waiting => query.Where(m => m.Outcome == InterfaceMessageOutcome.Waiting),
            InterfaceMessageView.Done => query.Where(m => m.Outcome != InterfaceMessageOutcome.Held && m.Outcome != InterfaceMessageOutcome.Failed
                                                          && m.Outcome != InterfaceMessageOutcome.Waiting),
            _ => query,
        };
        if (request.Outcome is { } outcome)
            query = query.Where(m => m.Outcome == outcome);
        if (request.HeldCause is { } cause)
            query = query.Where(m => m.HeldCause == cause);
        if (request.Day is { } day)
        {
            var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
            var (start, end) = (AgencyTimeZone.DayStartUtc(day, zone), AgencyTimeZone.DayStartUtc(day.AddDays(1), zone));
            query = query.Where(m => m.ReceivedUtc >= start && m.ReceivedUtc < end);
        }
        if (!string.IsNullOrEmpty(request.ReasonKey))
        {
            // None left with it: the last of the group was processed again.
            if (await InterfaceMessageReading.ReasonOfKeyAsync(query, request.ReasonKey, cancellationToken) is not { } reason)
                return new InterfaceMessagePageDto([], 0, 1, request.PageSize, days, leftOut);
            query = query.Where(m => m.OutcomeReason == reason);
        }

        var (rows, total, page) = await query
            .OrderByDescending(m => m.ReceivedUtc).ThenByDescending(m => m.BatchPosition ?? 0).ThenByDescending(m => m.Id)
            .ReadPageAsync(request.PageNumber, request.PageSize, cancellationToken);
        return new InterfaceMessagePageDto(
            await InterfaceMessageReading.ToItemsAsync(db, connections, rows, cancellationToken), total, page, request.PageSize, days, leftOut);
    }
}

public sealed class GetInterfaceMessageHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IUserLookupService users)
    : IRequestHandler<GetInterfaceMessageQuery, InterfaceMessageDto?>
{
    public async Task<InterfaceMessageDto?> Handle(GetInterfaceMessageQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var message = await db.InterfaceMessages.AsNoTracking().ToldTo(db.Access).Include(m => m.AttemptHistory)
            .FirstOrDefaultAsync(m => m.Id == request.MessageId && m.AgencyId == agencyId, cancellationToken);
        if (message is null)
            return null;
        var connections = await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken);
        var connection = connections[message.ConnectionId];
        var item = (await InterfaceMessageReading.ToItemsAsync(db, connections, [message], cancellationToken))[0];
        var names = await users.GetDisplayNamesAsync(
            new[] { message.ReceivedByUserId, message.ProcessAgainByUserId }.OfType<Guid>().Distinct(), cancellationToken);
        string NameOf(Guid id) => names.GetValueOrDefault(id) ?? "A former user";

        var kept = message.ContentDigest is not null && message.ContentClearedUtc is null;
        var keptFor = message.TestMode
            ? InterfaceMessage.TestMessagesKept
            : TimeSpan.FromDays((await InterfaceSettings.ReadAsync(db, agencyId, cancellationToken)).ContentDays);
        return new InterfaceMessageDto(
            item,
            message.ReceivedByUserId is { } by ? NameOf(by) : "A connected system",
            message.Summary,
            message.ProcessedUtc,
            kept ? message.ReceivedUtc + keptFor : null,
            message.DuplicateOfMessageId,
            message.ProcessAgainUtc,
            message.ProcessAgainByUserId is { } again ? NameOf(again) : null,
            InterfaceMessagesAgain.Refusal(message, connection),
            InterfaceMessageContents.Refusal(currentUser, db.Access, message, item.RecordWithheld),
            message.AttemptHistory.OrderBy(a => a.Number).ThenBy(a => a.StartedUtc)
                .Select(a => new InterfaceMessageTryDto(a.Number, a.StartedUtc, a.EndedUtc, a.Result, a.Reason, a.MappingVersion)).ToList());
    }
}

public sealed class GetInterfaceAlertHandler(
    IApplicationDbContext db, ITenantProvider tenant, IInterfaceConnectorRegistry registry, IFieldProtector protector, IOptionsMonitor<InterfaceHostOptions> host,
    InterfaceDeliveryWatch deliveryWatch, TimeProvider clock)
    : IRequestHandler<GetInterfaceAlertQuery, InterfaceAlertDto>
{
    public async Task<InterfaceAlertDto> Handle(GetInterfaceAlertQuery request, CancellationToken cancellationToken)
    {
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var live = (await InterfaceMessageReading.ConnectionsAsync(db, agencyId, cancellationToken)).Values
            .Where(c => c.Status == InterfaceConnectionStatus.Live).ToList();
        if (live.Count == 0)
            return new InterfaceAlertDto([]);

        var agency = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var settings = InterfaceSettings.From(agency);
        var now = clock.GetUtcNow().UtcDateTime;
        var by = now.AddMinutes(-settings.NoAnswerAlertMinutes);
        // One nobody can mend (a file that cannot be read) stays in the monitor as long as its content is kept, and stops calling
        // for attention on every page after the agency's days.
        var recent = now.AddDays(-settings.AlertDays);
        // Every one, those a reader is not told of elsewhere too (InterfaceMessageReading.ToldTo): what is told here is what needs a person or stands still.
        var messages = InterfaceMessageReading.Current(db, agencyId, live, now.AddDays(-settings.ContentDays));
        var ended = await messages
            .Where(m => (m.Outcome == InterfaceMessageOutcome.Held || m.Outcome == InterfaceMessageOutcome.Failed) && m.ProcessedUtc >= recent)
            .GroupBy(m => m.ConnectionId)
            .Select(g => new
            {
                ConnectionId = g.Key,
                Held = g.Count(m => m.Outcome == InterfaceMessageOutcome.Held),
                Failed = g.Count(m => m.Outcome == InterfaceMessageOutcome.Failed),
                Since = g.Min(m => m.ProcessedUtc)!.Value,
                Latest = g.Max(m => m.ProcessedUtc)!.Value,
            })
            .Where(g => g.Since <= by)
            .ToDictionaryAsync(g => g.ConnectionId, cancellationToken);
        var late = await messages.LateSince(db, by)
            .GroupBy(m => m.ConnectionId)
            .Select(g => new
            {
                ConnectionId = g.Key,
                Messages = g.Count(),
                Since = g.Min(m => m.ProcessingStartedUtc ?? m.NextAttemptUtc ?? m.ProcessAgainUtc ?? m.ReceivedUtc),
                Latest = g.Max(m => m.ProcessingStartedUtc ?? m.NextAttemptUtc ?? m.ProcessAgainUtc ?? m.ReceivedUtc),
            })
            .ToDictionaryAsync(g => g.ConnectionId, cancellationToken);
        var stopped = await InterfaceSendReading.StoppedAsync(db, registry, protector, host.CurrentValue, agency.State, agencyId, live, now, cancellationToken);
        var sending = await InterfaceSendReading.ProblemsAsync(
            db, deliveryWatch, agencyId, InterfaceSendReading.WithTheRestoreHold(stopped, live, deliveryWatch, by), by, recent, cancellationToken);

        // A stop of automatic acceptance (PR 23, A18) is a state a person ends, not a delay that may pass: told at once, until someone
        // starts it again. The connection still runs, so its other problems are counted beside it as ever.
        var liveIds = live.Select(c => c.Id).ToList();
        var stops = await db.InterfaceConnections.AsNoTracking()
            .Where(c => c.AgencyId == agencyId && liveIds.Contains(c.Id) && (c.AcceptanceStoppedUtc != null || c.AcceptanceStopReason != null))
            .Select(c => new { c.Id, c.AcceptanceStoppedUtc, c.AcceptanceStopReason })
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        return new InterfaceAlertDto(live
            .Select(c => (Connection: c, Ended: ended.GetValueOrDefault(c.Id), Late: late.GetValueOrDefault(c.Id), Sending: sending.GetValueOrDefault(c.Id),
                Stop: stops.GetValueOrDefault(c.Id)))
            .Where(p => p.Ended is not null || p.Late is not null || p.Sending is not null || p.Stop is not null)
            .Select(p => (Problem: p, StoppedUtc: p.Stop is null ? (DateTime?)null : p.Stop.AcceptanceStoppedUtc ?? now))
            .Select(p => new InterfaceProblemDto(
                p.Problem.Connection.Id, p.Problem.Connection.Name, p.Problem.Ended?.Held ?? 0, p.Problem.Ended?.Failed ?? 0, p.Problem.Late?.Messages ?? 0,
                new[] { p.Problem.Ended?.Since, p.Problem.Late?.Since, p.Problem.Sending?.SinceUtc, p.StoppedUtc }.Min()!.Value,
                new[] { p.Problem.Ended?.Latest, p.Problem.Late?.Latest, p.Problem.Sending?.LatestUtc, p.StoppedUtc }.Max()!.Value,
                p.Problem.Sending?.Cause, p.Problem.Sending?.NotSent ?? 0, p.Problem.Sending?.Late ?? 0, p.Problem.Sending?.Needs ?? [],
                p.Problem.Stop is not null, p.Problem.Stop?.AcceptanceStopReason))
            .OrderBy(p => p.SinceUtc).ThenBy(p => p.ConnectionId)
            .ToList());
    }
}
