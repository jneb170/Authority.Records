using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Release;

/// <summary>What became of one record a connection was due to be sent, before anything is sent.</summary>
/// <param name="Release">The decision, with every reason when it withholds.</param>
/// <param name="Message">The message, when it may go; otherwise null.</param>
/// <param name="RecordVersion">The record's version the decision was made on.</param>
public sealed record InterfacePrepared(InterfaceRelease Release, InterfaceOutboundMessage? Message, long RecordVersion);

/// <summary>
/// The one way from a record to an outbound message (roadmap 1G.0 PR 12a, D18): read the record, ask the release decision, build.
/// Nothing else may call a message type's builder (<c>InterfaceReleaseGuardTests</c>), and nothing here sends or stores a message:
/// that is the delivery worker's (PR 12b), which asks again just before each send.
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
    public static async Task<InterfacePrepared?> PrepareAsync(
        IApplicationDbContext db, ICaseAssigneeDirectory agencies, InterfaceConnection connection, IInterfaceConnector connector,
        InterfaceMessageType messageType, ArrestForBookingConditions conditions, Guid recordId, CancellationToken cancellationToken)
    {
        RequireArrestForBooking(connector, messageType);
        using var system = SystemAccess.Begin();
        var settings = await AgencySettings.ReadAsync(db, connection.AgencyId, cancellationToken);

        // The content first and the facts after it, so what is sent is never newer than what was decided on: a mark or an order that
        // came between the two is seen, and holds it back.
        var source = await ArrestForBookingReader.ReadAsync(db, agencies, settings, connection.AgencyId, recordId, cancellationToken);
        var state = (await ArrestForBookingReader.StatesAsync(db, settings, connection.AgencyId, [recordId], cancellationToken)).SingleOrDefault();
        if (state is null || !state.Meets(conditions))
            return null;

        var release = Decide(connector, messageType, settings.State, state.Facts);
        if (!release.Sends)
            return new InterfacePrepared(release, null, state.Version);
        // Gone between the two reads, or changed under them: the next look has it whole.
        if (source is null || source.Version != state.Version)
            return null;
        return new InterfacePrepared(release, ArrestForBookingMessage.Build(release, source), state.Version);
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

    private static InterfaceRelease Decide(
        IInterfaceConnector connector, InterfaceMessageType messageType, StateProfile state, InterfaceReleaseFacts facts) =>
        InterfaceRelease.Decide(state.InterfaceReleaseTable, InterfaceDestination.Of(connector.Descriptor), connector.Descriptor.Maximum, messageType, facts);

    /// <summary>The one outbound message type about a record so far; the next brings its own reader here.</summary>
    private static void RequireArrestForBooking(IInterfaceConnector connector, InterfaceMessageType messageType)
    {
        if (messageType != InterfaceMessageTypes.ArrestForBooking || !connector.Descriptor.MessageTypes.Contains(messageType))
            throw new ArgumentException($"{connector.Descriptor.Key} does not send {messageType.Key}.", nameof(messageType));
    }
}

/// <summary>
/// Writes the ledger of what left and what was held back (roadmap 1G.0 PR 12a, D33, D38). The withheld side is written here from the
/// decision; the sent side comes with the delivery worker (PR 12b), in the save that records the other system's answer.
/// </summary>
public static class InterfaceLedger
{
    /// <summary>To whom, for the ledger: the other party the agreement names, or the connection's own name where none is needed.</summary>
    public static InterfaceLedgerDestination DestinationOf(InterfaceConnection connection, InterfaceConnectorDescriptor connector) =>
        new(string.IsNullOrWhiteSpace(connection.AgreementOtherParty) ? connection.Name : connection.AgreementOtherParty,
            connection.AgreementOtherPartyOri, connector.DestinationKind);

    /// <summary>
    /// Adds the entry for a record that was held back, for the caller to save. None when the connection's last entry about the record
    /// says the same: ten saves of a sealed arrest are one line, and a new line means that something changed. None for a
    /// connection that is not live: nothing was due.
    /// </summary>
    public static async Task<InterfaceLedgerEntry?> AddWithheldAsync(
        IApplicationDbContext db, InterfaceConnection connection, InterfaceConnectorDescriptor connector, InterfacePrepared prepared,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var release = prepared.Release;
        if (connection.Status != InterfaceConnectionStatus.Live || release.Sends)
            return null;
        var entry = InterfaceLedgerEntry.Withheld(connection, DestinationOf(connection, connector), release.MessageType.Key,
            release.MessageType.Version, release.RecordType, release.RecordId, prepared.RecordVersion, release.Table, release.Withheld, nowUtc);
        var last = await db.InterfaceLedgerEntries.AsNoTracking()
            .Where(e => e.ConnectionId == connection.Id && e.RecordType == entry.RecordType && e.RecordId == entry.RecordId
                        && e.MessageTypeKey == entry.MessageTypeKey)
            .OrderByDescending(e => e.AtUtc).ThenByDescending(e => e.RecordVersion).ThenByDescending(e => e.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (last?.SaysTheSameAs(entry) == true)
            return null;
        db.InterfaceLedgerEntries.Add(entry);
        return entry;
    }
}
