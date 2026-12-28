using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Interfaces.Release;

namespace Modules.Records.UI.Api;

/// <summary>
/// The rules that say what a connection is sent (roadmap 1G.0 PR 12b), under <c>/api/v1/interfaces/connections/{id}/rules</c>. The permissions are
/// the requests': <c>interface.read</c> to read them, <c>interface.configure</c> for a draft and <c>interface.activate</c> to put one live or turn one off.
/// Another agency's connection, or another connection's rule, is a 404. Each change answers the connection's rules as they now stand.
/// </summary>
public static class InterfaceRuleApiEndpoints
{
    public static void MapInterfaceRuleApi(this RouteGroupBuilder connections)
    {
        var connection = connections.MapGroup("/{id:guid}/rules");

        connection.MapGet("", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceRulesQuery(id), ct))
            .Produces<InterfaceRulesDto>()
            .WithSummary("What a connection is sent, and when")
            .WithDescription("Needs interface.read. rules holds every version, newest first for each message: at most one live and one draft. messageTypes "
                + "is what a rule of this connection can send, each with what can start it and the fields the agency may hold back; empty when it sends nothing about a "
                + "record. Whether a record may go is never a rule's to say: each one is asked about when it is sent.");

        connection.MapPut("/draft", (Guid id, SaveInterfaceRuleDraftRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new SaveInterfaceRuleDraftCommand(
                    id, body.MessageTypeKey ?? "", body.MessageTypeVersion, body.Trigger ?? "", body.FacilityId, body.HeldBackFields ?? [], body.ExpectedRevision), sender, ct))
            .Produces<InterfaceRulesDto>()
            .ProducesValidationProblem()
            .WithSummary("Save the draft of a rule")
            .WithDescription("Needs interface.configure. Sends nothing. Leave expectedRevision out to start a draft (interface.rule.draft-open while one is open), and "
                + "name the draft's revision to change it. trigger is one of the message type's; facilityId, an active item of the agency's booking facilities, "
                + "narrows it to one jail; heldBackFields are fields the connection is not sent, none that the message cannot go without (interface.rule.fields).");

        connection.MapPost("/{ruleId:guid}/put-live", (Guid id, Guid ruleId, RuleRevisionRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new PutInterfaceRuleLiveCommand(id, ruleId, body.ExpectedRevision), sender, ct))
            .Produces<InterfaceRulesDto>()
            .WithSummary("Put a draft live")
            .WithDescription("Needs interface.activate. From then on each record the rule is for is sent when it changes, while the connection is live, without anyone "
                + "approving it; what the law, a court order or the agency restricts is held back. Nothing that happened before is sent. The live version before it ends. Refused to the "
                + "person who last edited it when the agency requires a second person (interface.second-person).");

        connection.MapPost("/{ruleId:guid}/turn-off", (Guid id, Guid ruleId, RuleRevisionRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new TurnOffInterfaceRuleCommand(id, ruleId, body.ExpectedRevision), sender, ct))
            .Produces<InterfaceRulesDto>()
            .WithSummary("Turn the live rule off")
            .WithDescription("Needs interface.activate. The connection is sent nothing more by it, what waits included. 422 interface.rule.not-live for another version.");

        connection.MapPost("/{ruleId:guid}/discard", (Guid id, Guid ruleId, RuleRevisionRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, new DiscardInterfaceRuleDraftCommand(id, ruleId, body.ExpectedRevision), sender, ct))
            .Produces<InterfaceRulesDto>()
            .WithSummary("Discard a draft")
            .WithDescription("Needs interface.configure. It is kept, discarded; its number is not used again.");
    }

    private static async Task<InterfaceRulesDto> ChangeAsync(Guid id, IRequest<long> change, ISender sender, CancellationToken ct)
    {
        await sender.Send(change, ct);
        return await sender.Send(new GetInterfaceRulesQuery(id), ct);
    }

    /// <summary>The body of <c>PUT /interfaces/connections/{id}/rules/draft</c>.</summary>
    public sealed record SaveInterfaceRuleDraftRequest(
        string? MessageTypeKey, [property: JsonRequired] int MessageTypeVersion, string? Trigger, Guid? FacilityId, IReadOnlyList<string>? HeldBackFields,
        long? ExpectedRevision);

    /// <summary>The body of a change to one version of a rule: the revision it was loaded with.</summary>
    public sealed record RuleRevisionRequest([property: JsonRequired] long ExpectedRevision);
}
