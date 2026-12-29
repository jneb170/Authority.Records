using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Common.Paging;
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
                + "nothing is accepted whatever the rules say; stop then says what stopped it (TooMany, OftenOverruled, OurErrors, "
                + "MappingChanged, AgreementDue, or a word a later version stored), since when, how many changes the engine found clean "
                + "since and left for a person, and the reasons a person may give to start it again. limits holds the two numbers that stop "
                + "acceptance, their bounds and a proposal that waits. carriedOverFrom marks a rule the upgrade carried over from the earlier checkbox "
                + "or agency setting.");

        acceptance.MapPut("/limits", async (Guid id, SetAcceptanceLimitsRequest body, ISender sender, CancellationToken ct) =>
            {
                // A number left out is refused as one out of its bounds, never taken for a default.
                var outcome = await sender.Send(
                    new SetInterfaceAcceptanceLimitsCommand(id, body.HourlyLimit ?? 0, body.OverruledLimit ?? 0, body.ExpectedRevision), ct);
                return new InterfaceAcceptanceSetDto(outcome, await sender.Send(new GetInterfaceAcceptanceQuery(id), ct));
            })
            .Produces<InterfaceAcceptanceSetDto>()
            .WithSummary("Set the limits that stop a connection's automatic acceptance")
            .WithDescription("Needs interface.activate. hourlyLimit: more automatic acceptances of live data than this within 60 minutes "
                + "stop acceptance (5 to 1,000). overruledLimit: this many of the latest 20 undone or overruled by a person stop it (1 to 10). "
                + "outcome is Set when the limits stand as asked, and Proposed when one is higher and the agency requires a second person: "
                + "what is lower holds at once and what is higher waits for someone else to confirm it, for 7 days. Where the agency "
                + "requires no second person every change holds at once. Refused (400) for a number out of its bounds, (422) for a retired "
                + "connection (interface.connection.retired); 409 concurrency when the limits changed since expectedRevision "
                + "(limits.revision of GET).");

        acceptance.MapPost("/limits/confirm", async (Guid id, AcceptanceRevisionRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ConfirmInterfaceAcceptanceLimitsCommand(id, body.ExpectedRevision), ct);
                return await sender.Send(new GetInterfaceAcceptanceQuery(id), ct);
            })
            .Produces<InterfaceAcceptanceDto>()
            .WithSummary("Confirm, as the second person, the limits that were proposed")
            .WithDescription("Needs interface.activate. Refused (422) to the person who proposed them (interface.second-person), and when "
                + "nothing waits or the proposal is older than 7 days (interface.acceptance.no-proposal).");

        acceptance.MapDelete("/limits/proposal", async (Guid id, int expectedRevision, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new TakeBackInterfaceAcceptanceLimitsProposalCommand(id, expectedRevision), ct);
                return await sender.Send(new GetInterfaceAcceptanceQuery(id), ct);
            })
            .Produces<InterfaceAcceptanceDto>()
            .WithSummary("Take back the limits that were proposed")
            .WithDescription("Needs interface.activate. The proposer or anyone else who may set the limits; they stand as they were. "
                + "expectedRevision is a query parameter. Refused (422) when nothing waits (interface.acceptance.no-proposal).");

        acceptance.MapPost("/resume", async (Guid id, ResumeAcceptanceRequest body, ISender sender, CancellationToken ct) =>
            {
                var resumed = await sender.Send(new ResumeInterfaceAcceptanceCommand(id, body.Reason ?? string.Empty), ct);
                return new InterfaceAcceptanceStartedAgainDto(
                    await sender.Send(new GetInterfaceAcceptanceQuery(id), ct),
                    resumed.AcceptanceBatchId is { } batchId ? await sender.Send(new GetInterfaceAcceptanceBatchQuery(id, batchId), ct) : null);
            })
            .Produces<InterfaceAcceptanceStartedAgainDto>()
            .WithSummary("Start a connection's automatic acceptance again after a stop")
            .WithDescription("Needs interface.activate. reason is one of stop.resumeReasons. The stop is cleared and the limits count from "
                + "now. batch is what the stop left, with its count: confirm it to have the engine take it, or leave it in the review queue for people; "
                + "null when it left nothing. It takes no second person. Refused (422) when "
                + "acceptance is not stopped (interface.acceptance.not-stopped), while the review date of the connection's agreement is "
                + "past (interface.acceptance.agreement-due: record the review first), and for a retired connection.");

        acceptance.MapPut("/files", async (Guid id, SetFileRuleRequest body, ISender sender, CancellationToken ct) =>
            {
                // A number left out is refused as one out of its bounds, never taken for a default.
                var outcome = await sender.Send(new SetInterfaceFileRuleCommand(id, body.AnySize, body.LargestUnasked ?? 0, body.ExpectedRevision), ct);
                return new InterfaceAcceptanceSetDto(outcome, await sender.Send(new GetInterfaceAcceptanceQuery(id), ct));
            })
            .Produces<InterfaceAcceptanceSetDto>()
            .WithSummary("Set how large a file may be before a person confirms its count")
            .WithDescription("Needs interface.activate. anySize: files of any size are accepted automatically with nobody asked. largestUnasked (1 to "
                + "1,000): otherwise, and for messages processed again or held while the connection was paused, more records than this wait until a "
                + "person confirms the count. outcome is Set when it stands as asked, and Proposed when it lets larger files through and the agency "
                + "requires a second person: it then waits for someone else to confirm it, for 7 days, and only what accepts less of it holds at once. The stops for undone acceptances and for errors "
                + "hold for files of any size. Refused (400) for a number out of its bounds, (422) for a retired connection "
                + "(interface.connection.retired); 409 concurrency when it changed since expectedRevision (files.revision of GET).");

        acceptance.MapPost("/files/confirm", async (Guid id, AcceptanceRevisionRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ConfirmInterfaceFileRuleCommand(id, body.ExpectedRevision), ct);
                return await sender.Send(new GetInterfaceAcceptanceQuery(id), ct);
            })
            .Produces<InterfaceAcceptanceDto>()
            .WithSummary("Confirm, as the second person, what was proposed for files")
            .WithDescription("Needs interface.activate. Refused (422) to the person who proposed it (interface.second-person), and when nothing waits or "
                + "the proposal is older than 7 days (interface.acceptance.no-proposal).");

        acceptance.MapDelete("/files/proposal", async (Guid id, int expectedRevision, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new TakeBackInterfaceFileRuleProposalCommand(id, expectedRevision), ct);
                return await sender.Send(new GetInterfaceAcceptanceQuery(id), ct);
            })
            .Produces<InterfaceAcceptanceDto>()
            .WithSummary("Take back what was proposed for files")
            .WithDescription("Needs interface.activate. What holds stands. expectedRevision is a query parameter. Refused (422) when nothing waits "
                + "(interface.acceptance.no-proposal).");

        acceptance.MapGet("/batches", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceAcceptanceBatchesQuery(id), ct))
            .Produces<IReadOnlyList<InterfaceAcceptanceBatchDto>>()
            .WithSummary("What came to a connection together and is accepted together")
            .WithDescription("Needs interface.read. A batch is a file (origin File), messages processed again (ProcessedAgain), what the connection held while "
                + "it was paused (PutLive) or what a stop left (StartedAgain). Those that wait for a person to confirm their count, those being "
                + "accepted, then the latest of the others. state is Counting (still being processed), WaitsForConfirmation (reports and corrections are the count), NothingToAccept, Accepting or "
                + "Done. letThrough is Small, NoPersonNeeded (the connection takes files of any size), Confirmed, or null while it waits. Counts only: which "
                + "records is in the review queue.");

        acceptance.MapGet("/batches/{batchId:guid}", async (Guid id, Guid batchId, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetInterfaceAcceptanceBatchQuery(id, batchId), ct) is { } batch ? Results.Ok(batch) : ApiProblems.NotFound("batch"))
            .Produces<InterfaceAcceptanceBatchDto>()
            .WithSummary("One batch of a connection, with its count and how far it has come")
            .WithDescription("Needs interface.read. As one of GET /acceptance/batches.");

        acceptance.MapPost("/batches/{batchId:guid}/confirm", async (Guid id, Guid batchId, ConfirmBatchCountRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ConfirmInterfaceBacklogCountCommand(id, batchId, body.Reports, body.Corrections), ct);
                return await sender.Send(new GetInterfaceAcceptanceBatchQuery(id, batchId), ct);
            })
            .Produces<InterfaceAcceptanceBatchDto>()
            .WithSummary("Confirm the count of what a pause or a stop held")
            .WithDescription("Needs interface.activate. For a batch of origin PutLive or StartedAgain; another is not found here: a file's is confirmed at "
                + "POST /interfaces/batches/{batchId}/confirm and a replayed group's at POST /interfaces/messages/batches/{batchId}/confirm. " + ConfirmRules);

        acceptance.MapPost("/{kind}/look-back", (Guid id, string kind, LookBackRequest? body, ISender sender, CancellationToken ct) =>
                sender.Send(new LookBackOnAcceptanceQuery(id, kind, body?.Options), ct))
            // It reads some hundreds of answers one by one, as heavy as a search: one user's share of both at once is the search's.
            .RequireRateLimiting(SearchApiEndpoints.ConcurrencyPolicy)
            .Produces<InterfaceAcceptanceTriedDto>()
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("Try a kind's rule on what people answered in the last 90 days")
            .WithDescription("Needs interface.read and either interface.configure or interface.activate. Changes nothing. Each suggestion of the kind that a person "
                + "answered is judged as of its answer: wouldAccept, and of those how many the person did the same with, changed or rejected (disagreements "
                + "lists these, the latest 100), and how many the rule would have left to a person, by reason. The latest 500 answered are asked; notReached is "
                + "how many more there were. options tries other values of the kind's options. Of the suggestions you may see. notAsked says what could not "
                + "be known any more. Refused (422) for a kind this version does not have (interface.acceptance.kind) or an option out of its bounds "
                + "(interface.acceptance.options). It counts as a search: a user who has two running is refused (429, search-busy).");

        acceptance.MapGet("/{kind}/trial", (Guid id, string kind, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                sender.Send(new GetAcceptanceTrialQuery(id, kind, page ?? 1, pageSize ?? ListPaging.DefaultPageSize), ct))
            .Produces<InterfaceAcceptanceTriedDto>()
            .ProducesValidationProblem()
            .WithSummary("What a kind on trial decided in the last 90 days, and what people did")
            .WithDescription("Needs interface.read and either interface.configure or interface.activate. The counts of the look back, for what arrived while the kind "
                + "was on trial: unanswered is how many nobody has answered yet. disagreements is paged. Of the suggestions you may see.");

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

    /// <summary>What the three confirmations of a count share.</summary>
    internal const string ConfirmRules =
        "reports and corrections are the count as read: another by now is a 409 (concurrency), to read again. The engine then takes exactly those, each decided "
        + "afresh, and no more. Refused (422) while the batch is still being processed (interface.acceptance.batch-counting), when it was let through already "
        + "(interface.acceptance.batch-let-through) or holds nothing to accept (interface.acceptance.batch-empty), while the connection is not live "
        + "(interface.acceptance.not-live) or its acceptance is stopped (interface.acceptance.stopped), and for a demo visitor (interface.acceptance.demo).";

    /// <summary>The rules' enumerations as strings, for HTTP only.</summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<InterfaceAcceptancePosition>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceAcceptanceChange>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceAcceptanceBatchState>());
    }
}

/// <summary>The body of <c>PUT /interfaces/connections/{id}/acceptance/{kind}</c>.</summary>
/// <param name="Options">The kind's options by key; one left out, or all of them, stays as it is.</param>
/// <param name="ExpectedRevision">The rule's revision, as read; 0 for a kind with no rule yet.</param>
public sealed record SetAcceptanceRequest(
    InterfaceAcceptancePosition? Position, IReadOnlyDictionary<string, int>? Options, [property: JsonRequired] int ExpectedRevision);

/// <summary>The body of <c>PUT /interfaces/connections/{id}/acceptance/limits</c>.</summary>
/// <param name="ExpectedRevision">The limits' revision, as read (<c>limits.revision</c>).</param>
public sealed record SetAcceptanceLimitsRequest(int? HourlyLimit, int? OverruledLimit, [property: JsonRequired] int ExpectedRevision);

/// <summary>The body of <c>PUT /interfaces/connections/{id}/acceptance/files</c>.</summary>
/// <param name="ExpectedRevision">The revision as read (<c>files.revision</c>).</param>
public sealed record SetFileRuleRequest([property: JsonRequired] bool AnySize, int? LargestUnasked, [property: JsonRequired] int ExpectedRevision);

/// <summary>The body of a confirmation of a batch's count: the count as read.</summary>
public sealed record ConfirmBatchCountRequest([property: JsonRequired] int Reports, [property: JsonRequired] int Corrections);

/// <summary>The body of <c>POST /interfaces/connections/{id}/acceptance/{kind}/look-back</c>.</summary>
/// <param name="Options">The kind's options to try, by key; one left out is as the rule has it.</param>
public sealed record LookBackRequest(IReadOnlyDictionary<string, int>? Options);

/// <summary>The answer to starting acceptance again: the connection's rules as they now are, and the batch of what the stop left; null when it left nothing.</summary>
public sealed record InterfaceAcceptanceStartedAgainDto(InterfaceAcceptanceDto Acceptance, InterfaceAcceptanceBatchDto? Batch);

/// <summary>The body of <c>POST /interfaces/connections/{id}/acceptance/resume</c>.</summary>
public sealed record ResumeAcceptanceRequest(string? Reason);

/// <summary>The body of a change that names only the rule's revision, as read.</summary>
public sealed record AcceptanceRevisionRequest([property: JsonRequired] int ExpectedRevision);

/// <summary>The answer to setting a rule: whether it stands or waits for a second person, and the connection's rules as they now are.</summary>
public sealed record InterfaceAcceptanceSetDto(InterfaceAcceptanceChange Outcome, InterfaceAcceptanceDto Acceptance);
