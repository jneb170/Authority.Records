using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.UI.Api;

/// <summary>
/// State and national lookups over HTTP (roadmap 1G.1 PR 18a; <c>Documents/specs/1G.1-state-and-national-lookups.md</c>, "HTTP API"): what the form needs, running one, reading its
/// answers, and the agency's operators of the state's system. For signed-in people only: nothing here is on the systems' routes, and a key reaches none of it. (The picklists'
/// routes, <see cref="LookupApiEndpoints"/>, are something else.)
/// </summary>
/// <remarks>
/// Each endpoint sends one MediatR request and decides nothing. An answer is held in memory for the person, the session and the agency that asked, and every response carries
/// <c>no-store</c> as all of the API's do. What went wrong is a problem with a code of its own (<c>lookup-…</c>, <see cref="LookupRefusedException"/>).
/// </remarks>
public static class StateLookupApiEndpoints
{
    /// <summary>The rate limiter policy that holds a person to <see cref="ReadsAtOncePerUser"/> reads of answers at once: each may wait half a minute for the next one.</summary>
    public const string ReadConcurrencyPolicy = "api-lookup-read";

    /// <summary>A read for each of the ten lookups an agency can have under way, and two to spare for a page that is opened again.</summary>
    public const int ReadsAtOncePerUser = 12;

    public static RouteGroupBuilder MapStateLookupApi(this RouteGroupBuilder api)
    {
        var lookups = api.MapGroup("/lookups").WithTags("State and national lookups");

        lookups.MapGet("/setup", (ISender sender, CancellationToken ct) => sender.Send(new GetLookupSetupQuery(), ct))
            .Produces<LookupSetupDto>()
            .WithSummary("What the lookup form needs")
            .WithDescription("Needs lookup.run. Whether the agency is connected to its state's system (connected) and to a simulator of it (simulated), whether a reason is "
                + "required, how long sources are waited for, and one's own operator record: refusal says why one could run nothing today, None when it stands.");

        lookups.MapPost("/", (RunLookupRequest body, ISender sender, CancellationToken ct) => sender.Send(body.ToCommand(), ct))
            .Produces<RunLookupResult>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Run a lookup")
            .WithDescription("Needs lookup.run and an operator record in force. id is the browser's own, made once for each filled-in form: the same id again asks nothing twice "
                + "and answers the same. kind says which of the asked fields count. A reason is recordType with recordId, or typed. The lookup is logged before it is sent; its answers "
                + "are read at /lookups/{id}. Refused before anything is sent: 422 lookup-not-operator, lookup-certification-expired, lookup-training-expired and lookup-no-ori, "
                + "429 lookup-limit, 503 lookup-switch-down and lookup-not-logged.");

        lookups.MapGet("/{id:guid}", (Guid id, int? after, ISender sender, CancellationToken ct) => sender.Send(new GetLookupQuery(id, after), ct))
            .RequireRateLimiting(ReadConcurrencyPolicy)
            .Produces<LookupAnswersDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("The answers to one's own lookup, as they stand")
            .WithDescription("Needs lookup.run, and only the person, the session and the agency that ran it. With after, the version already read, the response waits for the next "
                + "change, 25 seconds at most, then says how things stand. waiting is false once every source answered, failed or ran out of time; an answer can still come after "
                + "that (arrivedLate). The answers are held until heldUntilUtc and are kept nowhere else: after that, 410 lookup-ended. Another person's lookup is a 404. "
                + $"One person has {ReadsAtOncePerUser} of these requests open at most: past that, 429 rate-limited.");

        var operators = lookups.MapGroup("/operators");

        operators.MapGet("/", (bool? includeEnded, ISender sender, CancellationToken ct) => sender.Send(new GetLookupOperatorsQuery(includeEnded ?? false), ct))
            .Produces<IReadOnlyList<LookupOperatorDto>>()
            .WithSummary("The agency's operators of the state's system")
            .WithDescription("Needs lookup.operators. Those in force, by name; with includeEnded, the ended ones after them. refusal says why one could run nothing today; "
                + "runsOutSoon that a date is within the agency's days of warning.");

        operators.MapPost("/", async (RecordLookupOperatorRequest body, ISender sender, CancellationToken ct) =>
                await OneAsync(await sender.Send(new RecordLookupOperatorCommand(body.UserId, body.ToInput()), ct), sender, ct))
            .Produces<LookupOperatorDto>()
            .WithSummary("Record a person as an operator")
            .WithDescription("Needs lookup.operators; never for oneself. The user ID, the access level and the dates are copied from the state's own record: nothing is computed for "
                + "them. One record in force for a person, and for a state-issued ID.");

        operators.MapPut("/{id:guid}", async (Guid id, ChangeLookupOperatorRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ChangeLookupOperatorCommand(id, body.ToInput(), body.ExpectedVersion), ct);
                return await OneAsync(id, sender, ct);
            })
            .Produces<LookupOperatorDto>()
            .WithSummary("Change an operator's record")
            .WithDescription("Needs lookup.operators; never one's own. A change sent with an older version is a 409 concurrency.");

        operators.MapPost("/{id:guid}/end", async (Guid id, EndLookupOperatorRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new EndLookupOperatorCommand(id, body.ExpectedVersion), ct);
                return await OneAsync(id, sender, ct);
            })
            .Produces<LookupOperatorDto>()
            .WithSummary("End an operator's record")
            .WithDescription("Needs lookup.operators. The person can run nothing from then on, and answers they hold are gone. It is kept, and a person who comes back gets a new one.");

        operators.MapGet("/{id:guid}/history", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetLookupOperatorHistoryQuery(id), ct))
            .Produces<IReadOnlyList<LookupOperatorChangeDto>>()
            .WithSummary("What was changed on an operator's record, by whom and when")
            .WithDescription("Needs lookup.operators. Newest first.");

        return api;
    }

    /// <summary>The lookups' enumerations, as names.</summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<LookupKind>());
        options.Converters.Add(new JsonStringEnumConverter<LookupAccessLevel>());
        options.Converters.Add(new JsonStringEnumConverter<LookupRefusal>());
        options.Converters.Add(new JsonStringEnumConverter<LookupOutcome>());
        options.Converters.Add(new JsonStringEnumConverter<LookupSourceState>());
        options.Converters.Add(new JsonStringEnumConverter<LookupReading>());
        options.Converters.Add(new JsonStringEnumConverter<Domain.Common.LookupAnswerClass>());
    }

    private static async Task<LookupOperatorDto> OneAsync(Guid id, ISender sender, CancellationToken ct) =>
        (await sender.Send(new GetLookupOperatorsQuery(IncludeEnded: true), ct)).Single(o => o.Id == id);

    /// <param name="Asked">The fields of the kind asked; every other field is refused.</param>
    /// <param name="RecordType">The record it is run for: Incident, Arrest, Citation, FieldContact, Case, Warrant, EvidenceItem or CallForService.</param>
    public sealed record RunLookupRequest(
        [property: JsonRequired] Guid Id, [property: JsonRequired] LookupKind Kind, LookupFields? Asked, string? RecordType, Guid? RecordId, string? Reason, Guid? RunForUserId,
        string? RunForName, Guid? RunAgainOfId)
    {
        public RunLookupCommand ToCommand() => new(Id, Kind, Asked ?? new LookupFields(), RecordType, RecordId, Reason, RunForUserId, RunForName, RunAgainOfId);

        public override string ToString() => $"RunLookupRequest {Id} ({Kind})";
    }

    public sealed record RecordLookupOperatorRequest(
        [property: JsonRequired] Guid UserId, string? StateUserId, LookupAccessLevel? AccessLevel, bool CriminalHistory, DateOnly? CertificationEndsOn, DateOnly? TrainingCompletedOn)
    {
        public LookupOperatorInput ToInput() => new(StateUserId, AccessLevel, CriminalHistory, CertificationEndsOn, TrainingCompletedOn);

        public override string ToString() => "(an operator's record)";
    }

    public sealed record ChangeLookupOperatorRequest(
        string? StateUserId, LookupAccessLevel? AccessLevel, bool CriminalHistory, DateOnly? CertificationEndsOn, DateOnly? TrainingCompletedOn,
        [property: JsonRequired] long ExpectedVersion)
    {
        public LookupOperatorInput ToInput() => new(StateUserId, AccessLevel, CriminalHistory, CertificationEndsOn, TrainingCompletedOn);

        public override string ToString() => "(an operator's record)";
    }

    public sealed record EndLookupOperatorRequest([property: JsonRequired] long ExpectedVersion);
}
