using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Settings;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Systems;

/// <summary>
/// The connection a system's key stands for, as each of its requests finds it (roadmap 1G.0, D25): by the call's own
/// connection and agency, never by anything the system sent. The agency's filter alone would show the agency's other connections.
/// </summary>
/// <param name="KeyStillWorks">
/// Whether the key works now, with the connection as it is now. It was checked as the call came in, and a message can take half a
/// minute to arrive: a key revoked in between lets nothing in, and a test key's message is never stored as a live one.
/// </param>
/// <param name="Takes">The message types it takes: none where its connector is not offered in the agency's state (D6).</param>
internal sealed record InterfaceCallerConnection(
    InterfaceCall Call, InterfaceConnection Connection, bool KeyStillWorks, IReadOnlyList<InterfaceMessageType> Takes)
{
    public static async Task<InterfaceCallerConnection> FindAsync(
        IInterfaceCaller caller, IApplicationDbContext db, IInterfaceConnectorRegistry registry, DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var call = caller.Call ?? throw new UnauthorizedAccessException("Only a system calling with its key may ask this.");
        var connection = await db.InterfaceConnections.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == call.ConnectionId && c.AgencyId == call.AgencyId, cancellationToken)
            ?? throw new InvalidOperationException("Connection not found.");
        var key = await db.InterfaceKeys.AsNoTracking()
            .FirstOrDefaultAsync(k => k.Id == call.KeyId && k.ConnectionId == call.ConnectionId, cancellationToken);
        var works = key is not null && InterfaceKey.Works(key.StateAt(nowUtc, connection.Status));
        var state = (await AgencySettings.ReadAsync(db, call.AgencyId, cancellationToken)).State;
        var types = InterfaceConnectionRules.Available(registry, connection.ConnectorKey, state)?.Descriptor.MessageTypes ?? [];
        return new InterfaceCallerConnection(call, connection, works, types.Where(t => t.Direction == InterfaceDirection.Inbound).ToList());
    }
}
