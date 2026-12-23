using MediatR;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// A connection's keys over HTTP, for the people who manage them (roadmap 1G.0 PR 3, D28, D29): reading them takes
/// <c>interface.read</c>, making, replacing and revoking one <c>interface.keys</c>. Only the answer that made a key carries
/// it, in <c>secret</c>; the system's own routes are <see cref="Systems.SystemsApi"/>.
/// </summary>
public static class InterfaceKeyApiEndpoints
{
    public static void MapInterfaceKeyApi(this RouteGroupBuilder connections)
    {
        var keys = connections.MapGroup("/{id:guid}/keys");

        keys.MapGet("/", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceKeysQuery(id), ct))
            .Produces<InterfaceKeysDto>()
            .WithSummary("A connection's keys, newest first")
            .WithDescription("Needs interface.read. Never a key itself: its identifier, last four characters, what it is good for now and "
                + "its dates. takesKeys is false for a connection whose system does not call in; canMake lists the modes a key can be "
                + "made for now.");

        keys.MapPost("/", async (Guid id, MakeInterfaceKeyRequest body, ISender sender, CancellationToken ct) =>
                TypedResults.Created($"/api/v1/interfaces/connections/{id}/keys",
                    // A mode left out is refused as one that does not exist, never taken for the first.
                    await sender.Send(new MakeInterfaceKeyCommand(id, body.Mode ?? (InterfaceKeyMode)(-1), body.Networks), ct)))
            .Produces<InterfaceKeyMadeDto>(StatusCodes.Status201Created)
            .WithSummary("Make a connection's key")
            .WithDescription("Needs interface.keys. mode is Test (works only while the connection is in test) or Live (works once it is live; it "
                + "can be made from the start of testing). networks are the CIDR ranges or single addresses it may call from, at most 20; "
                + "left out, any. secret is the whole key and is in this answer only. Refused (422) when the connection already has a key "
                + "of that mode (interface.key.exists), for a mode that does not fit its status (interface.key.mode), for one whose "
                + "system does not call in (interface.key.connector) or reaches a real system while this server allows no real traffic "
                + "(interface.live-traffic-off), and for a network that is not one (interface.key.networks).");

        keys.MapPost("/{keyId:guid}/replace", (Guid id, Guid keyId, ReplaceInterfaceKeyRequest body, ISender sender, CancellationToken ct) =>
                sender.Send(new ReplaceInterfaceKeyCommand(id, keyId, body.Networks), ct))
            .Produces<InterfaceKeyMadeDto>()
            .WithSummary("Make a new key in the place of a connection's current one")
            .WithDescription("Needs interface.keys. The old key works on for the agency's grace period, so the other system can change it; an "
                + "earlier one still in its own grace period stops now. An old key that never let a call in stops now instead, and the "
                + "earlier one keeps its time. networks left out keeps the old key's; an empty list drops them. "
                + "secret is the whole new key and is in this answer only. Refused (422) for a key that is not the current one "
                + "(interface.key.stopped).");

        keys.MapPost("/{keyId:guid}/revoke", (Guid id, Guid keyId, ISender sender, CancellationToken ct) =>
                sender.Send(new RevokeInterfaceKeyCommand(id, keyId), ct))
            .Produces<InterfaceKeyDto>()
            .WithSummary("Stop a key at once")
            .WithDescription("Needs interface.keys. Refused (422) for one that has already stopped (interface.key.stopped). Answers the "
                + "key as it now stands.");
    }
}

/// <summary>A key to make: its mode, and where it may call from.</summary>
public sealed record MakeInterfaceKeyRequest(InterfaceKeyMode? Mode, IReadOnlyList<string>? Networks);

/// <summary>What changes with a new key: where it may call from, when it is not where the old one may.</summary>
public sealed record ReplaceInterfaceKeyRequest(IReadOnlyList<string>? Networks);
