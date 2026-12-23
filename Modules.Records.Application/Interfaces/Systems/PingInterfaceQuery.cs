using MediatR;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.Systems;

/// <summary>
/// What an outside system learns by asking whether its key works (roadmap 1G.0 PR 3): enough for its engineers to find a fault
/// on their side, and nothing of the agency, its records or its messages.
/// </summary>
/// <param name="Mode">Whether the key is for test or for live traffic.</param>
/// <param name="Receiving">Whether the connection takes messages now; false while the agency has paused it.</param>
/// <param name="MessageTypes">The message types the connection takes, with their versions.</param>
/// <param name="ServerTimeUtc">The time here, to compare a clock with.</param>
/// <param name="KeyStopsUtc">When the key stops working at the latest, if the agency does not stop it sooner.</param>
public sealed record InterfacePingDto(
    InterfaceKeyMode Mode, bool Receiving, IReadOnlyList<InterfacePingMessageTypeDto> MessageTypes, DateTime ServerTimeUtc, DateTime KeyStopsUtc);

/// <summary>A message type the connection takes.</summary>
public sealed record InterfacePingMessageTypeDto(string Key, int Version);

/// <summary>
/// "Does my key work?" (D25). Changes nothing. Its own audit row is a reference read's; that the key was used, and from where,
/// is recorded as the call is let in.
/// </summary>
[InterfaceCallerRequest("A system asks whether its key works and whether its connection takes messages now.")]
[Audited(AuditKind.Reference)]
public sealed record PingInterfaceQuery : IRequest<InterfacePingDto>;

public sealed class PingInterfaceHandler(IApplicationDbContext db, IInterfaceCaller caller, IInterfaceConnectorRegistry registry, TimeProvider clock)
    : IRequestHandler<PingInterfaceQuery, InterfacePingDto>
{
    public async Task<InterfacePingDto> Handle(PingInterfaceQuery request, CancellationToken cancellationToken)
    {
        var call = caller.Call ?? throw new UnauthorizedAccessException("Only a system calling with its key may ask this.");
        // Through the agency's own filter, whose agency is the key's: another agency's connection is never found.
        var connection = await db.InterfaceConnections.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == call.ConnectionId && c.AgencyId == call.AgencyId, cancellationToken)
            ?? throw new InvalidOperationException("Connection not found.");
        var types = registry.Find(connection.ConnectorKey)?.Descriptor.MessageTypes ?? [];
        return new InterfacePingDto(
            call.Mode,
            connection.Status is InterfaceConnectionStatus.Test or InterfaceConnectionStatus.Live,
            types.Where(t => t.Direction == InterfaceDirection.Inbound).Select(t => new InterfacePingMessageTypeDto(t.Key, t.Version)).ToList(),
            clock.GetUtcNow().UtcDateTime,
            call.KeyStopsUtc);
    }
}
