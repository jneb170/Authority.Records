using System.Security.Cryptography;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Mapping;

// The test bench on what really came (roadmap 1G.0 PR 15b, D32): a draft, or an earlier version somebody would bring back, run on the connection's last messages beside the
// version that is live. Nothing is applied, held or counted by it. All of it is for who could open those messages (InterfaceMessageContents), the counts too: whoever writes
// the draft chooses what it asks of a value, so how many messages it holds is an answer about what they say.

/// <summary>One of our fields that comes out differently, and in how many of the messages.</summary>
public sealed record InterfaceRecentFieldDto(string Field, string Name, int Messages);

/// <summary>Why messages would be held by the version that was run, and how many.</summary>
public sealed record InterfaceRecentHeldDto(InterfaceHeldCause Cause, string Reason, int Messages);

/// <summary>One field of one item, as the live version makes it and as the version that was run does; each cut as in a preview.</summary>
/// <param name="Item">Which item of the message, from 1.</param>
/// <param name="Live">Null where the live version leaves it empty, or skips or lacks the item.</param>
public sealed record InterfaceRecentChangeDto(int Item, string Field, string Name, string? Live, string? Now);

/// <summary>One message that comes out differently, or that the version would hold.</summary>
/// <param name="LiveOutcome"><c>Held</c>, <c>Skipped</c> or <c>Mapped</c> by the live version; null when nothing was compared.</param>
/// <param name="NowOutcome">The same by the version that was run.</param>
/// <param name="Reason">Why the version would hold it; null when it would not.</param>
/// <param name="Changes">At most <see cref="RunInterfaceMappingOnRecentHandler.MostChanges"/>.</param>
public sealed record InterfaceRecentMessageDto(
    Guid MessageId, DateTime ReceivedUtc, string? LiveOutcome, string NowOutcome, string? Reason, IReadOnlyList<InterfaceRecentChangeDto> Changes);

/// <summary>A mapping version run on the connection's last messages of its type (<see cref="RunInterfaceMappingOnRecentQuery"/>).</summary>
/// <param name="ComparedWith">The number of the live version each was also run through; null when none is live, or it is the one that was run.</param>
/// <param name="Messages">How many messages were run: the last ones whose content is kept, less repeats and <paramref name="LeftOut"/>.</param>
/// <param name="OldestUtc">When the first of them came; null when there are none.</param>
/// <param name="Mapped">By the version that was run, as are <paramref name="Held"/> and <paramref name="Skipped"/>.</param>
/// <param name="NotRead">Messages that cannot be opened or read, by any version: they are in no other count but <paramref name="Messages"/>.</param>
/// <param name="Same">Of those compared: how many come out just the same.</param>
/// <param name="HeldOnlyNow">Of those compared: how many the version would hold and the live one takes.</param>
/// <param name="HeldOnlyLive">Of those compared: how many the live one holds and the version would take.</param>
/// <param name="Fields">Of those both take or both hold: which of our fields come out differently, the most met first.</param>
/// <param name="Examples">The latest of those that come out differently or would be held, at most <see cref="RunInterfaceMappingOnRecentHandler.MostExamples"/>.</param>
/// <param name="LeftOut">Messages that are about a record the reader may not see: they were not run, and are in no other number.</param>
/// <param name="Opened">Each message that was run and could be read, and the calls it is about, for the audit row: the reader may see each.</param>
public sealed record InterfaceMappingOnRecentDto(
    Guid MappingId, int Number, int? ComparedWith, int Messages, DateTime? OldestUtc, int Mapped, int Held, int Skipped, int NotRead,
    int Same, int Different, int HeldOnlyNow, int HeldOnlyLive,
    IReadOnlyList<InterfaceRecentFieldDto> Fields, IReadOnlyList<InterfaceRecentHeldDto> HeldFor,
    IReadOnlyList<InterfaceRecentMessageDto> Examples, int LeftOut, [property: JsonIgnore] IReadOnlyList<AuditSubject> Opened) : IAuditSubjects
{
    /// <summary>Every message that was run is opened, as is each call it is about (D32): the counts tell of what those say that are not shown.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Opened;
}

/// <summary>
/// Runs one version of a connection's mapping on the last messages of its type, beside the version that is live, with today's crosswalk answers for both. It applies
/// nothing. Needs interface.content too, and what the message type takes to open, as reading the messages one by one does.
/// </summary>
[RequiresPermission(Permissions.InterfaceConfigure)]
[Audited(AuditKind.Admin)]
public sealed record RunInterfaceMappingOnRecentQuery(Guid ConnectionId, Guid MappingId) : IRequest<InterfaceMappingOnRecentDto>;

public sealed class RunInterfaceMappingOnRecentHandler(
    IApplicationDbContext db, ITenantProvider tenant, ICurrentUserContext currentUser, IInterfaceConnectorRegistry registry,
    IFieldProtector protector, IUserDirectory directory, TimeProvider clock)
    : IRequestHandler<RunInterfaceMappingOnRecentQuery, InterfaceMappingOnRecentDto>
{
    /// <summary>How many messages are run, how many are shown, and how many changes of one.</summary>
    public const int MostMessages = 100, MostExamples = 25, MostChanges = 40;

    /// <summary>It stops there, however few messages that is: one can be 8 MB.</summary>
    private const int MostBytes = 32 * 1024 * 1024;

    public async Task<InterfaceMappingOnRecentDto> Handle(RunInterfaceMappingOnRecentQuery request, CancellationToken cancellationToken)
    {
        InterfaceMappingSampleRules.RequireContent(currentUser, Doing);
        var agencyId = InterfaceConnectionRules.RequireAgency(tenant);
        var connection = await InterfaceConnectionRules.FindAsync(db, agencyId, request.ConnectionId, cancellationToken);
        var mapping = await InterfaceMappingRules.FindAsync(db, agencyId, request.ConnectionId, request.MappingId, cancellationToken);
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var (connector, type) = InterfaceMappingRules.RequireMappedType(registry, connection, settings.State, mapping.MessageTypeKey, mapping.MessageTypeVersion);
        if (Refusal(currentUser, db.Access, type) is { } refusal)
            throw new UnauthorizedAccessException(refusal);
        var receiver = InterfaceMappingSampleRules.Receiver(connector);
        var live = await db.InterfaceMappings.AsNoTracking().FirstOrDefaultAsync(
            m => m.ConnectionId == connection.Id && m.AgencyId == agencyId && m.MessageTypeKey == type.Key && m.MessageTypeVersion == type.Version
                 && m.Status == InterfaceMappingStatus.Live && m.Id != mapping.Id, cancellationToken);

        var book = await InterfaceCrosswalkLoader.LoadAsync(db, connection, type, cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(settings.Effective(ConfigurationKeys.TimeZoneId));
        var (nowLines, liveLines) = (mapping.Lines, live?.Lines);
        var filled = await InterfaceAgencyCodes.FillAsync(type, nowLines.Concat(liveLines ?? []).Select(l => l.To).Distinct(), db, directory, agencyId, cancellationToken);

        // As the monitor counts them: a connection's test messages while it is in set-up or test, its live ones after.
        var asked = new InterfaceMessageReading.Connection(connection.Id, connection.Name, connection.Status, connection.ConnectorKey);
        var from = clock.GetUtcNow().UtcDateTime.AddDays(-InterfaceSettings.From(settings).ContentDays);
        var recent = await InterfaceMessageReading.Current(db, agencyId, [asked], from)
            .Where(m => m.MessageTypeKey == type.Key && m.MessageTypeVersion == type.Version && m.Outcome != InterfaceMessageOutcome.Duplicate
                        && m.ContentDigest != null && m.ContentClearedUtc == null)
            .OrderByDescending(m => m.ReceivedUtc).ThenByDescending(m => m.BatchPosition ?? 0).ThenByDescending(m => m.Id)
            .Take(MostMessages).ToListAsync(cancellationToken);
        var items = (await InterfaceMessageReading.ToItemsAsync(db, new Dictionary<Guid, InterfaceMessageReading.Connection> { [asked.Id] = asked }, recent, cancellationToken))
            .ToDictionary(i => i.Id);

        var (run, mapped, held, skipped, notRead, same, heldOnlyNow, heldOnlyLive, leftOut, bytes) = (0, 0, 0, 0, 0, 0, 0, 0, 0, 0L);
        var oldest = (DateTime?)null;
        var fields = new Dictionary<string, int>(StringComparer.Ordinal);
        var heldFor = new Dictionary<(InterfaceHeldCause Cause, string Reason), int>();
        var examples = new List<InterfaceRecentMessageDto>();
        var opened = new List<AuditSubject>();
        foreach (var message in recent)
        {
            if (bytes >= MostBytes)
                break;
            // One at a time: nothing of a message is held in memory longer than its own turn.
            var stored = await db.InterfaceMessageContents.AsNoTracking()
                .Where(c => c.MessageId == message.Id && c.AgencyId == agencyId).Select(c => c.Protected).FirstOrDefaultAsync(cancellationToken);
            if (stored is null)
                continue; // Its days ended since the list was read.
            bytes += stored.Length;
            var read = await ReadAsync(receiver, message, type, stored, cancellationToken);
            // Asked as for opening the message, and before anything is made of it.
            var calls = read is { Readable: true } ? await InterfaceMessageContents.CallsAsync(db, message, type, read.Items, cancellationToken) : [];
            if (items[message.Id].RecordWithheld || calls is null)
            {
                leftOut++;
                continue;
            }
            run++;
            oldest = message.ReceivedUtc;
            if (read is not { Readable: true } reading)
            {
                notRead++;
                continue;
            }
            opened.Add(AuditSubject.ById(AuditSubjects.InterfaceMessage, message.Id));
            opened.AddRange(calls.Append(items[message.Id].CallId ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct()
                .Select(id => AuditSubject.ById(AuditSubjects.CallForService, id)));

            var now = Made.By(filled, nowLines, reading.Items, book, zone);
            var before = liveLines is null ? null : Made.By(filled, liveLines, reading.Items, book, zone);
            if (now.Verdict.HeldCause is { } cause)
            {
                held++;
                heldFor[(cause, now.Verdict.Reason)] = heldFor.GetValueOrDefault((cause, now.Verdict.Reason)) + 1;
            }
            else if (now.Verdict.Skipped)
                skipped++;
            else
                mapped++;

            var changes = new List<InterfaceRecentChangeDto>();
            if (before is not null)
            {
                changes = Changes(filled, before, now);
                if (now.Held && !before.Held)
                    heldOnlyNow++;
                else if (before.Held && !now.Held)
                    heldOnlyLive++;
                else if (changes.Count == 0 && now.Outcome == before.Outcome)
                {
                    same++;
                    continue;
                }
                if (now.Held == before.Held)
                    foreach (var field in changes.Select(c => c.Field).Distinct())
                        fields[field] = fields.GetValueOrDefault(field) + 1;
            }
            else if (!now.Held)
                continue;

            if (examples.Count < MostExamples)
                examples.Add(new InterfaceRecentMessageDto(
                    message.Id, message.ReceivedUtc, before?.Outcome, now.Outcome, now.Held ? now.Verdict.Reason : null, changes.Take(MostChanges).ToList()));
        }

        return new InterfaceMappingOnRecentDto(
            mapping.Id, mapping.Number, live?.Number, run, oldest, mapped, held, skipped, notRead,
            same, live is null ? 0 : run - notRead - same - heldOnlyNow - heldOnlyLive, heldOnlyNow, heldOnlyLive,
            fields.OrderByDescending(f => f.Value).ThenBy(f => f.Key, StringComparer.Ordinal)
                .Select(f => new InterfaceRecentFieldDto(f.Key, filled.Field(f.Key)!.Name, f.Value)).ToList(),
            heldFor.OrderByDescending(h => h.Value).ThenBy(h => h.Key.Reason, StringComparer.Ordinal)
                .Select(h => new InterfaceRecentHeldDto(h.Key.Cause, h.Key.Reason, h.Value)).ToList(),
            examples, leftOut, opened);
    }

    private const string Doing = "Trying a mapping on messages that came";

    /// <summary>
    /// Why the reader may not run a mapping on messages of <paramref name="type"/>, in plain words; null when they may. The counts would tell them what the messages say as
    /// surely as the messages do: a line that splits a caller's number at three digits of their choice leaves a field empty just where the number holds them.
    /// </summary>
    public static string? Refusal(ICurrentUserContext currentUser, RecordAccess access, InterfaceMessageType type) =>
        !currentUser.HasPermission(Permissions.InterfaceContent) ? $"{Doing} takes the permission {Permissions.InterfaceContent}."
        : InterfaceMessageContents.TypeRefusal(currentUser, access, type) is { } why ? $"{Doing} reads them. {why}"
        : null;

    /// <summary>What a version makes of a message's items, and what the inbound worker would do with it.</summary>
    private sealed record Made(IReadOnlyList<InterfaceMappedItem> Items, InterfaceMappingVerdict Verdict)
    {
        public bool Held => Verdict.HeldCause is not null;

        public string Outcome => Held ? "Held" : Verdict.Skipped ? "Skipped" : "Mapped";

        public static Made By(
            InterfaceMessageType type, IReadOnlyList<InterfaceMappingLine> lines, IReadOnlyList<InterfaceReadItem> read, InterfaceCrosswalkBook book, TimeZoneInfo zone)
        {
            var isCall = type.Key == CallForServiceMessage.Key;
            if (isCall && read.Count != 1)
                return new Made([], new InterfaceMappingVerdict(InterfaceHeldCause.Unreadable, false, CallForServiceMessage.HoldsOneCall(read.Count), string.Empty));
            var items = read.Select(i => InterfaceMappingRunner.Run(type, lines, i, book, zone)).ToList();
            var verdict = InterfaceMappingRunner.Decide(type, items);
            if (isCall && verdict.Mapped)
                try
                {
                    CallForServiceMessage.Read(items[0]);
                }
                catch (CallFieldMissingException missing)
                {
                    verdict = verdict with { HeldCause = InterfaceHeldCause.RequiredFieldMissing, Reason = missing.Message };
                }
            return new Made(items, verdict);
        }
    }

    /// <summary>The fields that say something else, item by item. Both versions were run on the same items, so the two lists are as long.</summary>
    private static List<InterfaceRecentChangeDto> Changes(InterfaceMessageType type, Made before, Made now) =>
        before.Items.Zip(now.Items).SelectMany((pair, index) => type.Fields
                .Select(f => (Field: f, Live: pair.First.Values[f.Key], Now: pair.Second.Values[f.Key]))
                .Where(v => v.Live.Value != v.Now.Value || v.Live.State != v.Now.State)
                .Select(v => new InterfaceRecentChangeDto(index + 1, v.Field.Key, v.Field.Name, Shown(v.Field, v.Live), Shown(v.Field, v.Now))))
            .ToList();

    private static string? Shown(InterfaceMessageField field, InterfaceMappedValue made) => made switch
    {
        { State: InterfaceValueState.Unknown } => "Unknown",
        { State: InterfaceValueState.NotRecorded } => "Not recorded",
        { Value: { } value } => field.CodeList?.Codes.FirstOrDefault(c => c.Value == value)?.Label
                                ?? InterfaceMappingRunner.Shortened(value, InterfaceMappingSampleRules.PreviewValueLength),
        _ => null,
    };

    /// <summary>What the message held, or null when it cannot be opened on this server.</summary>
    private async Task<InterfaceReading?> ReadAsync(
        IInterfaceReceiver receiver, InterfaceMessage message, InterfaceMessageType type, byte[] stored, CancellationToken cancellationToken)
    {
        byte[] content;
        try
        {
            content = await protector.RevealAsync(stored, InterfaceMessageContent.ProtectionContext(message.Id), cancellationToken);
        }
        catch (FieldProtectionException)
        {
            return null;
        }
        try
        {
            return await receiver.ReadAsync(new InterfaceReceived(message.Id, type, content),
                new InterfaceReadContext(message.ConnectionId, message.AgencyId, message.TestMode), cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }
}
