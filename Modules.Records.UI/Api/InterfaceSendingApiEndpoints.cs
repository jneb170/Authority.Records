using MediatR;
using Modules.Records.Application.Interfaces.Sending;

namespace Modules.Records.UI.Api;

/// <summary>
/// How a connection calls its other system (roadmap 1G.0 PR 13), under a connection's address: the approved address, the signing secret, which goes in and is never answered, and "check the
/// connection".
/// </summary>
public static class InterfaceSendingApiEndpoints
{
    public static void MapInterfaceSendingApi(this RouteGroupBuilder connections)
    {
        connections.MapGet("/{id:guid}/sending", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceSendingQuery(id), ct))
            .Produces<InterfaceSendingDto>()
            .WithSummary("How a connection calls the other system")
            .WithDescription("Needs interface.read. address is the one the platform operator approved for the connection in the server's own configuration; null where there is none, "
                + "and for a simulator, which is inside the server (callsOut false). Never the signing secret: whether one is stored, by whom, and when it is over. needs says what is "
                + "missing before anything can be sent; checkRefusal why the connection cannot be checked now.");

        connections.MapPut("/{id:guid}/sending/secret", (Guid id, StoreInterfaceSigningSecretRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new StoreInterfaceSigningSecretCommand(id, body.Secret ?? string.Empty), ct))
            .Produces<InterfaceSendingDto>()
            .WithSummary("Store the secret a connection signs with")
            .WithDescription("Needs interface.keys. The other party gives the secret: 32 to 256 letters, digits and signs, with no space. It takes the place of the one before it at once, "
                + "lasts the agency's days before a key must be replaced, and is in no answer. Refused (422) for a connection that signs nothing (interface.secret.connector), one to a "
                + "real system while this server allows no real traffic (interface.live-traffic-off), and a secret that could be guessed (interface.secret.length, .characters, .weak).");

        connections.MapPost("/{id:guid}/check", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new CheckInterfaceConnectionCommand(id), ct))
            .Produces<InterfaceCheckDto>()
            .WithSummary("Ask the other system whether it answers")
            .WithDescription("Needs interface.configure. Sends a signed message that names no record and waits up to ten seconds. answered true: it is there and takes our signature, and "
                + "records that waited for it go now. Otherwise cause and reason say what was wrong; that starts no alert. Refused (422, interface.check) where checkRefusal says so.");
    }
}

/// <summary>The secret the other party gave.</summary>
public sealed record StoreInterfaceSigningSecretRequest(string? Secret)
{
    /// <summary>Never the secret: a record's own text would print it.</summary>
    public override string ToString() => "a signing secret";
}
