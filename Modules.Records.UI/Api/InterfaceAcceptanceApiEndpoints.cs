using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// What a connection accepts without a person, by kind of incoming data, over HTTP (roadmap 1G.0 PR 22, automatic acceptance): reading it
/// takes <c>interface.read</c>, every change <c>interface.activate</c>. Each change names the rule's own revision as read
/// (<c>expectedRevision</c>, 0 for a kind with no rule yet) and answers the whole of it as it now stands.
/// </summary>
public static class InterfaceAcceptanceApiEndpoints
{
    public static void MapInterfaceAcceptanceApi(this RouteGroupBuilder connections)
    {
        var acceptance = connections.MapGroup("/{id:guid}/acceptance");

        acceptance.MapGet("/", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceAcceptanceQuery(id), ct))
            .Produces<InterfaceAcceptanceDto>()
            .WithSummary("What a connection accepts without a person, by kind of incoming data")
            .WithDescription("Needs interface.read. kinds lists the kinds the connection's connector offers, each with the connection's rule: "
                + "position Off (a person decides; also a kind nobody set, at revision 0) or On (what is clean is accepted, the rest waits in the "
                + "review queue), its options with their bounds, and a proposal that waits for a second person, if any. stopped says that "
                + "nothing is accepted whatever the rules say. carriedOverFrom marks a rule the upgrade carried over from the earlier checkbox "
                + "or agency setting.");

        acceptance.MapPut("/{kind}", async (Guid id, string kind, SetAcceptanceRequest body, ISender sender, CancellationToken ct) =>
            {
                // A position left out is refused as one that does not exist, never taken for the first.
                var outcome = await sender.Send(
                    new SetInterfaceAcceptanceCommand(id, kind, body.Position ?? (InterfaceAcceptancePosition)(-1), body.Options, body.ExpectedRevision), ct);
                return new InterfaceAcceptanceSetDto(outcome, await sender.Send(new GetInterfaceAcceptanceQuery(id), ct));
            })
            .Produces<InterfaceAcceptanceSetDto>()
            .WithSummary("Set a connection's rule for one kind of incoming data")
            .WithDescription("Needs interface.activate. position is Off, Trial or On; options left out stay as they are. On trial the engine decides as with On, keeps "
                + "its decision and changes nothing. outcome is Set when the rule "
                + "stands as asked, and Proposed when it would accept more (to On, a larger option) and the agency requires a second "
                + "person: it then waits for someone else to confirm it, for 7 days. Off and a stricter option always take effect at once "
                + "and clear a proposal; Off with a larger option turns the kind off at once and proposes the option. What already waits in the review queue stays for a person. Refused (422) for a kind this version "
                + "does not have (interface.acceptance.kind), On for a connection whose messages bring nothing of that kind "
                + "(interface.connection.nothing-to-accept), an option out of its bounds (interface.acceptance.options) "
                + "and a retired connection (interface.connection.retired); 409 concurrency when the "
                + "rule changed since expectedRevision.");

        acceptance.MapPost("/{kind}/confirm", async (Guid id, string kind, AcceptanceRevisionRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ConfirmInterfaceAcceptanceCommand(id, kind, body.ExpectedRevision), ct);
                return await sender.Send(new GetInterfaceAcceptanceQuery(id), ct);
            })
            .Produces<InterfaceAcceptanceDto>()
            .WithSummary("Confirm, as the second person, what was proposed for a kind")
            .WithDescription("Needs interface.activate. Refused (422) to the person who proposed it (interface.second-person), when nothing "
                + "waits or the proposal is older than 7 days (interface.acceptance.no-proposal), and when another matching went live for "
                + "the kind's messages since it was proposed (interface.acceptance.proposal-stale): take it back and propose it again.");

        acceptance.MapDelete("/{kind}/proposal", async (Guid id, string kind, int expectedRevision, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new TakeBackInterfaceAcceptanceProposalCommand(id, kind, expectedRevision), ct);
                return await sender.Send(new GetInterfaceAcceptanceQuery(id), ct);
            })
            .Produces<InterfaceAcceptanceDto>()
            .WithSummary("Take back what was proposed for a kind")
            .WithDescription("Needs interface.activate. The proposer or anyone else who may set the rules; the rule stands as it was. "
                + "expectedRevision is a query parameter. Refused (422) when nothing waits (interface.acceptance.no-proposal).");

        acceptance.MapPost("/carried-over-note/put-away", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new PutAwayInterfaceAcceptanceNoteCommand(id), ct);
                return await sender.Send(new GetInterfaceAcceptanceQuery(id), ct);
            })
            .Produces<InterfaceAcceptanceDto>()
            .WithSummary("Put away the note on rules the upgrade carried over")
            .WithDescription("Needs interface.activate. Clears carriedOverFrom on the connection's rules; the rules themselves stand as they are.");
    }

    /// <summary>The rules' enumerations as strings, for HTTP only.</summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<InterfaceAcceptancePosition>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceAcceptanceChange>());
    }
}

/// <summary>The body of <c>PUT /interfaces/connections/{id}/acceptance/{kind}</c>.</summary>
/// <param name="Options">The kind's options by key; one left out, or all of them, stays as it is.</param>
/// <param name="ExpectedRevision">The rule's revision, as read; 0 for a kind with no rule yet.</param>
public sealed record SetAcceptanceRequest(
    InterfaceAcceptancePosition? Position, IReadOnlyDictionary<string, int>? Options, [property: JsonRequired] int ExpectedRevision);

/// <summary>The body of a change that names only the rule's revision, as read.</summary>
public sealed record AcceptanceRevisionRequest([property: JsonRequired] int ExpectedRevision);

/// <summary>The answer to setting a rule: whether it stands or waits for a second person, and the connection's rules as they now are.</summary>
public sealed record InterfaceAcceptanceSetDto(InterfaceAcceptanceChange Outcome, InterfaceAcceptanceDto Acceptance);
