using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Lookups;

/// <summary>The agency's connection to the state's switch, fit to be asked now.</summary>
/// <param name="Context">What the connector is told of the connection: where to call and what to sign with.</param>
public sealed record LiveSwitch(Guid ConnectionId, string ConnectorKey, string? DeviceName, IInterfaceAsker Asker, InterfaceSendContext Context)
{
    /// <summary>Whether <paramref name="other"/> is the same connection under the same name: what the log says the ask went by.</summary>
    public bool SameAs(LiveSwitch other) => ConnectionId == other.ConnectionId && ConnectorKey == other.ConnectorKey && DeviceName == other.DeviceName;
}

/// <summary>
/// Whether the agency can ask the state's switch now (roadmap 1G.1, D33): it has one live connection of that kind, and what the delivery worker asks before it sends allows it
/// (<see cref="InterfaceSending.MaySendAsync"/>: one rule, not a copy), with the lookups module on and a device name where a real switch needs one. Asked at the ask, and again
/// after the lookup is logged. The connection's health does not stop anyone trying (D27).
/// </summary>
public sealed class LookupConnections(
    IApplicationDbContextFactory contexts, IAgencyDirectory agencies, IAgencyModules modules, IInterfaceConnectorRegistry registry, IFieldProtector protector,
    IOptionsMonitor<InterfaceHostOptions> host, TimeProvider clock)
{
    public async Task<LiveSwitch?> FindAsync(Guid agencyId, CancellationToken cancellationToken)
    {
        // A context of its own for each look, and no tracking: the second look is there to see what changed since the first, and requests sent at once in one scope share this service.
        await using var lease = contexts.Create();
        var db = lease.Context;
        if (await db.InterfaceConnections.AsNoTracking()
                .Where(c => c.AgencyId == agencyId && c.SystemKind == InterfaceSystemKind.StateSwitch && c.Status == InterfaceConnectionStatus.Live)
                .Select(c => new { c.Id, c.ConnectorKey, c.DeviceName })
                .SingleOrDefaultAsync(cancellationToken) is not { } connection)
            return null;
        if (registry.Find(connection.ConnectorKey) is not IInterfaceAsker asker || InterfaceSending.AskingNeeds(asker.Descriptor, connection.DeviceName).Count > 0)
            return null;
        var context = await InterfaceSending.MaySendAsync(
            db, db.InterfaceSigningSecrets, agencies, modules, registry, protector, host.CurrentValue, connection.Id, agencyId, connection.ConnectorKey,
            c => c is IInterfaceAsker, [ModuleCatalog.Lookups], LookupClocks.Taken, clock.GetUtcNow().UtcDateTime, cancellationToken);
        return context is null ? null : new LiveSwitch(connection.Id, connection.ConnectorKey, connection.DeviceName, asker, context);
    }
}
