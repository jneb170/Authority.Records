using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.References;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Interfaces;

/// <summary>Settings for <see cref="InboundMessageWorker"/>, section <c>Interfaces:InboundWorker</c>.</summary>
public sealed class InboundMessageWorkerOptions
{
    public const string SectionName = "Interfaces:InboundWorker";

    public bool Enabled { get; init; } = true;

    /// <summary>How often the worker looks for messages waiting.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a try may hold its claim before another worker takes the message as abandoned (it counts as a try).</summary>
    public TimeSpan ClaimTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>How many waiting messages one pass takes, oldest first.</summary>
    public int BatchSize { get; init; } = 50;
}

/// <summary>
/// The inbound worker (roadmap 1G.0, D8 step 3, D9): takes each stored message waiting, oldest received first, and processes it
/// in system mode pinned to its connection's agency, one scope per message, as <c>NibrsSubmissionWorker</c> does. A try is
/// claimed first (the message's row version decides between two workers) and counts toward the agency's tries setting
/// (<see cref="InterfaceSettings.SendTries"/>). Register it in one host only (the UI host).
/// </summary>
/// <remarks>
/// <para>
/// A try: the connection must still receive (a paused one's messages wait; a retired one's are held); the content is opened and
/// the connector reads it; content it cannot read is held for a person. A mapped connector's items go through the connection's
/// live mapping and crosswalks (PR 4): an unmatched code, a required field left empty or a value not read holds the message,
/// and a code answered "skip" skips it. A call for service is then applied (<see cref="CallForServiceWriter"/>, PR 5a): the call
/// is added, or replaced by the newer message, in the same save as the message's outcome; in test it is only found ready
/// (<see cref="InterfaceMessageOutcome.Tested"/>, D4). Another type is held as not applied.
/// </para>
/// <para>
/// A jail's custody status (<see cref="CustodyStatusMessage"/>, PR 13b) is read by our own contract, with no mapping, and put beside the arrest it names
/// (<see cref="OutsideReferences"/>). It ends as stored whether or not there is such an arrest, and what it carried is deleted with its outcome.
/// </para>
/// <para>
/// A repeat of an earlier message's content on the same connection and mode, from a source that gives no identifier, is a
/// <see cref="InterfaceMessageOutcome.Duplicate"/> when taking it again would say nothing new (D8): the call still stands as
/// the earlier one left it, or the earlier one was held, skipped or tested and this one ends the same way under the same
/// mapping. A repeat that would change something is applied: a call dispatch put back as it was, a file uploaded again after
/// a code was answered or the mapping corrected.
/// </para>
/// <para>
/// Our own error (the content's key cannot be read or is not in the ring, the connector fails) ends the try: the message
/// waits and is tried again until the tries run out, then is <see cref="InterfaceMessageOutcome.Failed"/>. Content that fails
/// its integrity check fails at once, with a critical log line: no other try could read it. Nothing of the content reaches a log line, an
/// outcome or a try's reason: an exception met while the content is open is logged by its type alone, since its message can
/// quote what it failed to read. The opened content is cleared when the try ends.
/// </para>
/// <para>
/// This worker never saves an incident, arrest, citation or case (D24): the pass runs inside <see cref="InterfaceEngineWork"/>,
/// and the context refuses such a save. The draft of a call it reads is <see cref="CallDraftWorker"/>'s to make (D17).
/// </para>
/// </remarks>
public sealed class InboundMessageWorker(
    IServiceProvider services,
    IHostApplicationLifetime lifetime,
    IOptions<InboundMessageWorkerOptions> options,
    TimeProvider time,
    ILogger<InboundMessageWorker> logger) : BackgroundService
{
    /// <summary>
    /// The most values with no answer one crosswalk of a connection lists (D9). A mapping that crosswalks a free-text field
    /// would otherwise list every value it meets, and such text can be a person's.
    /// </summary>
    public const int UnmatchedListCap = 1_000;

    /// <summary>A try's reason when the key that protects the content cannot be read here (its Data Protection key is missing).</summary>
    public const string ContentNotOpenedReason =
        "Its content could not be opened on this server (the key that protects it cannot be read). It is tried again.";

    /// <summary>A try's reason when the content names a key the ring does not have (an older copy of the accounts database).</summary>
    public const string ContentKeyUnknownReason =
        "Its content names a key this server's key ring does not have (the accounts database may be an older copy). It is tried again.";

    /// <summary>
    /// The reason a message failed at once because its stored content failed its integrity check: changed, or moved from
    /// another message, in the database. A retry cannot succeed.
    /// </summary>
    public const string ContentNotAuthenticReason =
        "Its stored content failed its integrity check (it was changed, or moved from another message, in the database). It " +
        "cannot be read and is not tried again: treat it as a suspected security incident.";

    /// <summary>A try's reason when the connector failed while reading.</summary>
    public const string ConnectorFailedReason =
        "The connector failed while reading it: an error on our side, logged by its kind and this message's number. It is tried again.";

    /// <summary>A try's reason when the content is in a format this server does not know (a later version stored it).</summary>
    public const string ContentFormatUnknownReason =
        "Its content is in a format this server does not know (a later version may have stored it). It is tried again.";

    /// <summary>A try's reason for any other error on our side: the outcome could not be saved, or a database could not be reached.</summary>
    public const string OurErrorReason =
        "An error on our side ended the try, logged by its kind and this message's number. It is tried again.";

    private readonly InboundMessageWorkerOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled || !await WaitForStartAsync(stoppingToken))
            return;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                // A full batch that all reached an outcome says more may be waiting (a day's file holds thousands): go on at once.
                if (await RunOnceAsync(stoppingToken) < _options.BatchSize)
                    await Task.Delay(_options.PollInterval, time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: a try under way gives its claim back (ProcessAsync), or its claim runs out and counts as a try.
        }
    }

    /// <summary>Processes the messages waiting now, oldest received first, at most a batch. Returns how many reached an outcome.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        List<Due> due;
        try
        {
            var now = time.GetUtcNow().UtcDateTime;
            var claimedBefore = now - _options.ClaimTimeout;
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // A paused connection's messages wait where they are, outside the batch, so they never crowd out the others.
            var connections = db.InterfaceConnections.IgnoreQueryFilters();
            due = await db.InterfaceMessages.IgnoreQueryFilters().AsNoTracking()
                .Where(m => m.Outcome == InterfaceMessageOutcome.Waiting && m.Direction == InterfaceDirection.Inbound
                            && (m.ProcessingStartedUtc == null || m.ProcessingStartedUtc <= claimedBefore)
                            && (m.NextAttemptUtc == null || m.NextAttemptUtc <= now)
                            && !connections.Any(c => c.Id == m.ConnectionId
                                                     && (c.Status == InterfaceConnectionStatus.Paused || c.Status == InterfaceConnectionStatus.Setup)))
                // One file's messages were all received at one moment: their place in it orders them (PR 5a).
                .OrderBy(m => m.ReceivedUtc).ThenBy(m => m.BatchPosition ?? 0).ThenBy(m => m.Id)
                .Take(Math.Max(1, _options.BatchSize))
                .Select(m => new Due(m.Id, m.JurisdictionId, m.AgencyId))
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The inbound interface worker could not list the messages waiting. It will try again at the next interval.");
            return 0;
        }

        var done = 0;
        foreach (var message in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await ProcessAsync(message, cancellationToken))
                done++;
        }
        return done;
    }

    /// <summary>One message, in a scope of its own: claim, try, record the outcome. True when it reached an outcome.</summary>
    private async Task<bool> ProcessAsync(Due due, CancellationToken cancellationToken)
    {
        using var scope = services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(due.JurisdictionId);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        using var system = SystemAccess.Begin();
        using var engine = InterfaceEngineWork.Begin();

        InterfaceMessage? message;
        InterfaceConnection? connection;
        int tries;
        try
        {
            message = await db.InterfaceMessages.IgnoreQueryFilters()
                .SingleOrDefaultAsync(m => m.Id == due.Id && m.JurisdictionId == due.JurisdictionId && m.AgencyId == due.AgencyId, cancellationToken);
            var now = time.GetUtcNow().UtcDateTime;
            if (message is null || !message.IsDue(now, _options.ClaimTimeout))
                return false;
            connection = await db.InterfaceConnections.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(c => c.Id == message.ConnectionId && c.JurisdictionId == due.JurisdictionId && c.AgencyId == due.AgencyId,
                    cancellationToken);
            if (connection?.Status is InterfaceConnectionStatus.Paused or InterfaceConnectionStatus.Setup)
                return false; // It waits until the connection receives again.

            tries = (await InterfaceSettings.ReadAsync(db, due.AgencyId, cancellationToken)).SendTries;
            var claimed = message.Claim(now, tries);
            if (!claimed)
                await LetContentGoAsync(db, message, now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (!claimed)
            {
                logger.LogWarning("Interface message {MessageId} on connection {ConnectionId} failed: its tries ran out ({Tries}).",
                    message.Id, message.ConnectionId, tries);
                return true;
            }
        }
        catch (DbUpdateConcurrencyException)
        {
            return false; // Another worker claimed it first.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Interface message {MessageId} could not be claimed. It will be tried at the next interval.", due.Id);
            return false;
        }

        try
        {
            var unmatched = new List<InterfaceUnmatchedValue>();
            var decided = await TryAsync(db, scope.ServiceProvider.GetRequiredService<IUserDirectory>(), message, connection, unmatched, cancellationToken);
            await LetContentGoAsync(db, message, Now, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            if (decided && unmatched.Count > 0)
                await ListUnmatchedAsync(connection!, unmatched, message, cancellationToken);
            if (!decided)
            {
                logger.LogInformation("Interface message {MessageId} on connection {ConnectionId} waits for an earlier message of the same content.",
                    message.Id, message.ConnectionId);
                return false;
            }
            logger.LogInformation("Interface message {MessageId} on connection {ConnectionId}: {Outcome} ({Cause}), try {Try}.",
                message.Id, message.ConnectionId, message.Outcome, message.HeldCause, message.Attempts);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await GiveBackAsync(due, message.Attempts);
            throw;
        }
        catch (DbUpdateConcurrencyException ex) when (!ex.Entries.Any(e => e.Entity is CallForService or CallRemarks or InterfaceSuggestion or InterfaceSendState or InterfaceOutsideReference))
        {
            // The try outlived its claim and another worker took the message: that try decides it.
            logger.LogWarning("Interface message {MessageId}: try {Try} outlived its claim, and another try took it over.", due.Id, message.Attempts);
            return false;
        }
        catch (Exception ex)
        {
            // Its type only, never the exception itself: met while the content was open, its message can quote it.
            var (reason, retry) = ex switch
            {
                FieldProtectionException { Reason: FieldProtectionFailure.KeyUnreadable } => (ContentNotOpenedReason, true),
                FieldProtectionException { Reason: FieldProtectionFailure.KeyUnknown } => (ContentKeyUnknownReason, true),
                FieldProtectionException { Reason: FieldProtectionFailure.FormatUnknown } => (ContentFormatUnknownReason, true),
                FieldProtectionException => (ContentNotAuthenticReason, false),
                ConnectorFailedException => (ConnectorFailedReason, true),
                _ => (OurErrorReason, true),
            };
            logger.Log(retry ? LogLevel.Error : LogLevel.Critical,
                "Interface message {MessageId} on connection {ConnectionId}: try {Try} failed with {ErrorType}{Detail}.",
                due.Id, message.ConnectionId, message.Attempts, (ex as ConnectorFailedException)?.InnerType ?? ex.GetType().FullName,
                ex is FieldProtectionException protection ? $" ({protection.Reason}, key {protection.KeyId})" : string.Empty);
            // Content that fails its integrity check fails at once: no other try can read it.
            return await MarkTryFailedAsync(due, message.Attempts, reason, tries, retry);
        }
    }

    /// <summary>
    /// The try itself. Sets the outcome on <paramref name="message"/> and returns true; or, when an earlier message of the same
    /// content is still being tried, gives the claim back for a later look and returns false. The caller saves either, then
    /// lists what the try put in <paramref name="unmatched"/>.
    /// </summary>
    private async Task<bool> TryAsync(AppDbContext db, IUserDirectory users, InterfaceMessage message, InterfaceConnection? connection,
        List<InterfaceUnmatchedValue> unmatched, CancellationToken cancellationToken)
    {
        if (connection is null || connection.Status == InterfaceConnectionStatus.Retired)
        {
            message.Hold(InterfaceHeldCause.ConnectionRetired, "The connection was retired before this message was processed.", null, null, Now);
            return true;
        }

        var type = InterfaceMessageTypes.Find(message.MessageTypeKey, message.MessageTypeVersion);
        if (type is null
            || services.GetRequiredService<IInterfaceConnectorRegistry>().Find(connection.ConnectorKey) is not IInterfaceReceiver receiver
            || !receiver.Descriptor.MessageTypes.Contains(type))
        {
            message.Hold(InterfaceHeldCause.ConnectorCannotRead,
                "The connection's connector does not read this message type in this release.", null, null, Now);
            return true;
        }

        var earlier = message.SourceMessageId is null ? await EarlierWithSameContentAsync(db, message, cancellationToken) : null;
        if (earlier is { StillTrying: true })
        {
            // Not yet a repeat: if the earlier one fails, this one gets its own chance. Not a try of its own.
            message.Defer(Now + InterfaceMessage.FirstWait);
            return false;
        }

        // Each ending below, unless the message repeats the earlier one and ends as it did: nothing new for a person to see (D8).
        bool SameAsEarlier(InterfaceMessageOutcome outcome, InterfaceHeldCause cause, int? mappingVersion)
        {
            if (earlier is null || earlier.Outcome != outcome || earlier.HeldCause != cause || earlier.MappingVersion != mappingVersion)
                return false;
            message.MarkDuplicateOf(earlier.Id, Now);
            return true;
        }

        void Hold(InterfaceHeldCause cause, string reason, string? summary, int? mappingVersion)
        {
            if (!SameAsEarlier(InterfaceMessageOutcome.Held, cause, mappingVersion))
                message.Hold(cause, reason, summary, mappingVersion, Now);
        }

        // PR 4: the live mapping makes the items our message type, each crosswalk translates a code, and an unmatched code
        // holds the message and is listed (D9).
        var mapping = !receiver.Descriptor.Mapped
            ? null
            : await db.InterfaceMappings.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(m => m.ConnectionId == connection.Id && m.JurisdictionId == connection.JurisdictionId
                                           && m.AgencyId == connection.AgencyId && m.MessageTypeKey == type.Key
                                           && m.MessageTypeVersion == type.Version && m.Status == InterfaceMappingStatus.Live, cancellationToken);

        if (type.Key != CustodyStatusMessage.Key && earlier is { Outcome: InterfaceMessageOutcome.Stored or InterfaceMessageOutcome.Suggested } && earlier.MappingVersion == mapping?.Number
            && !await AnsweredSinceAsync(db, connection, earlier.ProcessedUtc, cancellationToken)
            && await CallForServiceWriter.StandsAsLeftByAsync(db, message, earlier.Id, cancellationToken))
        {
            message.MarkDuplicateOf(earlier.Id, Now);
            return true;
        }

        var stored = await db.InterfaceMessageContents
            .Where(c => c.MessageId == message.Id && c.JurisdictionId == message.JurisdictionId && c.AgencyId == message.AgencyId)
            .Select(c => c.Protected)
            .SingleOrDefaultAsync(cancellationToken);
        if (stored is null)
        {
            Hold(InterfaceHeldCause.ContentGone, "Its content was no longer kept when it came to be processed.", null, null);
            return true;
        }

        var protector = services.GetRequiredService<IFieldProtector>();
        var content = await protector.RevealAsync(stored, InterfaceMessageContent.ProtectionContext(message.Id), cancellationToken);
        InterfaceReading reading;
        try
        {
            reading = await receiver.ReadAsync(
                new InterfaceReceived(message.Id, type, content),
                new InterfaceReadContext(connection.Id, connection.AgencyId, message.TestMode),
                cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            throw new ConnectorFailedException(ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }

        if (!reading.Readable)
        {
            Hold(InterfaceHeldCause.Unreadable, reading.UnreadableReason!, reading.Summary(), null);
            return true;
        }

        if (type.Key == CustodyStatusMessage.Key)
        {
            if (reading.Items.Count != 1)
                Hold(InterfaceHeldCause.Unreadable, $"A {type.Key} message is about one arrest; this one holds {reading.Items.Count} items.", reading.Summary(), null);
            else if (!CustodyStatusMessage.TryRead(reading.Items[0], Now, out var said, out var problem))
                Hold(problem.Cause, problem.Reason, reading.Summary(), null);
            else if (message.TestMode)
            {
                if (!SameAsEarlier(InterfaceMessageOutcome.Tested, InterfaceHeldCause.None, null))
                    message.Complete(InterfaceMessageOutcome.Tested, reading.Summary(), null, Now); // Nothing is looked for and nothing is written (D4).
            }
            else
            {
                // The same words again are looked at too: the arrest may take now what it did not then. Told as a repeat all the same, since another outcome would say that it was so.
                var again = earlier is { Outcome: InterfaceMessageOutcome.Stored };
                await OutsideReferences.ApplyAsync(db, message, said, again, Now, cancellationToken);
                // Stored, whether or not the arrest is one we hold and whether or not it was newer: any other outcome would tell which (OutsideReferences).
                if (!SameAsEarlier(InterfaceMessageOutcome.Stored, InterfaceHeldCause.None, null))
                    message.Complete(InterfaceMessageOutcome.Stored, reading.Summary(), null, Now);
            }
            return true;
        }

        if (!receiver.Descriptor.Mapped)
        {
            // Read straight into our message type (the loopback's own text, a state's format): nothing applies one yet.
            Hold(InterfaceHeldCause.NotApplied, $"It was read, and nothing applies a {type.Name} message in this release.", reading.Summary(), null);
            return true;
        }

        if (mapping is null)
        {
            Hold(InterfaceHeldCause.NoMapping, $"No mapping of {type.Name} is live on the connection.", reading.Summary(), null);
            return true;
        }

        var isCall = type.Key == CallForServiceMessage.Key;
        if (isCall && reading.Items.Count != 1)
        {
            // A file is split into its calls when it is uploaded; a system hands in one call a message.
            Hold(InterfaceHeldCause.Unreadable, $"A {type.Name} message holds one call; this one holds {reading.Items.Count}.", reading.Summary(), null);
            return true;
        }

        var lines = mapping.Lines;
        var lists = type.Fields.Where(f => f.CodeList is not null).Select(f => f.CodeList!.Key).Distinct().ToList();
        var entries = await CrosswalkEntries(db, connection, lists).AsNoTracking().ToListAsync(cancellationToken);
        var zone = AgencyTimeZone.FromConfigValue(
            (await AgencySettings.ReadAsync(db, connection.AgencyId, cancellationToken)).Effective(ConfigurationKeys.TimeZoneId));
        var filled = await InterfaceAgencyCodes.FillAsync(type, lines.Select(l => l.To), db, users, connection.AgencyId, cancellationToken);
        var book = new InterfaceCrosswalkBook(entries);
        var items = reading.Items.Select(item => InterfaceMappingRunner.Run(filled, lines, item, book, zone)).ToList();

        unmatched.AddRange(items.SelectMany(i => i.Unmatched));
        var verdict = InterfaceMappingRunner.Decide(filled, items);
        if (verdict.HeldCause is { } cause)
        {
            Hold(cause, verdict.Reason, verdict.Summary, mapping.Number);
        }
        else if (verdict.Skipped)
        {
            if (!SameAsEarlier(InterfaceMessageOutcome.Skipped, InterfaceHeldCause.None, mapping.Number))
                message.Skip(verdict.Reason, verdict.Summary, mapping.Number, Now);
        }
        else if (!isCall)
        {
            Hold(InterfaceHeldCause.NotApplied, $"It was read and mapped, and nothing applies a {type.Name} message in this release.",
                verdict.Summary, mapping.Number);
        }
        else
        {
            try
            {
                if (message.TestMode)
                {
                    CallForServiceMessage.Read(items[0]); // It holds what a call needs: no call is added (D4).
                    if (!SameAsEarlier(InterfaceMessageOutcome.Tested, InterfaceHeldCause.None, mapping.Number))
                        message.Complete(InterfaceMessageOutcome.Tested, verdict.Summary, mapping.Number, Now);
                }
                else
                {
                    var outcome = await CallForServiceWriter.ApplyAsync(db, protector, message, items[0], Now, cancellationToken);
                    message.Complete(outcome, verdict.Summary, mapping.Number, Now);
                }
            }
            catch (CallFieldMissingException missing)
            {
                Hold(InterfaceHeldCause.RequiredFieldMissing, missing.Message, verdict.Summary, mapping.Number);
            }
        }
        return true;
    }

    /// <summary>What a message carried goes with its outcome, whatever that is, for a type that says so (<see cref="InterfaceMessageType.ContentGoesWithOutcome"/>); the caller saves it with the outcome.</summary>
    private static async Task LetContentGoAsync(AppDbContext db, InterfaceMessage message, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (message.Outcome == InterfaceMessageOutcome.Waiting
            || InterfaceMessageTypes.Find(message.MessageTypeKey, message.MessageTypeVersion) is not { ContentGoesWithOutcome: true })
            return;
        db.InterfaceMessageContents.RemoveRange(await db.InterfaceMessageContents
            .Where(c => c.MessageId == message.Id && c.JurisdictionId == message.JurisdictionId && c.AgencyId == message.AgencyId).ToListAsync(cancellationToken));
        message.ContentGoes(nowUtc);
    }

    private DateTime Now => time.GetUtcNow().UtcDateTime;

    /// <summary>Whether a person answered one of the connection's crosswalk values since <paramref name="sinceUtc"/>: what a repeat means may have changed.</summary>
    private static Task<bool> AnsweredSinceAsync(AppDbContext db, InterfaceConnection connection, DateTime? sinceUtc, CancellationToken cancellationToken) =>
        db.InterfaceCrosswalkEntries.IgnoreQueryFilters()
            .AnyAsync(e => e.OwnerKind == InterfaceCrosswalkOwnerKind.Connection && e.ConnectionOrProjectId == connection.Id
                           && e.JurisdictionId == connection.JurisdictionId && e.AgencyId == connection.AgencyId
                           && e.AnsweredUtc != null && (sinceUtc == null || e.AnsweredUtc >= sinceUtc), cancellationToken);

    private static IQueryable<InterfaceCrosswalkEntry> CrosswalkEntries(AppDbContext db, InterfaceConnection connection, List<string> lists) =>
        db.InterfaceCrosswalkEntries.IgnoreQueryFilters()
            .Where(e => e.OwnerKind == InterfaceCrosswalkOwnerKind.Connection && e.ConnectionOrProjectId == connection.Id
                        && e.JurisdictionId == connection.JurisdictionId && e.AgencyId == connection.AgencyId && lists.Contains(e.ListKey));

    /// <summary>
    /// Puts each value a crosswalk had no answer for on the connection's unmatched list (D9): a row with no answer, or one more
    /// message held on the row already there. A list already holding <see cref="UnmatchedListCap"/> values with no answer takes no
    /// more: those messages are still held, and the warning says so by connection and list. Runs after the message's outcome
    /// is saved, in a scope of its own and read afresh, so a person answering the list (or another worker listing the same
    /// value) at the same moment never undoes the outcome: the loser of that race is logged, and the message stays held.
    /// </summary>
    /// <param name="message">
    /// The message that was held. One that repeats a message held for the same values is not counted twice: each value stays listed,
    /// or is listed again. One processed again (1G.0 PR 9) counts unless a try before held it for the same: that is, with the same
    /// mapping version or for the same reason (a guess where both changed in between: the count can then be one off). It lists the value as of the day it was received, so that the value is kept as long as
    /// what the message carried, and no longer (D32).
    /// </param>
    private async Task ListUnmatchedAsync(InterfaceConnection connection, IReadOnlyList<InterfaceUnmatchedValue> unmatched, InterfaceMessage message,
        CancellationToken cancellationToken)
    {
        var repeat = message.Outcome == InterfaceMessageOutcome.Duplicate;
        try
        {
            using var scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(connection.JurisdictionId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            using var system = SystemAccess.Begin();
            using var engine = InterfaceEngineWork.Begin();

            var lists = unmatched.Select(v => v.ListKey).Distinct(StringComparer.Ordinal).ToList();
            var entries = await CrosswalkEntries(db, connection, lists).ToListAsync(cancellationToken);
            var heldAt = time.GetUtcNow().UtcDateTime;
            var counted = repeat;
            if (message.ProcessAgainUtc is not null)
            {
                heldAt = message.ReceivedUtc;
                var held = await db.InterfaceMessages.IgnoreQueryFilters().Where(m => m.Id == message.Id).SelectMany(m => m.AttemptHistory)
                    .Where(a => a.Result == InterfaceAttemptResult.Held)
                    .Select(a => new { a.Number, a.MappingVersion, a.Reason }).ToListAsync(cancellationToken);
                counted |= held.Find(a => a.Number == message.Attempts) is { } last
                           && held.Exists(a => a.Number < last.Number && (a.MappingVersion == last.MappingVersion || a.Reason == last.Reason));
            }
            var seen = new HashSet<(string, string)>();
            foreach (var value in unmatched)
            {
                if (InterfaceCrosswalkEntry.MatchKeyOf(value.TheirValue) is not { } match || !seen.Add((value.ListKey, match)))
                    continue;
                if (entries.FirstOrDefault(e => e.ListKey == value.ListKey && e.MatchKey == match) is { } entry)
                {
                    if (entry.Disposition == InterfaceCrosswalkDisposition.NoneYet)
                        entry.Held(heldAt, counted);
                    continue;
                }
                if (entries.Count(e => e.ListKey == value.ListKey && e.Disposition == InterfaceCrosswalkDisposition.NoneYet) >= UnmatchedListCap)
                {
                    logger.LogWarning(
                        "Connection {ConnectionId}'s unmatched list for {ListKey} holds {Cap} values with no answer: a new one is not listed. Answer them, or check that the mapping crosswalks a code field.",
                        connection.Id, value.ListKey, UnmatchedListCap);
                    continue;
                }
                var added = InterfaceCrosswalkEntry.Unmatched(connection.JurisdictionId, connection.AgencyId, InterfaceCrosswalkOwnerKind.Connection,
                    connection.Id, value.ListKey, value.TheirValue, heldAt);
                entries.Add(added);
                db.InterfaceCrosswalkEntries.Add(added);
            }
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The host is stopping; the message's outcome is saved, and the next message held for the value lists it.
        }
        catch (Exception ex)
        {
            // Its type only: the exception can quote a value of theirs.
            logger.LogWarning(
                "Connection {ConnectionId}: the unmatched list could not be updated ({ErrorType}); the message is held all the same, and the next message held for the value lists it.",
                connection.Id, ex.GetType().FullName);
        }
    }

    /// <summary>
    /// The latest message received before this one on the same connection, in the same mode, of the same type, with the same
    /// content digest, that was neither a repeat itself nor failed (a repeat of a failed message gets its own chance): what
    /// this one may repeat (D8). One still waiting for its outcome comes first (<see cref="EarlierContent.StillTrying"/>): this
    /// one waits for it. Ordered by time received, then place in the file, then id, so two workers decide alike whichever they
    /// take first.
    /// </summary>
    private static async Task<EarlierContent?> EarlierWithSameContentAsync(AppDbContext db, InterfaceMessage message, CancellationToken cancellationToken)
    {
        if (message.ContentDigest is null)
            return null;
        var earlier = await db.InterfaceMessages.IgnoreQueryFilters().AsNoTracking()
            .Where(m => m.ConnectionId == message.ConnectionId && m.JurisdictionId == message.JurisdictionId && m.AgencyId == message.AgencyId
                        && m.Id != message.Id && m.TestMode == message.TestMode && m.Direction == InterfaceDirection.Inbound
                        && m.MessageTypeKey == message.MessageTypeKey && m.MessageTypeVersion == message.MessageTypeVersion
                        && m.ContentDigest == message.ContentDigest && m.ReceivedUtc <= message.ReceivedUtc
                        && m.Outcome != InterfaceMessageOutcome.Failed && m.Outcome != InterfaceMessageOutcome.Duplicate)
            .Select(m => new
            {
                m.Id, m.ReceivedUtc, Position = m.BatchPosition ?? 0, m.Outcome, m.HeldCause, m.ProcessedUtc,
                MappingVersion = m.AttemptHistory.OrderByDescending(a => a.Number).Select(a => a.MappingVersion).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var mine = (message.ReceivedUtc, message.BatchPosition ?? 0, message.Id);
        return earlier
            .Where(m => (m.ReceivedUtc, m.Position, m.Id).CompareTo(mine) < 0)
            .OrderByDescending(m => m.Outcome == InterfaceMessageOutcome.Waiting)
            .ThenByDescending(m => m.ReceivedUtc).ThenByDescending(m => m.Position).ThenByDescending(m => m.Id)
            .Select(m => new EarlierContent(m.Id, m.Outcome, m.HeldCause, m.MappingVersion, m.ProcessedUtc))
            .FirstOrDefault();
    }

    /// <summary>An earlier message of the same content, and how it ended, if it has.</summary>
    private sealed record EarlierContent(
        Guid Id, InterfaceMessageOutcome Outcome, InterfaceHeldCause HeldCause, int? MappingVersion, DateTime? ProcessedUtc)
    {
        /// <summary>It is still waiting for its outcome.</summary>
        public bool StillTrying => Outcome == InterfaceMessageOutcome.Waiting;
    }

    /// <summary>
    /// Records the failed try in a scope of its own, so nothing of the failed one is saved with it. Not cut short by the host
    /// stopping (a few seconds at most): the try failed on our side, and a stop is not what ended it.
    /// </summary>
    private async Task<bool> MarkTryFailedAsync(Due due, int attempt, string reason, int tries, bool retry)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var cancellationToken = timeout.Token;
            using var scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(due.JurisdictionId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            using var system = SystemAccess.Begin();
            using var engine = InterfaceEngineWork.Begin();
            var message = await db.InterfaceMessages.IgnoreQueryFilters()
                .SingleOrDefaultAsync(m => m.Id == due.Id && m.JurisdictionId == due.JurisdictionId && m.AgencyId == due.AgencyId, cancellationToken);
            // Still this try's claim: not one another worker took over after it ran out.
            if (message is null || message.Outcome != InterfaceMessageOutcome.Waiting || message.ProcessingStartedUtc is null || message.Attempts != attempt)
                return false;
            if (retry)
                message.TryFailed(reason, tries, time.GetUtcNow().UtcDateTime);
            else
                message.FailedForGood(reason, time.GetUtcNow().UtcDateTime);
            await LetContentGoAsync(db, message, time.GetUtcNow().UtcDateTime, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
            return message.Outcome == InterfaceMessageOutcome.Failed;
        }
        catch (Exception ex)
        {
            // Left claimed: its claim runs out, and the next try records it as abandoned.
            logger.LogError(ex, "Interface message {MessageId}: the failed try could not be recorded; its claim runs out and it is tried again.", due.Id);
            return false;
        }
    }

    /// <summary>Gives the claim back when the host stops mid-try, so the stop does not count as a try.</summary>
    private async Task GiveBackAsync(Due due, int attempt)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var scope = services.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(due.JurisdictionId);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            using var system = SystemAccess.Begin();
            using var engine = InterfaceEngineWork.Begin();
            var message = await db.InterfaceMessages.IgnoreQueryFilters()
                .SingleOrDefaultAsync(m => m.Id == due.Id && m.JurisdictionId == due.JurisdictionId && m.AgencyId == due.AgencyId, timeout.Token);
            if (message is { Outcome: InterfaceMessageOutcome.Waiting, ProcessingStartedUtc: not null } && message.Attempts == attempt)
            {
                message.GiveBackClaim();
                await db.SaveChangesAsync(timeout.Token);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Interface message {MessageId}: its claim could not be given back at shutdown; it runs out and counts as a try.", due.Id);
        }
    }

    /// <summary>True once the host has started (after migrations and the start-up steps); false if it is stopping first.</summary>
    private async Task<bool> WaitForStartAsync(CancellationToken stoppingToken)
    {
        if (lifetime.ApplicationStarted.IsCancellationRequested)
            return true;

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var onStarted = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
        await using var onStopping = stoppingToken.Register(() => started.TrySetCanceled(stoppingToken));
        try
        {
            await started.Task;
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private sealed record Due(Guid Id, Guid JurisdictionId, Guid AgencyId);

    /// <summary>The connector threw while reading: our own error. Carries only the type of what it threw, never the exception.</summary>
    private sealed class ConnectorFailedException(Exception inner) : Exception("The connector failed while reading.")
    {
        public string InnerType { get; } = inner.GetType().FullName ?? inner.GetType().Name;
    }
}
