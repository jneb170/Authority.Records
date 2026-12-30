using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// The review queue of what outside systems' messages propose (roadmap 1G.0 PR 5b, D13 to D16;
/// <c>Documents/specs/1G.0-interface-engine.md</c>): the suggestions, one with what may be the same of the agency's own records,
/// and a person's answer to it; which messages a report came from; and the link from a call to a report written already.
/// </summary>
/// <remarks>
/// <para>Every answer is the caller's own act: accepting sends the commands the report's screen sends, as the caller, so a refusal
/// is the one the screen gets, its code and its field errors included, and a lock refusal names the holder.</para>
/// <para>A suggestion about a call the caller may not see (D11) is left out of the queue, whose <c>withheld</c> says only how many
/// wait, and is a 404 by its id.</para>
/// </remarks>
public static class SuggestionApiEndpoints
{
    public static RouteGroupBuilder MapSuggestionApi(this RouteGroupBuilder api)
    {
        var suggestions = api.MapGroup("/suggestions").WithTags("Suggestions");

        suggestions.MapGet("/", (SuggestionQueueView? view, InterfaceSuggestionKind? kind, Guid? connectionId, Guid? callId, int? page, int? pageSize,
                    SuggestionAnsweredBy? answered, ISender sender, CancellationToken ct) =>
                sender.Send(new GetSuggestionsPageQuery(
                    view ?? SuggestionQueueView.Open, kind, connectionId, callId, page ?? 1, pageSize ?? ListPaging.DefaultPageSize, answered), ct))
            .Produces<SuggestionPageDto>()
            .WithSummary("One page of the review queue: what outside systems' messages propose for the agency's records")
            .WithDescription("Needs interface.review. view is Open (the default: those that wait, the longest waiting first), Accepted, Rejected, "
                + "Undone or Settled (nobody has to answer any more). kind, connectionId and callId narrow it, and answered: Automatically (the engine accepted it) or APerson. withheld is how many of the "
                + "agency's suggestions wait that you may not see, whatever the filters. overdue marks one that has waited longer than the "
                + $"agency's setting. pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");
        suggestions.MapGet("/counts", (ISender sender, CancellationToken ct) => sender.Send(new GetSuggestionCountsQuery(), ct))
            .Produces<SuggestionCountsDto>()
            .WithSummary("How many suggestions wait")
            .WithDescription("Needs interface.review. open is those you can answer, overdue how many of them have waited longer than the "
                + "agency's setting, withheld those you may not see.");
        suggestions.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetSuggestionQuery(id), ct) is { } suggestion ? TypedResults.Ok(suggestion) : NotFound())
            .Produces<SuggestionDto>()
            .WithSummary("One suggestion, with what of the agency's own records may be the same")
            .WithDescription("Needs interface.review, and the call visible to you. values are the call's own fields. For a change, report is the "
                + "report as it stands; send its version back with the accept. possibleReports have the call's number and possiblePlaces are at "
                + "its address: found now, by the searches the report's own screens make, as you, and kept nowhere. Each is empty when you may "
                + "not read those records.");
        suggestions.MapPost("/{id:guid}/accept", AcceptAsync).Produces<AcceptedSuggestionDto>()
            .WithSummary("Accept a suggestion, with your own values if you give any")
            .WithDescription("Needs interface.review, and what the report's own screen needs to do the same: incident.write, the lock, no review "
                + "or approval in the way. A new report is started from the call and counts toward a demo visitor's records. A change saves the "
                + "report with the values suggested, and needs expectedVersion. values replaces those suggested: callNumber, reportedOn, and "
                + "locationId, the place you chose for the call's address; for a change of the address, choose one or send keepPlace. revision is "
                + "the one you read: when dispatch has changed the suggestion since, a 409 concurrency. A refusal is the one the report's screen "
                + "gets, and why stays on the suggestion. Sent again after it went through, it answers the same report. 409 "
                + $"{InterfaceSuggestion.AnsweredCode}, {InterfaceSuggestion.BeingAcceptedCode} or {InterfaceSuggestion.SettledCode} when "
                + "somebody else came first.");
        suggestions.MapPost("/{id:guid}/reject", async (Guid id, RejectSuggestionRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new RejectSuggestionCommand(id, body.Revision, body.Reason), ct);
                return TypedResults.NoContent();
            })
            .WithSummary("Reject a suggestion")
            .WithDescription("Needs interface.review. reason is one of the suggestion's rejectionReasons. Nothing is changed but the suggestion.");
        suggestions.MapPost("/{id:guid}/undo", UndoAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Undo an accept")
            .WithDescription("Needs interface.review, and what the report's own screen needs to do the same: incident.write for a change, "
                + "incident.delete for a report it made. A change puts back what the fields held, refused (422) once one of them was changed since "
                + $"({UndoSuggestionHandler.ChangedSinceCode}), the report was approved ({UndoSuggestionHandler.ApprovedCode}) or the place it "
                + $"had was deleted ({UndoSuggestionHandler.PlaceGoneCode}). A report it made "
                + $"is deleted while it is a draft nothing was added to ({UndoSuggestionHandler.AddedToCode}).");

        api.MapGet("/incidents/{id:guid}/sources", async (Guid id, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetIncidentSourcesQuery(id), ct) is { } sources ? TypedResults.Ok(sources) : ApiProblems.NotFound("incident"))
            .WithTags("Suggestions")
            .Produces<IReadOnlyList<RecordSourceDto>>()
            .WithSummary("Which outside systems' messages a report, and changes to it, came from")
            .WithDescription("Needs incident.read, and the report visible to you. One for each suggestion accepted for it, the oldest first, with who "
                + "accepted it and, when undone, who undid it. Empty for a report written here.");
        api.MapPost("/calls/{id:guid}/links", async (Guid id, LinkCallRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new LinkCallToReportCommand(id, body.IncidentId), ct);
                return TypedResults.NoContent();
            })
            .WithTags("Calls")
            .WithSummary("Say that a report written already is of this call")
            .WithDescription("Needs incident.write on the report, and the call visible to you. Only for a report that carries the call's own number "
                + $"(422 {LinkCallToReportHandler.OtherNumberCode} otherwise) and is not voided ({LinkCallToReportHandler.VoidedCode}): a link is never taken off, and from then on only who may read the "
                + "report sees the call. Nothing of the call goes into the report. Linked already is a 204 too.");

        return api;
    }

    private static async Task<IResult> AcceptAsync(
        Guid id, AcceptSuggestionRequest body, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return TypedResults.Ok(await sender.Send(new AcceptSuggestionCommand(id, body.Revision, body.Values?.ToValues(), body.ExpectedVersion), ct));
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await LockConflictAsync(ex, id, sender, users, user, ct);
        }
    }

    private static async Task<IResult> UndoAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await sender.Send(new UndoSuggestionCommand(id), ct);
            return TypedResults.NoContent();
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await LockConflictAsync(ex, id, sender, users, user, ct);
        }
    }

    /// <summary>The lock refusal of the report the suggestion is for, naming the holder as the report's own routes do.</summary>
    private static async Task<IResult> LockConflictAsync(
        DomainException refusal, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        await sender.Send(new GetSuggestionQuery(id), ct) is { Suggestion.IncidentId: { } incidentId }
            ? await ApiRecordWrites.LockConflictAsync(refusal, IncidentApiEndpoints.Locked(incidentId, sender), sender, users, user, ct)
            : ApiProblems.Problem(StatusCodes.Status409Conflict, refusal.Code, "Record lock", refusal.Message);

    private static IResult NotFound() => ApiProblems.NotFound("suggestion");

    /// <summary>The suggestions' enumerations as strings, for HTTP only.</summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<InterfaceSuggestionKind>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceSuggestionStatus>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceSuggestionRejection>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceNoDraftReason>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceSuggestionRefusal>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceReportField>());
        options.Converters.Add(new JsonStringEnumConverter<SuggestionQueueView>());
        options.Converters.Add(new JsonStringEnumConverter<SuggestionAnsweredBy>());
    }

    /// <summary>The body of <c>POST /suggestions/{id}/accept</c>.</summary>
    /// <param name="Revision">The suggestion's revision, as read.</param>
    /// <param name="Values">Your own values, each left out for the one suggested.</param>
    /// <param name="ExpectedVersion">For a change: the report's version, as read.</param>
    public sealed record AcceptSuggestionRequest(
        [property: JsonRequired] int Revision, AcceptSuggestionValues? Values = null, Guid? ExpectedVersion = null);

    /// <summary>The reviewer's own values for the report.</summary>
    /// <param name="ReportedOn">When it was reported, with its offset.</param>
    /// <param name="LocationId">The place of the location index for the call's address.</param>
    /// <param name="KeepPlace">For a change of the address: the report's place stands.</param>
    public sealed record AcceptSuggestionValues(
        string? CallNumber = null, DateTimeOffset? ReportedOn = null, Guid? LocationId = null, bool? KeepPlace = null)
    {
        public SuggestedReportValues ToValues() => new(CallNumber, ReportedOn?.UtcDateTime, LocationId, KeepPlace ?? false);
    }

    /// <summary>The body of <c>POST /suggestions/{id}/reject</c>.</summary>
    public sealed record RejectSuggestionRequest([property: JsonRequired] int Revision, [property: JsonRequired] InterfaceSuggestionRejection Reason);

    /// <summary>The body of <c>POST /calls/{id}/links</c>.</summary>
    public sealed record LinkCallRequest([property: JsonRequired] Guid IncidentId);
}
