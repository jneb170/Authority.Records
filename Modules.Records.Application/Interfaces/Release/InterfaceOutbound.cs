using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.References;
using Modules.Records.Application.ReadModels;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>What became of one record a connection was due to be sent, before anything is sent.</summary>
/// <param name="Release">The decision, with every reason when it withholds.</param>
/// <param name="Message">The message, when it may go; otherwise null.</param>
/// <param name="RecordVersion">The record's version the decision was made on.</param>
/// <param name="Marks">The restrictions the decision was made on.</param>
/// <param name="Facts">What else it was made on.</param>
public sealed record InterfacePrepared(
    InterfaceRelease Release, InterfaceOutboundMessage? Message, long RecordVersion, RecordRestrictions Marks, InterfaceReleaseFacts Facts)
{
    /// <summary>
    /// It may go, but the record was saved between the reading of what it says and of what the decision asks: there is no message yet, and it must be
    /// looked at again. Nothing else would say so: opening a record to edit it moves its version and raises nothing.
    /// </summary>
    public bool ChangedMeanwhile => Release.Sends && Message is null;
}

/// <summary>
/// The one way from a record to an outbound message (roadmap 1G.0 PR 12a, D18): read the record, ask the release decision, build.
/// Nothing else may call a message type's builder (<c>InterfaceReleaseGuardTests</c>), and nothing here sends or stores a message:
/// that is the delivery worker's (<c>OutboundDeliveryWorker</c>, PR 12b), which asks again just before each send.
/// </summary>
/// <remarks>
/// System mode, pinned to the connection's agency, whoever asks: a decision made with a user's eyes would miss the records it exists
/// to hold back. So nothing it returns is shown to a user as it is; <c>GetWouldBeSentQuery</c> says what may be shown.
/// </remarks>
public static class InterfaceOutbound
{
    /// <summary>
    /// The message of <paramref name="messageType"/> for one record as it now stands, or the decision that holds it back. Null when
    /// the record is not the agency's, is gone, or is not one the message is for (D26): nothing is sent and nothing is written.
    /// </summary>
    /// <param name="heldBackFields">What the agency holds back beside the other limits (D19): the rule's.</param>
    /// <param name="handedOver">
    /// What of the record the connection was handed before. What must now be held back is then told of also when the message is no longer for the record (D23), and an
    /// arrest that was voided since is cancelled where the connector has a message for it (PR 13b).
    /// </param>
    public static async Task<InterfacePrepared?> PrepareAsync(
        IApplicationDbContext db, ICaseAssigneeDirectory agencies, InterfaceConnection connection, IInterfaceConnector connector,
        InterfaceMessageType messageType, ArrestForBookingConditions conditions, Guid recordId, CancellationToken cancellationToken,
        IReadOnlySet<string>? heldBackFields = null, InterfaceHandedOver handedOver = default) =>
        (await PrepareAsync(db, agencies, connection, connector, messageType, conditions,
            new Dictionary<Guid, InterfaceHandedOver> { [recordId] = handedOver }, cancellationToken, heldBackFields)).GetValueOrDefault(recordId);

    /// <summary>
    /// The same of several records at once, for the sent-against-due report (PR 15b), which compares what would go now with what went: a record that nothing is sent of
    /// is left out. Few enough at a time that their ids fit in one query.
    /// </summary>
    /// <param name="records">Each record, and what of it the connection was handed before.</param>
    /// <param name="told">For a report that a person reads: the facts as that person may be told them (<see cref="InterfaceReleaseReading.AsToldTo"/>). Never for what is sent.</param>
    internal static async Task<IReadOnlyDictionary<Guid, InterfacePrepared>> PrepareAsync(
        IApplicationDbContext db, ICaseAssigneeDirectory agencies, InterfaceConnection connection, IInterfaceConnector connector,
        InterfaceMessageType messageType, ArrestForBookingConditions conditions, IReadOnlyDictionary<Guid, InterfaceHandedOver> records,
        CancellationToken cancellationToken, IReadOnlySet<string>? heldBackFields = null, Func<InterfaceReleaseFacts, InterfaceReleaseFacts>? told = null)
    {
        RequireArrestForBooking(connector, messageType);
        using var system = SystemAccess.Begin();
        var settings = await AgencySettings.ReadAsync(db, connection.AgencyId, cancellationToken);

        // The content first and the facts after it, so what is sent is never newer than what was decided on: a mark or an order that
        // came between the two is seen, and holds it back.
        var sources = await ArrestForBookingReader.ReadAsync(db, agencies, settings, connection.AgencyId, records.Keys.ToList(), cancellationToken);
        var voided = new Dictionary<Guid, ArrestCancelledSource>();
        if (connector.Descriptor.MessageTypes.Contains(ArrestCancelledMessage.Type))
            foreach (var id in records.Where(r => r.Value.TheyMayHaveIt && !sources.ContainsKey(r.Key)).Select(r => r.Key))
                if (await ArrestForBookingReader.ReadVoidedAsync(db, agencies, settings, connection.AgencyId, id, cancellationToken) is { } cancelled)
                    voided[id] = cancelled;

        var prepared = new Dictionary<Guid, InterfacePrepared>();
        foreach (var stands in await ArrestForBookingReader.StatesAsync(db, settings, connection.AgencyId, records.Keys.ToList(), cancellationToken))
        {
            var state = told is null ? stands : stands with { Facts = told(stands.Facts) };
            var id = state.Facts.RecordId;
            if (await OfAsync(state, sources.GetValueOrDefault(id), voided.GetValueOrDefault(id), records[id]) is { } made)
                prepared[id] = made;
        }
        return prepared;

        async Task<InterfacePrepared?> OfAsync(ArrestForBookingState state, ArrestForBookingSource? source, ArrestCancelledSource? cancelled, InterfaceHandedOver handedOver)
        {
            if (!handedOver.Before && !state.Meets(conditions))
                return null;

            // Voided before the person was booked (D23, D26): the other system is told, unless anything but the void itself would hold the arrest back. Then nothing is
            // sent, and the line below says that they still have it, as for an arrest of a connector with no such message.
            if (cancelled is not null && state.Facts.Deleted
                && Decide(connector, ArrestCancelledMessage.Type, settings.State, state.Facts with { Deleted = false }, heldBackFields) is { Sends: true } cancel
                && !await OutsideReferences.SaysBookedAsync(db, connection.Id, RestrictableRecordTypes.Arrest, state.Facts.RecordId, cancellationToken))
                return new InterfacePrepared(
                    cancel, cancelled.Version == state.Version ? ArrestCancelledMessage.Build(cancel, cancelled) : null, state.Version, state.Marks, state.Facts);

            var release = Decide(connector, messageType, settings.State, state.Facts, heldBackFields);
            if (release.Sends && !state.Meets(conditions))
                return null;
            // Changed between the two reads: what was read is not what was decided on (ChangedMeanwhile).
            var message = release.Sends && source is not null && source.Version == state.Version ? ArrestForBookingMessage.Build(release, source) : null;
            return new InterfacePrepared(release, message, state.Version, state.Marks, state.Facts);
        }
    }

    /// <summary>What a message is compared with, to tell whether it says something new: this connection's messages about this record, and nobody else's.</summary>
    public static string DigestContext(InterfaceSendState state) => $"interface-sent:{state.ConnectionId:N}:{state.RecordType}:{state.RecordId:N}";

    /// <summary>
    /// Whether what <paramref name="prepared"/> was decided on still stands, asked as late as it can be, just before the message is handed over: the
    /// connection and the rule are live, and the record is at the version, carries the marks and has the facts that the decision saw. A no is not a
    /// decision to hold it back: the record is looked at again.
    /// </summary>
    /// <remarks>
    /// The version too: the facts are read one query after another, so a save that came between two of them can have given the decision an older version
    /// with newer facts, and those facts are the same when they are read again.
    /// </remarks>
    public static async Task<bool> StillStandsAsync(
        IApplicationDbContext db, InterfaceConnection connection, InterfaceRule rule, InterfacePrepared prepared, CancellationToken cancellationToken)
    {
        using var system = SystemAccess.Begin();
        if (!await db.InterfaceConnections.AsNoTracking().AnyAsync(c => c.Id == connection.Id && c.Status == InterfaceConnectionStatus.Live, cancellationToken)
            || !await db.InterfaceRules.AsNoTracking().AnyAsync(r => r.Id == rule.Id && r.Status == InterfaceRuleStatus.Live, cancellationToken))
            return false;
        var settings = await AgencySettings.ReadAsync(db, connection.AgencyId, cancellationToken);
        return (await ArrestForBookingReader.StatesAsync(db, settings, connection.AgencyId, [prepared.Release.RecordId], cancellationToken)).SingleOrDefault() is { } now
            && now.Version == prepared.RecordVersion && now.Marks == prepared.Marks && now.Facts == prepared.Facts;
    }

    /// <summary>
    /// The decision on each of the agency's arrests among <paramref name="arrestIds"/>, and whether the message is for it at all, on
    /// the facts that <paramref name="told"/> leaves of each: what the person asking may be told. Builds nothing.
    /// </summary>
    internal static async Task<IReadOnlyList<(ArrestForBookingState Arrest, InterfaceRelease? Release)>> DecideAsync(
        IApplicationDbContext db, Guid agencyId, AgencySettings settings, IInterfaceConnector connector, InterfaceMessageType messageType,
        ArrestForBookingConditions conditions, IReadOnlyCollection<Guid> arrestIds, Func<InterfaceReleaseFacts, InterfaceReleaseFacts> told,
        CancellationToken cancellationToken)
    {
        RequireArrestForBooking(connector, messageType);
        using var system = SystemAccess.Begin();
        return (await ArrestForBookingReader.StatesAsync(db, settings, agencyId, arrestIds, cancellationToken))
            .Select(a => a with { Facts = told(a.Facts) })
            .Select(a => (a, a.Meets(conditions) ? Decide(connector, messageType, settings.State, a.Facts) : null))
            .ToList();
    }

    /// <summary>
    /// What each of <paramref name="rules"/> would make of one arrest, on the facts that <paramref name="told"/> leaves of it: for the arrest's own page
    /// (PR 14), so whether or not the message is for the arrest yet. Null when it is not the agency's. Builds nothing.
    /// </summary>
    internal static async Task<(ArrestForBookingState Arrest, IReadOnlyList<InterfaceRelease> Releases)?> DecideOnAsync(
        IApplicationDbContext db, Guid agencyId, AgencySettings settings, IReadOnlyList<(IInterfaceConnector Connector, InterfaceRule Rule)> rules, Guid arrestId,
        Func<InterfaceReleaseFacts, InterfaceReleaseFacts> told, CancellationToken cancellationToken)
    {
        var type = InterfaceMessageTypes.ArrestForBooking;
        foreach (var (connector, _) in rules)
            RequireArrestForBooking(connector, type);
        using var system = SystemAccess.Begin();
        if ((await ArrestForBookingReader.StatesAsync(db, settings, agencyId, [arrestId], cancellationToken)).SingleOrDefault() is not { } state)
            return null;
        state = state with { Facts = told(state.Facts) };
        return (state, rules.Select(r => Decide(r.Connector, type, settings.State, state.Facts, r.Rule.HeldBackFields)).ToList());
    }

    /// <summary>
    /// What no rule of the agency can have sent through the connector: every reason that holds a record back by itself, asked of the decision about an approved
    /// report on an adult with one thing changed at a time. For the rules' page (PR 14), so that what it says of the law is what the decision does.
    /// </summary>
    internal static IReadOnlyList<InterfaceWithheldReason> NeverSends(IInterfaceConnector connector, InterfaceMessageType messageType, StateProfile state)
    {
        var ordinary = new InterfaceReleaseFacts
        {
            RecordType = messageType.RecordKind!,
            RecordId = Guid.Empty,
            Deleted = false,
            AboutAChild = false,
            AgeKnown = true,
            BirthDateTellsAChild = false,
            NamesAnotherChild = false,
            RestrictedByAgency = false,
            Sealed = false,
            HeldForCourtOrder = false,
            OrderedAway = false,
            UnderNondisclosure = false,
            MarkedNondisclosed = false,
            NamesVictimWithPseudonym = false,
            NamesChildVictim = false,
            Approved = true,
        };
        InterfaceReleaseFacts[] asked =
        [
            ordinary with { HeldForCourtOrder = true },
            ordinary with { Sealed = true },
            // As a system that keeps children's records apart could tell one.
            ordinary with { AboutAChild = true, BirthDateTellsAChild = true },
            ordinary with { AgeKnown = false },
            ordinary with { RestrictedByAgency = true },
            ordinary with { UnderNondisclosure = true, MarkedNondisclosed = true },
            ordinary with { Approved = false },
            // Of a message that names nobody but the person it is about, there is nothing to say of anyone else.
            .. messageType.CarriesVictims
                ? new[] { ordinary with { NamesAnotherChild = true }, ordinary with { NamesVictimWithPseudonym = true }, ordinary with { NamesChildVictim = true } }
                : [],
        ];
        return asked.SelectMany(facts => Decide(connector, messageType, state, facts).Withheld).Distinct().Order().ToList();
    }

    private static InterfaceRelease Decide(
        IInterfaceConnector connector, InterfaceMessageType messageType, StateProfile state, InterfaceReleaseFacts facts,
        IReadOnlySet<string>? heldBackFields = null) =>
        InterfaceRelease.Decide(state.InterfaceReleaseTable, InterfaceDestination.Of(connector.Descriptor), connector.Descriptor.Maximum, messageType, facts,
            heldBackFields);

    /// <summary>
    /// The one message type that a rule sends about a record so far (<see cref="ArrestCancelledMessage"/> goes in its place); the next brings its own reader here.
    /// </summary>
    private static void RequireArrestForBooking(IInterfaceConnector connector, InterfaceMessageType messageType)
    {
        if (messageType != InterfaceMessageTypes.ArrestForBooking || !connector.Descriptor.MessageTypes.Contains(messageType))
            throw new ArgumentException($"{connector.Descriptor.Key} does not send {messageType.Key}.", nameof(messageType));
    }
}

/// <summary>
/// Writes the ledger of what left and what was held back (roadmap 1G.0 PR 12a, D33, D38), for the caller to save: a line for a record held
/// back, from the decision; and a line for a message about to be handed over, with its audit row (PR 12b).
/// </summary>
public static class InterfaceLedger
{
    /// <summary>
    /// How long a message that is not answered can be the same try going on: longer than the waits between as many tries as an agency may set. One that is
    /// handed over again after that had to wait for something else (a paused connection, a module or real traffic switched off, a server that was down).
    /// </summary>
    public static readonly TimeSpan SameTry = TimeSpan.FromDays(1);

    /// <summary>To whom, for the ledger: the other party the agreement names, or the connection's own name where none is needed.</summary>
    public static InterfaceLedgerDestination DestinationOf(InterfaceConnection connection, InterfaceConnectorDescriptor connector) =>
        new(string.IsNullOrWhiteSpace(connection.AgreementOtherParty) ? connection.Name : connection.AgreementOtherParty,
            connection.AgreementOtherPartyOri, connector.DestinationKind);

    /// <summary>
    /// Adds the entry for a record that was held back, for the caller to save. None when the connection's last entry about the record
    /// says the same: ten saves of a sealed arrest are one line, and a new line means that something changed. None for a
    /// connection that is not live: nothing was due.
    /// </summary>
    /// <remarks>
    /// It reads the last lines and then adds one, so the caller holds the record's send state (<see cref="InterfaceSendState.Claim"/>) and saves
    /// both together: two at once cannot write one line twice.
    /// </remarks>
    public static async Task<InterfaceLedgerEntry?> AddWithheldAsync(
        IApplicationDbContext db, InterfaceConnection connection, InterfaceConnectorDescriptor connector, InterfacePrepared prepared,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var release = prepared.Release;
        if (connection.Status != InterfaceConnectionStatus.Live || release.Sends)
            return null;
        var entry = InterfaceLedgerEntry.Withheld(connection, DestinationOf(connection, connector), release.MessageType.Key,
            release.MessageType.Version, release.RecordType, release.RecordId, prepared.RecordVersion, release.Table, release.Withheld, nowUtc,
            await SentBeforeAsync(db, connection, release, cancellationToken));
        var lines = Lines(db, connection, release);
        if (await SameAsLastAsync(lines))
            return null;

        // Whoever is not shown a line about an order must not find the same line twice where one came between: it would tell them (3.3, D21).
        // A line of a sealed record that something left of before is such a line too, once the seal is lifted (D23).
        const string held = nameof(InterfaceWithheldReason.HeldForCourtOrder), nondisclosure = nameof(InterfaceWithheldReason.UnderNondisclosure),
            byOrder = nameof(InterfaceWithheldReason.SealedByOrder);
        var withoutHeld = lines.Where(e => e.ReasonNames == null || (!e.ReasonNames.Contains(held) && !(e.SentBefore && e.ReasonNames.Contains(byOrder))));
        entry.Repeats(
            await SameAsLastAsync(withoutHeld),
            await SameAsLastAsync(withoutHeld.Where(e => e.ReasonNames == null || !e.ReasonNames.Contains(nondisclosure))));
        db.InterfaceLedgerEntries.Add(entry);
        return entry;

        async Task<bool> SameAsLastAsync(IQueryable<InterfaceLedgerEntry> among) =>
            await among.OrderByDescending(e => e.AtUtc).ThenByDescending(e => e.RecordVersion).ThenByDescending(e => e.Id)
                .FirstOrDefaultAsync(cancellationToken) is { } last && last.SaysTheSameAs(entry);
    }

    /// <summary>
    /// Whether the ledger tells of this hand-over already: a message that is handed over again, never answered, is the one its line tells of
    /// while it is the same try going on. Not once a look at the record ended in between (it was held back, or the tries ran out), the line is older than
    /// <see cref="SameTry"/>, the destination has changed, or the record carries another mark: what leaves then, leaves anew, and has a line, a date and
    /// audit rows of its own.
    /// </summary>
    /// <param name="lookEndedUtc">When the last look at the record ended; null when none has.</param>
    public static async Task<bool> TellsOfAsync(
        IApplicationDbContext db, InterfaceConnection connection, InterfaceConnectorDescriptor connector, InterfacePrepared prepared, Guid messageId,
        DateTime? lookEndedUtc, DateTime nowUtc, CancellationToken cancellationToken) =>
        await Lines(db, connection, prepared.Release).Where(e => e.MessageId == messageId)
            .OrderByDescending(e => e.AtUtc).ThenByDescending(e => e.Id).FirstOrDefaultAsync(cancellationToken) is { } last
        && (lookEndedUtc is not { } ended || last.AtUtc > ended) && last.AtUtc > nowUtc - SameTry
        && new InterfaceLedgerDestination(last.Party, last.PartyOri, last.DestinationKind) == DestinationOf(connection, connector)
        && !await db.RestrictedRecords.AsNoTracking().AnyAsync(r => r.RecordId == prepared.Release.RecordId && r.ChangedAtUtc > last.AtUtc, cancellationToken);

    /// <summary>
    /// Adds the line and the audit rows of a message that is about to be handed over (D33; CJIS CA-3 d): saved before it is, so nothing leaves
    /// that neither tells of. The other system's answer is written on the line later (<see cref="InterfaceLedgerEntry.Answered"/>).
    /// </summary>
    public static async Task<InterfaceLedgerEntry> AddHandedOverAsync(
        IApplicationDbContext db, IAuditIdentifierTokenizer tokenizer, InterfaceConnection connection, InterfaceConnectorDescriptor connector,
        InterfacePrepared prepared, Guid messageId, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var release = prepared.Release;
        var message = prepared.Message ?? throw new ArgumentException("Only a message that may go is handed over.", nameof(prepared));
        var destination = DestinationOf(connection, connector);
        var entry = InterfaceLedgerEntry.HandedOver(connection, destination, message.Type.Key, message.Type.Version, messageId, release.RecordType,
            release.RecordId, message.RecordVersion, release.Table, release.Changes, message.Fields, message.PeopleNameIds, nowUtc);
        db.InterfaceLedgerEntries.Add(entry);

        // A voided one's too: that it was cancelled is told of it (PR 13b).
        var number = await db.Arrests.IgnoreQueryFilters([QueryFilterNames.SoftDelete]).AsNoTracking().Where(a => a.Id == release.RecordId).Select(a => (long?)a.RecordNumber).FirstOrDefaultAsync(cancellationToken);
        var subject = new AuditSubject(release.RecordType, release.RecordId, number);
        // Both are typed: a number that somebody put in one is kept in the audit trail as everywhere (AuditMask.FreeText).
        var (name, party) = (AuditCriteria.ScrubFreeText(connection.Name, tokenizer), AuditCriteria.ScrubFreeText(destination.Party, tokenizer));
        var to = $"{party}{(destination.Ori is { } ori ? $" ({ori})" : "")}";
        var payload = JsonSerializer.Serialize(new
        {
            connectionId = connection.Id,
            connection = name,
            party,
            partyOri = destination.Ori,
            messageType = message.Type.Key,
            messageTypeVersion = message.Type.Version,
            messageId,
            releaseTable = release.Table,
            recordVersion = message.RecordVersion,
            fields = message.Fields,
        });
        db.AuditLogReadModels.Add(Row(SentAction, $"{message.Type.Name} was sent to {to} through the connection \"{name}\"."));

        if (prepared.Marks != RecordRestrictions.None)
            db.AuditLogReadModels.Add(Row(IRestrictedRecordAccessLog.Opened,
                $"A restricted {RestrictableRecordTypes.Noun(release.RecordType)} ({string.Join(", ", RestrictionCategories.Names(prepared.Marks))}) was sent to {to} "
                + $"through the connection \"{name}\"."));
        return entry;

        // No user: the connection sent it, by a rule the agency put live.
        AuditLogReadModel Row(string action, string words) => AuditLogReadModel.CreateAccess(new AuditAccessEntry
        {
            Category = AuditCategories.Of(AuditKind.Export),
            ActionType = action,
            EventType = action,
            Outcome = AuditOutcomes.Succeeded,
            Severity = "Information",
            OccurredOnUtc = nowUtc,
            JurisdictionId = connection.JurisdictionId,
            AgencyId = connection.AgencyId,
            Source = AuditSources.Interface,
            Subjects = [subject],
            Message = words,
            Payload = payload,
        }, userDisplayName: null);
    }

    /// <summary>The event type of the audit row of a message that was sent.</summary>
    public const string SentAction = "InterfaceMessageSent";

    /// <summary>Whether anything about the record was handed over on the connection before (D23).</summary>
    private static Task<bool> SentBeforeAsync(
        IApplicationDbContext db, InterfaceConnection connection, InterfaceRelease release, CancellationToken cancellationToken) =>
        Lines(db, connection, release).AnyAsync(e => e.Outcome != InterfaceLedgerOutcome.Withheld, cancellationToken);

    /// <summary>The connection's lines about the record and the message.</summary>
    private static IQueryable<InterfaceLedgerEntry> Lines(IApplicationDbContext db, InterfaceConnection connection, InterfaceRelease release) =>
        db.InterfaceLedgerEntries.AsNoTracking()
            .Where(e => e.ConnectionId == connection.Id && e.RecordType == release.RecordType && e.RecordId == release.RecordId
                        && e.MessageTypeKey == release.MessageType.Key);
}
