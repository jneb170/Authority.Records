using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Sending;

/// <summary>A connection's signing secret in memory (roadmap 1G.0 PR 13, D30), for the moment it signs with it. It prints nothing of itself.</summary>
public sealed class InterfaceSecretText(byte[] value)
{
    /// <summary>What the message is signed with: the secret's characters as bytes.</summary>
    public ReadOnlySpan<byte> Bytes => value;

    public override string ToString() => "(a signing secret)";
}

/// <summary>What a connection that sends has of what it needs (PR 13).</summary>
/// <param name="Address">Where it may call; null for a simulator, which is inside this server, and where none is approved.</param>
/// <param name="Stored">The stored secret's row; null where there is none.</param>
/// <param name="Secret">The secret, opened; null where there is none, it is over, or it cannot be opened.</param>
/// <param name="Needs">What is missing, in plain words that finish "Nothing can be sent yet:"; empty when it can send.</param>
public sealed record InterfaceSendingSetUp(
    InterfaceApprovedAddress? Address, InterfaceSigningSecret? Stored, InterfaceSecretText? Secret, IReadOnlyList<string> Needs)
{
    public InterfaceSendContext Context(InterfaceConnection connection, TimeSpan timeout) => Context(connection.Id, connection.AgencyId, timeout);

    public InterfaceSendContext Context(Guid connectionId, Guid agencyId, TimeSpan timeout) =>
        new(connectionId, agencyId, timeout) { Address = Address, Secret = Secret };
}

/// <summary>
/// Whether a connection has what sending on it takes, for whoever asks: the delivery worker before it looks at a record (so that no line of the ledger tells of a
/// message that could not leave), "check the connection", going live, the alert and the screens.
/// </summary>
public static class InterfaceSending
{
    public const string ConnectorNotAvailable = "its connector is not available to the agency";
    public const string TrafficNeeded = "this server must allow real traffic";
    public const string AddressNeeded = "the platform operator must approve the address to call";
    public const string SecretNeeded = "its signing secret must be stored";
    public const string SecretIsOver = "its signing secret has expired, and a new one must be stored";
    public const string SecretNotReadable = "its signing secret cannot be opened on this server, and must be stored again";

    public const string DeviceNameNeeded = "the name the state gave this system must be recorded";

    /// <summary>What a connection that asks the state's switch still needs besides (roadmap 1G.1, D8): a real switch knows this system by its device name.</summary>
    public static IReadOnlyList<string> AskingNeeds(InterfaceConnectorDescriptor connector, string? deviceName) =>
        connector is { Direction: InterfaceDirection.Asks, ReachesRealSystem: true } && deviceName is null ? [DeviceNameNeeded] : [];

    /// <summary>
    /// Whether the connection may be sent or asked anything now (1G.0 D5, D6, D34; 1G.1 D33): its agency active, the engine's module and <paramref name="alsoModules"/> on, its connector
    /// in this release and offered in the agency's state, no real system while the host's switch is off, and the address and the secret its connector needs. What the connector is told of
    /// the connection when it may; null when it may not. One rule for the delivery worker, which asks it before it looks at a record, and for a lookup, which never goes through the
    /// worker. It does not look at the connection's status: each caller reads the row itself.
    /// </summary>
    /// <param name="secrets">The secrets to look in: past the query filters for a worker, which has no agency of its own.</param>
    /// <param name="fits">Whether the connector is of the kind the caller hands things to.</param>
    public static async Task<InterfaceSendContext?> MaySendAsync(
        IApplicationDbContext db, IQueryable<InterfaceSigningSecret> secrets, IAgencyDirectory agencies, IAgencyModules modules, IInterfaceConnectorRegistry registry,
        IFieldProtector protector, InterfaceHostOptions host, Guid connectionId, Guid agencyId, string connectorKey, Func<IInterfaceConnector, bool> fits,
        IEnumerable<string> alsoModules, TimeSpan timeout, DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (await agencies.FindAsync(agencyId, cancellationToken) is not { IsActive: true }
            || !alsoModules.Prepend(ModuleCatalog.Interfaces).All(m => modules.IsEnabled(agencyId, m)))
            return null;
        var settings = await AgencySettings.ReadAsync(db, agencyId, cancellationToken);
        var connector = registry.Find(connectorKey) is { } found && fits(found) && found.Descriptor.OfferedIn(settings.State) ? found : null;
        var setUp = await ToSendAsync(secrets, protector, host, connector, connectionId, agencyId, nowUtc, cancellationToken);
        return setUp.Needs.Count == 0 ? setUp.Context(connectionId, agencyId, timeout) : null;
    }

    /// <summary>
    /// Whether anything goes on a connection, whatever waits: what the delivery worker asks before it looks at a record, and the monitor and the alert before they call
    /// a record late. One rule for the three: a count of what a stopped connection holds up would, when it starts again, fall by the records that were looked at and held back.
    /// </summary>
    /// <param name="connector">The connection's, where the agency may use it; null where it may not.</param>
    /// <inheritdoc cref="ReadAsync" path="/param"/>
    public static async Task<InterfaceSendingSetUp> ToSendAsync(
        IQueryable<InterfaceSigningSecret> secrets, IFieldProtector protector, InterfaceHostOptions host, IInterfaceConnector? connector, Guid connectionId, Guid agencyId,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        if (connector is not (IInterfaceSender or IInterfaceAsker))
            return new InterfaceSendingSetUp(null, null, null, [ConnectorNotAvailable]);
        if (connector.Descriptor.ReachesRealSystem && !host.LiveTraffic)
            return new InterfaceSendingSetUp(null, null, null, [TrafficNeeded]);
        return await ReadAsync(secrets, protector, host, connector.Descriptor, connectionId, agencyId, nowUtc, cancellationToken);
    }

    /// <param name="secrets">The secrets to look in: past the query filters for a worker, which has no agency of its own.</param>
    public static async Task<InterfaceSendingSetUp> ReadAsync(
        IQueryable<InterfaceSigningSecret> secrets, IFieldProtector protector, InterfaceHostOptions host, InterfaceConnectorDescriptor connector, Guid connectionId, Guid agencyId,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        var needs = new List<string>();
        InterfaceApprovedAddress? address = null;
        if (connector.Transport == InterfaceTransport.HttpsOut)
        {
            (address, var problem) = InterfaceApprovedAddress.Find(host, connectionId);
            if (address is null)
                needs.Add(problem is null ? AddressNeeded : $"the platform operator must correct the address to call ({problem})");
        }
        if (!connector.SignsRequests)
            return new InterfaceSendingSetUp(address, null, null, needs);

        var stored = await secrets.AsNoTracking().SingleOrDefaultAsync(s => s.ConnectionId == connectionId && s.AgencyId == agencyId, cancellationToken);
        InterfaceSecretText? secret = null;
        if (stored is null)
            needs.Add(SecretNeeded);
        else if (!stored.WorksAt(nowUtc))
            needs.Add(SecretIsOver);
        else
        {
            try
            {
                secret = new InterfaceSecretText(await protector.RevealAsync(stored.Protected, InterfaceSigningSecret.ProtectionContext(connectionId), cancellationToken));
            }
            catch (FieldProtectionException)
            {
                needs.Add(SecretNotReadable);
            }
        }
        return new InterfaceSendingSetUp(address, stored, secret, needs);
    }

    /// <summary>The secret as it is stored: encrypted, and bound to its connection.</summary>
    public static Task<byte[]> ProtectAsync(IFieldProtector protector, Guid connectionId, string secret, CancellationToken cancellationToken) =>
        protector.ProtectAsync(Encoding.ASCII.GetBytes(secret), InterfaceSigningSecret.ProtectionContext(connectionId), cancellationToken);
}
