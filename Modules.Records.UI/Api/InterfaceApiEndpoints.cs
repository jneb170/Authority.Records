using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// The interface engine's connections over HTTP (roadmap 1G.0 PR 1, D1 to D6, D35; <c>Documents/specs/1G.0-interface-engine.md</c>,
/// "HTTP API"): the connectors the agency may set up, its connections, one connection, its history, and the acts that make
/// and change one. For signed-in people only: the systems' own routes (<c>/api/v1/systems</c>, with a key) are a group of
/// their own (<see cref="Systems.SystemsApi"/>). Each endpoint sends MediatR requests and decides nothing: reading takes <c>interface.read</c>,
/// making and changing <c>interface.configure</c>, turning on, pausing, retiring and accepting automatically <c>interface.activate</c>, and another
/// agency's connection is a 404.
/// </summary>
/// <remarks>
/// <para>The engine's enumerations are strings (<see cref="AddJsonConverters"/>): they reach the API first here.</para>
/// <para>Every change answers the connection as it now stands, with its new <c>version</c>; a change sent with an older
/// version is a 409 <c>concurrency</c>. The request bodies live here, not in <c>ApiContracts.cs</c>.</para>
/// </remarks>
public static class InterfaceApiEndpoints
{
    public static RouteGroupBuilder MapInterfaceApi(this RouteGroupBuilder api)
    {
        var interfaces = api.MapGroup("/interfaces").WithTags("Interfaces");

        interfaces.MapGet("/connectors", (ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceConnectorsQuery(), ct))
            .Produces<IReadOnlyList<InterfaceConnectorDto>>()
            .WithSummary("The connectors the agency may set up")
            .WithDescription("Needs interface.read. Every connector in this release but another state's. canGoLive is false for one that "
                + "reaches a real outside system while this server allows no real traffic: a connection to it stays in test.");

        interfaces.MapGet("/activity", (ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceActivityQuery(), ct))
            .Produces<IReadOnlyList<InterfaceConnectionActivityDto>>()
            .WithSummary("The traffic of each connection, in counts")
            .WithDescription("Needs interface.read. Every connection of the agency, retired ones included: when its last message came, how "
                + "many came today on the agency's clock, how many wait to be processed, are held for a person or failed, and how many of "
                + "its codes have no answer. Of test messages while the connection is in set-up or test (testMode), otherwise of live ones, "
                + "over the days the agency keeps a message's content, or the 7 days a test message is kept (days). Counts only: no message is named.");

        // The agency's second-person requirement, and its end, which takes a second person too (PR 23).
        interfaces.MapGet("/second-person", (ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceSecondPersonQuery(), ct))
            .Produces<InterfaceSecondPersonDto>()
            .WithSummary("Whether a second person must put interface changes live, and a proposal to end that")
            .WithDescription("Needs interface.read. It is switched on as the setting InterfaceSecondPersonActivates. Switching it off is proposed and confirmed "
                + "here: the setting's own routes, a reset and an imported configuration refuse it (configuration.second-person).");
        interfaces.MapPost("/second-person/end", async (ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ProposeInterfaceSecondPersonEndCommand(), ct);
                return await sender.Send(new GetInterfaceSecondPersonQuery(), ct);
            })
            .Produces<InterfaceSecondPersonDto>()
            .WithSummary("Propose that one person may put interface changes live again")
            .WithDescription("Needs admin.config and interface.activate. The requirement stands until someone else confirms, for 7 days at most. Refused (422) when "
                + "nothing is required (configuration.no-proposal).");
        interfaces.MapPost("/second-person/end/confirm", async (ConfirmSecondPersonEndRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ConfirmInterfaceSecondPersonEndCommand(body.ProposedAtUtc), ct);
                return await sender.Send(new GetInterfaceSecondPersonQuery(), ct);
            })
            .Produces<InterfaceSecondPersonDto>()
            .WithSummary("Confirm, as the second person, that one person may do it again")
            .WithDescription("Needs interface.activate. proposedAtUtc is the proposal's, as read: another since is a 409 (concurrency). Refused (422) to who proposed "
                + "it (configuration.second-person), and when nothing waits or the proposal is older than 7 days (configuration.no-proposal).");
        interfaces.MapDelete("/second-person/end", async (ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new TakeBackInterfaceSecondPersonEndCommand(), ct);
                return await sender.Send(new GetInterfaceSecondPersonQuery(), ct);
            })
            .Produces<InterfaceSecondPersonDto>()
            .WithSummary("Take that proposal back")
            .WithDescription("Needs interface.activate. The requirement stands. Refused (422) when nothing waits (configuration.no-proposal).");

        var connections = interfaces.MapGroup("/connections");

        connections.MapGet("/", (bool? includeRetired, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceConnectionsQuery(includeRetired ?? false), ct))
            .Produces<IReadOnlyList<InterfaceConnectionSummaryDto>>()
            .WithSummary("The agency's connections to other systems")
            .WithDescription("Needs interface.read. Retired connections only with includeRetired=true. agreementReviewIsDue is true "
                + "once the agreement's review date has passed, on the agency's date.");

        connections.MapPost("/", async (CreateInterfaceConnectionRequest body, ISender sender, CancellationToken ct) =>
            {
                var id = await sender.Send(new CreateInterfaceConnectionCommand(body.ConnectorKey ?? "", body.Name ?? ""), ct);
                return TypedResults.Created($"/api/v1/interfaces/connections/{id}", await sender.Send(new GetInterfaceConnectionQuery(id), ct));
            })
            .Produces<InterfaceConnectionDto>(StatusCodes.Status201Created)
            .WithSummary("Set up a connection to a connector, in set-up")
            .WithDescription("Needs interface.configure. connectorKey is one of GET /interfaces/connectors; name is 1 to 100 characters. "
                + "A connection is never live when made, and never deleted.");

        connections.MapGet("/{id:guid}", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceConnectionQuery(id), ct))
            .Produces<InterfaceConnectionDto>()
            .WithSummary("One connection, with its agreement and what it still needs")
            .WithDescription("Needs interface.read. outstandingSteps lists, in plain words, what it needs before it can start testing; "
                + "beforeLive what stands between it and going live.");

        connections.MapGet("/{id:guid}/history", (Guid id, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceConnectionHistoryQuery(id), ct))
            .Produces<IReadOnlyList<InterfaceConnectionChangeDto>>()
            .WithSummary("A connection's history, newest first")
            .WithDescription("Needs interface.read. Every change to it: when, by whom, and what, in plain words.");

        connections.MapPut("/{id:guid}/name", (Guid id, RenameInterfaceConnectionRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new RenameInterfaceConnectionCommand(id, body.Name ?? "", body.ExpectedVersion), sender, ct))
            .Produces<InterfaceConnectionDto>()
            .WithSummary("Rename a connection")
            .WithDescription("Needs interface.configure. Refused once it is retired.");

        connections.MapPut("/{id:guid}/device-name", (Guid id, NameInterfaceDeviceRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new NameInterfaceDeviceCommand(id, body.DeviceName, body.ExpectedVersion), sender, ct))
            .Produces<InterfaceConnectionDto>()
            .WithSummary("Record the name the state gave this system on its switch")
            .WithDescription("Needs interface.configure. Only for a connection to the state's system: letters, digits, periods, hyphens and underscores. "
                + "An empty value takes it off. Each lookup carries it, and one to a real switch waits for it.");

        connections.MapPut("/{id:guid}/agreement", (Guid id, RecordInterfaceAgreementRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new RecordInterfaceAgreementCommand(id, new InterfaceAgreementInput(
                    body.OtherParty, body.OtherPartyOri, body.DestinationKind ?? InterfaceDestinationKind.Unspecified, body.KindConfirmedBy,
                    body.SignedOn, body.ReviewDue, body.VendorCloud ?? false, body.SecurityAddendumSigned ?? false,
                    body.NoOtherUseOfData ?? false), body.ExpectedVersion), sender, ct))
            .Produces<InterfaceConnectionDto>()
            .WithSummary("Record the information exchange agreement a connection runs under")
            .WithDescription("Needs interface.configure. Replaces the whole agreement: the other party and its ORI, what the other party "
                + "is in law (it must be the connector's kind of destination) and who of the agency confirmed it, the date signed (today "
                + "or earlier) and the next review (three years after signing when left out, and never more than three years from "
                + "today: interface.agreement.review-due) and, for a vendor's cloud, the CJIS Security Addendum and no "
                + "other use of the data. A connector to another party's system goes live only with it complete; a live or paused "
                + "connection's agreement cannot be left incomplete.");

        connections.MapPost("/{id:guid}/start-testing", (Guid id, ConnectionVersionRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new StartTestingInterfaceConnectionCommand(id, body.ExpectedVersion), sender, ct))
            .Produces<InterfaceConnectionDto>()
            .WithSummary("Move a connection from set-up to test")
            .WithDescription("Needs interface.configure. Refused while outstandingSteps lists anything.");

        connections.MapPost("/{id:guid}/activate", (Guid id, ConnectionVersionRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new ActivateInterfaceConnectionCommand(id, body.ExpectedVersion), sender, ct))
            .Produces<InterfaceConnectionDto>()
            .WithSummary("Put a connection live, from test or paused")
            .WithDescription("Needs interface.activate. Refused (422) for a connector that reaches a real system while this server allows "
                + "no real traffic (interface.live-traffic-off), without a complete agreement or with one past its review date where the "
                + "connector needs one (interface.agreement-missing, interface.agreement-review-due), and to the person who last changed "
                + "it when the agency requires a second person (interface.second-person).");

        connections.MapPost("/{id:guid}/pause", (Guid id, ConnectionVersionRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new PauseInterfaceConnectionCommand(id, body.ExpectedVersion), sender, ct))
            .Produces<InterfaceConnectionDto>()
            .WithSummary("Pause a live connection")
            .WithDescription("Needs interface.activate.");

        connections.MapPost("/{id:guid}/retire", (Guid id, ConnectionVersionRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new RetireInterfaceConnectionCommand(id, body.ExpectedVersion), sender, ct))
            .Produces<InterfaceConnectionDto>()
            .WithSummary("Retire a connection for good")
            .WithDescription("Needs interface.activate. It keeps its history; nothing about it changes again, and it is never deleted.");

        // What it accepts without a person, by kind of incoming data (PR 22).
        connections.MapInterfaceAcceptanceApi();
        // A connection's mappings, crosswalks and sample (PR 4).
        connections.MapInterfaceMappingApi();
        // The keys a connection's system calls in with (PR 3).
        connections.MapInterfaceKeyApi();
        // How a connection calls the other system (PR 13).
        connections.MapInterfaceSendingApi();
        // Files uploaded to a connection, and what became of them (PR 5a).
        interfaces.MapInterfaceFileApi(connections);
        // What became of the messages, "process again" and the alert (PR 9).
        interfaces.MapInterfaceMessageApi(connections);
        interfaces.MapInterfaceReleaseApi(connections);
        connections.MapInterfaceRuleApi();
        // How sending stands, "send again" and what a message said (PR 12b).
        interfaces.MapInterfaceDeliveryApi(connections);

        return interfaces;
    }

    /// <summary>The engine's enumerations as strings, for HTTP only: the audit trail and the outbox keep numbers.</summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<InterfaceConnectionStatus>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceDestinationKind>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceDirection>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceSystemKind>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceTransport>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceMessageOutcome>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceKeyMode>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceKeyState>());
        // What an outside system reads of its own message (PR 11).
        options.Converters.Add(new JsonStringEnumConverter<InterfaceReceivedMessageStatus>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceReferenceKind>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceReceivedMessageProblem>());
        // What may leave, and the ledger (PR 12a).
        options.Converters.Add(new JsonStringEnumConverter<ArrestForBookingTrigger>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceLedgerOutcome>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceWithheldReason>());
        // The rules (PR 12b).
        options.Converters.Add(new JsonStringEnumConverter<InterfaceRuleStatus>());
        InterfaceMessageApiEndpoints.AddJsonConverters(options);
        InterfaceAcceptanceApiEndpoints.AddJsonConverters(options);
        InterfaceDeliveryApiEndpoints.AddJsonConverters(options);
        InterfaceMappingApiEndpoints.AddJsonConverters(options);
    }

    private static async Task<InterfaceConnectionDto> ChangeAsync(Guid id, IRequest<long> change, ISender sender, CancellationToken ct)
    {
        await sender.Send(change, ct);
        return await sender.Send(new GetInterfaceConnectionQuery(id), ct);
    }

    /// <summary>The body of <c>POST /interfaces/second-person/end/confirm</c>.</summary>
    public sealed record ConfirmSecondPersonEndRequest([property: JsonRequired] DateTime ProposedAtUtc);

    /// <summary>The body of <c>POST /interfaces/connections</c>.</summary>
    public sealed record CreateInterfaceConnectionRequest(string? ConnectorKey, string? Name);

    /// <summary>The body of <c>PUT /interfaces/connections/{id}/name</c>.</summary>
    public sealed record RenameInterfaceConnectionRequest(string? Name, [property: JsonRequired] long ExpectedVersion);

    public sealed record NameInterfaceDeviceRequest(string? DeviceName, [property: JsonRequired] long ExpectedVersion);

    /// <summary>The body of <c>PUT /interfaces/connections/{id}/agreement</c>: the whole agreement.</summary>
    public sealed record RecordInterfaceAgreementRequest(
        string? OtherParty,
        string? OtherPartyOri,
        InterfaceDestinationKind? DestinationKind,
        string? KindConfirmedBy,
        DateOnly? SignedOn,
        DateOnly? ReviewDue,
        bool? VendorCloud,
        bool? SecurityAddendumSigned,
        bool? NoOtherUseOfData,
        [property: JsonRequired] long ExpectedVersion);

    /// <summary>The body of the status changes: the version the client loaded.</summary>
    public sealed record ConnectionVersionRequest([property: JsonRequired] long ExpectedVersion);
}
