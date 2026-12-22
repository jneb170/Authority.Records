using System.Text.Json;
using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's NIBRS submissions over HTTP (roadmap 1.15 PR 6a, <c>Documents/specs/1.15-nibrs-submission.md</c>, "HTTP API"):
/// what a month would take, asking for a month's file, the submissions and their items, the file's download, recording that
/// it was sent or withdrawn, loading the state's responses and removing one, accepting the rest, and an item's outcome or the
/// state's copy recorded by hand. Each route sends the MediatR request the submission requests define, so permissions,
/// validation, the audit and every refusal are the server's; the routes add none.
/// </summary>
/// <remarks>
/// <para><b>Who.</b> Reading what is due, the submissions and their items needs <c>nibrs.report</c>, and an item is listed only
/// where the reader may read its source record and their <c>nibrs.report</c> scope reaches it (the submission's page counts the
/// rest without naming them). Everything else needs <c>nibrs.submit</c>: restricted access, held agency-wide only, never by
/// the administrator's role as such (D23). The manual channel only (decision 3): nothing here talks to the state.</para>
/// <para><b>Not found.</b> A submission of another agency, or none, is a 404, and so is a response not of the submission, or
/// an item not in it.</para>
/// <para><b>Files.</b> The submission's file and a stored response are downloaded byte for byte as kept (<c>text/plain</c>, an
/// attachment, <c>no-store</c> as every API answer is), each audited as an export naming every record it draws from. A
/// response is uploaded as the body itself, not a multipart form, up to 20 MB.</para>
/// <para>The submission enumerations are strings over HTTP (<see cref="AddJsonConverters"/>), and the request bodies and query
/// records live here, not in <c>ApiContracts.cs</c>, as the NIBRS routes' do.</para>
/// </remarks>
public static class NibrsSubmissionApiEndpoints
{
    private const string Tag = "NIBRS submissions";
    private const string PlainText = "text/plain";
    private const string Submit = "Needs nibrs.submit (restricted access, held agency-wide only). ";

    public static RouteGroupBuilder MapNibrsSubmissionApi(this RouteGroupBuilder api)
    {
        api.MapGet("/nibrs/due", DueAsync).WithTags(Tag).Produces<NibrsDueCountsDto>()
            .WithSummary("What a month's NIBRS submission would take, counted now: new Group A and Group B reports, changes, deletions, and incidents before the start month")
            .WithDescription("Needs nibrs.report. year and month name the month (month 1 to 12; 400 otherwise). Counts only reports whose "
                + "record you may read and your nibrs.report scope reaches; no report is built and no check runs, so a report the "
                + "preparation will hold is still counted. startMonth is the agency's first NIBRS month (YYYY-MM), null while it is "
                + "not set, when nothing new is counted. currentMonth is the agency's month now (YYYY-MM), the last one that can be "
                + "prepared; dueOn the day the month's submission is due (setting NibrsSubmissionDueDay of the following month); "
                + "pastDueMonths the months from the start month whose due day has passed with no submission recorded as sent, newest "
                + "first. Audited as a reference read, naming no record.");

        var submissions = api.MapGroup("/nibrs/submissions").WithTags(Tag);

        submissions.MapGet("/", ListAsync).Produces<PagedResult<NibrsSubmissionSummaryDto>>()
            .WithSummary("The agency's NIBRS submissions, newest first, with each one's month, status and counts")
            .WithDescription("Needs nibrs.report. A submission's counts are the whole submission's and name no record. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");

        submissions.MapPost("/", PrepareAsync).Produces<CreatedItemResponse>(StatusCodes.Status202Accepted)
            .WithSummary("Ask for a month's NIBRS submission: 202 with its id; it is built in the background")
            .WithDescription(Submit + "year and month name the month, from the agency's first NIBRS month (setting "
                + "NibrsSubmissionStartMonth) to its current month (422 nibrs.submission.start-month-unset, "
                + "nibrs.submission.month-out-of-range, nibrs.submission.future-month). The agency's ORI must be set (422 "
                + "nibrs.submission.ori-required). zeroReport asks for a zero report if nothing happened in the month (422 "
                + "nibrs.submission.zero-report-not-allowed when the month has a report). include adds reports the last preparation "
                + $"listed rather than took, each by its kind (Incident, Arrest, Citation) and id, at most {NibrsSubmission.MaxIncludedReports}; "
                + "includeRejectedFrom adds every rejected report of an earlier sent submission (422 nibrs.submission.include-from-not-sent "
                + "otherwise). Refused while another is being prepared (422 nibrs.submission.in-progress) or a prepared one's file was "
                + "downloaded and never recorded as sent (422 nibrs.submission.unsent-file-downloaded: record it sent, or discard it "
                + "confirming it was not uploaded); a prepared one never downloaded, and a failed one of the same month, are discarded "
                + "by it. The answer is the id at once: GET /nibrs/submissions/{id} says Preparing until the build ends, then Prepared "
                + "or Failed with failureReason.");

        submissions.MapGet("/{id:guid}", GetAsync).Produces<NibrsSubmissionDto>()
            .WithSummary("One NIBRS submission: status, counts, why it failed, when it was prepared, downloaded and sent")
            .WithDescription("Needs nibrs.report. itemsShown is how many of its items GET .../items lists for you, itemsNotShown how many "
                + "others it holds (reports whose record you may not read or your scope does not reach), never which. Never the file "
                + "or a report's projection. responses lists the response files loaded for it in the order loaded, removed ones "
                + "marked, with what each is and how many of its lines matched, never their text (GET .../responses/{responseId} "
                + "downloads one, under nibrs.submit).");

        submissions.MapGet("/{id:guid}/items", ItemsAsync).Produces<PagedResult<NibrsSubmissionItemDto>>()
            .WithSummary("A submission's items you may see, in the file's order: what each does, why it is held, and the state's results")
            .WithDescription("Needs nibrs.report. Lists only items whose record you may read and your nibrs.report scope reaches, and the "
                + "zero report. filter is Written, Held or Listed (held for you to add: rejected and unchanged, or deleted at the state "
                + "and reportable again); outcome lists one outcome only (None, Pending, Accepted, AcceptedWithWarnings, Rejected, "
                + "Withdrawn, Resolved). The held rules and reasons, and the state's results, are reduced as the check's findings are: "
                + "those about an arrestee only for a reader who may open every arrest and citation behind the report, those about "
                + "property only with property.read; resultsWithheld gives one neutral line for each kind withheld. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");

        submissions.MapGet("/{id:guid}/results", ResultsAsync).Produces<NibrsSubmissionResultsDto>()
            .WithSummary("The lines of the submission's responses that matched none of its reports, as the state wrote them")
            .WithDescription(Submit + "unmatched must be true (400 otherwise): a report's own results are on its item. A line is unmatched "
                + "when its number is no report's of this submission, more than one report's, or none; each says which response and "
                + "line it came from, by response then line. Audited as a list naming the submission and every record the listed "
                + "lines may be about, as the response's download is; refused (422 nibrs.submission.too-many-records) when that is "
                + "more than one list's audit can name: download the response instead. "
                + $"pageSize defaults to {ListPaging.DefaultPageSize}; over {ListPaging.MaxPageSize} is a 400.");

        submissions.MapGet("/{id:guid}/file", FileAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), PlainText)
            .WithSummary("The submission's file, byte for byte as prepared, for you to upload in the state program's portal")
            .WithDescription(Submit + "An attachment, text/plain (ASCII, lines ended by CR LF). The first download is recorded (from then on "
                + "the file may be at the state, so preparing again needs it recorded sent or discarded). Audited as an export naming "
                + "every record the file draws from, juvenile and restricted ones included; refused (422 nibrs.submission.too-many-records) "
                + "when that is more than one export's audit can name. A submission not prepared, or with no file because every report "
                + "is held, is a 422 (nibrs.submission.wrong-status, nibrs.submission.no-file), and so is one not sent yet that holds a "
                + "report which can no longer be sent (nibrs.submission.not-sendable: discard it and prepare the month again).");

        submissions.MapPost("/{id:guid}/discard", DiscardAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Discard a prepared or failed submission that was never sent: its reports are due again")
            .WithDescription(Submit + "A prepared one whose file was downloaded needs notUploaded true, confirming it was not uploaded to the "
                + "state (422 nibrs.submission.unsent-file-downloaded otherwise). One being prepared, sent, withdrawn, closed or discarded is a 422 "
                + "nibrs.submission.wrong-status. The body may be left out.");

        submissions.MapPost("/{id:guid}/sent", SentAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that you sent the prepared file to the state program")
            .WithDescription(Submit + "sentOn is the agency's date it was sent: required, not after today (400), nor before the month it "
                + "reports or the date it was prepared (422 nibrs.submission.sent-before-month, nibrs.submission.sent-before-prepared). "
                + $"stateReference, the state's batch reference, is optional, at most {NibrsSubmission.StateReferenceMaxLength} characters. "
                + "Only a prepared submission with a file (422 nibrs.submission.wrong-status, nibrs.submission.nothing-to-send), and not "
                + "one never downloaded that holds a report which can no longer be sent (422 nibrs.submission.not-sendable). The "
                + "submission is then fixed, and every report written in it waits for its outcome.");

        submissions.MapPost("/{id:guid}/withdrawal", WithdrawAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Withdraw a sent submission the state never received or processed: its reports are due again")
            .WithDescription(Submit + "Only a sent submission (422 nibrs.submission.wrong-status), while no response is loaded and no outcome "
                + "has reached a report (422 nibrs.submission.has-outcomes: remove a response loaded by mistake first). An outcome "
                + "recorded by hand goes with it.");

        submissions.MapPost("/{id:guid}/responses", LoadResponseAsync)
            .Accepts<IFormFile>(PlainText)
            .WithMetadata(new RequestSizeLimitAttribute(LoadNibrsSubmissionResponseValidator.MaxBytes))
            .Produces<NibrsSubmissionResponseLoadedDto>()
            .WithSummary("Load a response file the state returned for a sent submission, and record what it says")
            .WithDescription(Submit + "The request body is the file itself, sent as text/plain (another Content-Type is a 415), at most "
                + $"{LoadNibrsSubmissionResponseValidator.MaxBytes / (1024 * 1024)} MB (400 under errors.Content; the server may refuse "
                + "a larger body with a 413 before reading it), and not empty (400). fileName is the file's name, required, up to "
                + $"{NibrsSubmissionFileContent.FileNameMaxLength} characters with no folder, quote or control character (400 or 422 "
                + "nibrs.submission.file-name). receivedOn is the agency's date the state answered (today when left out; not after "
                + "today, nor before the file was sent). The FBI's Error Data Set or Warning Data Set is read and matched; a file in "
                + "neither format is kept as Other, matches nothing (whyOther says why), and you record outcomes by hand. A file not "
                + "this submission's is refused whole and nothing recorded (422 nibrs.submission.response-mismatch); one that also "
                + "fits another sent, closed or withdrawn submission of the same month is refused (422 nibrs.submission.response-ambiguous) "
                + "until you send it again with thisSubmissionConfirmed true; one already loaded is a 422 nibrs.submission.response-loaded. "
                + "Only a sent or closed submission (422 nibrs.submission.wrong-status). The answer counts what was matched, rejected "
                + $"and warned, and lists up to {LoadNibrsSubmissionResponseHandler.MaxUnmatchedListed} unmatched lines (all of them "
                + "at GET .../results?unmatched=true).");

        submissions.MapGet("/{id:guid}/responses/{responseId:guid}", ResponseFileAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), PlainText)
            .WithSummary("A response file as loaded, byte for byte as the state returned it")
            .WithDescription(Submit + "An attachment, text/plain, under the name it was loaded with; a removed response too. Audited as an "
                + "export naming the submission and every record its lines may be about (a removed response, a file in neither of the "
                + "FBI's formats, or one with a line naming neither a line nor a report: every written report's); refused (422 "
                + "nibrs.submission.too-many-records) when that is more than one export's audit can name.");

        submissions.MapDelete("/{id:guid}/responses/{responseId:guid}", RemoveResponseAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Remove a response loaded by mistake, latest first: the outcomes it set go back to pending")
            .WithDescription(Submit + "Only the latest response not removed (422 nibrs.submission.response-not-latest), while none of its "
                + "outcomes has reached a report (422 nibrs.submission.response-reached-reports), and not once a report it would put "
                + "back to pending was sent again in another submission (422 nibrs.submission.response-superseded). A removed one is a "
                + "422 nibrs.submission.response-removed. The file is kept, marked removed, and can be loaded again.");

        submissions.MapPost("/{id:guid}/acceptance", AcceptRestAsync).Produces<NibrsRemainingAcceptedDto>()
            .WithSummary("Accept every written report still pending with no error, once the state's Error Data Set with its ending record is loaded")
            .WithDescription(Submit + "acceptedOn is the agency's date the state accepted them (today when left out; not after today, nor "
                + "before the file was sent). Needs a loaded Error Data Set with its ending record (422 nibrs.submission.no-ending-record); "
                + "for the Texas format, nothingElseReported true, confirming DPS reported nothing else (422 "
                + "nibrs.submission.confirm-nothing-else). Refused while a loaded error names neither a line nor a report (422 "
                + "nibrs.submission.unmatched-errors). A report a warning names is accepted with warnings; a replacement left for you "
                + "and a report carrying an unmatched error's number stay pending (leftPendingCount). The body may be left out.");

        submissions.MapPut("/{id:guid}/items/{itemId:guid}/outcome", OutcomeAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record one written report's outcome by hand: accepted, accepted with warnings, rejected with the state's errors, or a rejection resolved")
            .WithDescription(Submit + "outcome is required: Accepted, AcceptedWithWarnings, Rejected or Resolved (400 otherwise). errors, "
                + $"the state's error numbers (letters, digits and hyphens, such as 056 or T-840), at least one for a rejection, at most "
                + $"{RecordNibrsSubmissionOutcomeValidator.MaxErrors}. answeredOn is the agency's date the state answered (today when left out). "
                + "Only a sent or closed submission's written reports (422 nibrs.submission.wrong-status, checked first, then "
                + "nibrs.submission.item-held); an item not in it is a 404. An outcome already recorded is a 422 nibrs.submission.outcome-recorded, except the same again.");

        submissions.MapPost("/{id:guid}/items/{itemId:guid}/state-copy", StateCopyAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Record that the state holds a copy of a first report it refused as a duplicate (errors 056 or 759)")
            .WithDescription(Submit + "Only a rejected first report whose errors include 056 or 759 (422 nibrs.submission.not-duplicate), not "
                + "one rejected after the state accepted it (422 nibrs.report.copy-on-file). The next submission then replaces the "
                + "state's copy. receivedOn is the agency's date the state's answer was received (today when left out). Only a sent or "
                + "closed submission (422 nibrs.submission.wrong-status, checked first); an item not in it is a 404. The body may be left out.");

        return submissions;
    }

    /// <summary>
    /// The submission enumerations as strings over HTTP only (the API skill, "Enums"): they reach the API first here, and the
    /// audit trail and the outbox keep their numbers.
    /// </summary>
    public static void AddJsonConverters(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<NibrsSubmissionStatus>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsSubmissionFormat>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsSubmissionAction>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsSubmissionOutcome>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsOutcomeSource>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsSubmissionResultKind>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsSubmissionResponseKind>());
        options.Converters.Add(new JsonStringEnumConverter<NibrsSubmissionItemFilter>());
    }

    private static Task<NibrsDueCountsDto> DueAsync([AsParameters] NibrsDueParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetNibrsDueCountsQuery(parameters.Year ?? 0, parameters.Month ?? 0), ct);

    private static Task<PagedResult<NibrsSubmissionSummaryDto>> ListAsync([AsParameters] NibrsPageParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetNibrsSubmissionsQuery(parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static async Task<IResult> PrepareAsync(PrepareNibrsSubmissionRequest request, ISender sender, CancellationToken ct)
    {
        var id = await sender.Send(new PrepareNibrsSubmissionCommand(
            request.Year ?? 0, request.Month ?? 0, request.ZeroReport ?? false,
            request.Include?.Select(s => s is null ? null! : new NibrsReportSource(s.Kind, s.Id)).ToList(), request.IncludeRejectedFrom), ct);
        return TypedResults.Accepted($"{ApiRoutes.V1}/nibrs/submissions/{id}", new CreatedItemResponse(id));
    }

    private static Task<NibrsSubmissionDto> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        sender.Send(new GetNibrsSubmissionQuery(id), ct);

    private static Task<PagedResult<NibrsSubmissionItemDto>> ItemsAsync(
        Guid id, [AsParameters] NibrsSubmissionItemsParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetNibrsSubmissionItemsQuery(
            id, parameters.Filter, parameters.Outcome, parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static Task<NibrsSubmissionResultsDto> ResultsAsync(
        Guid id, [AsParameters] NibrsSubmissionResultsParameters parameters, ISender sender, CancellationToken ct) =>
        sender.Send(new GetNibrsSubmissionResultsQuery(
            id, parameters.Unmatched ?? false, parameters.Page ?? 1, parameters.PageSize ?? ListPaging.DefaultPageSize), ct);

    private static async Task<IResult> FileAsync(Guid id, ISender sender, CancellationToken ct)
    {
        var file = await sender.Send(new GetNibrsSubmissionFileQuery(id), ct);
        return TypedResults.File(file.Content, PlainText, file.FileName);
    }

    private static async Task<IResult> DiscardAsync(Guid id, DiscardNibrsSubmissionRequest? request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new DiscardNibrsSubmissionCommand(id, request?.NotUploaded ?? false), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> SentAsync(Guid id, RecordNibrsSubmissionSentRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new RecordNibrsSubmissionSentCommand(id, request.SentOn ?? default, request.StateReference), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> WithdrawAsync(Guid id, ISender sender, CancellationToken ct)
    {
        await sender.Send(new WithdrawNibrsSubmissionCommand(id), ct);
        return TypedResults.NoContent();
    }

    private static async Task<NibrsSubmissionResponseLoadedDto> LoadResponseAsync(
        Guid id, [AsParameters] LoadNibrsResponseParameters parameters, HttpRequest request, ISender sender, CancellationToken ct)
    {
        // No checks of its own (routing has already refused a Content-Type the route does not accept): the body is read,
        // then the request checks the permission first, so a refusal is audited as the request's, and its validator judges the
        // file (empty, its size, its name) and the reader its content. Reading the body before that check costs at most the
        // route's limit, as the print logo's upload does: Kestrel refuses a body over the route's RequestSizeLimit with a 413,
        // and reading at most one byte past the limit keeps the buffer bounded where that limit is not applied (the test
        // server), the validator refusing what was read.
        var content = await ReadBoundedAsync(request, LoadNibrsSubmissionResponseValidator.MaxBytes + 1, ct);
        return await sender.Send(new LoadNibrsSubmissionResponseCommand(
            id, parameters.FileName ?? string.Empty, content, parameters.ReceivedOn, parameters.ThisSubmissionConfirmed ?? false), ct);
    }

    private static async Task<IResult> ResponseFileAsync(Guid id, Guid responseId, ISender sender, CancellationToken ct)
    {
        var file = await sender.Send(new GetNibrsSubmissionResponseQuery(id, responseId), ct);
        return TypedResults.File(file.Content, PlainText, file.FileName);
    }

    private static async Task<IResult> RemoveResponseAsync(Guid id, Guid responseId, ISender sender, CancellationToken ct)
    {
        await sender.Send(new RemoveNibrsSubmissionResponseCommand(id, responseId), ct);
        return TypedResults.NoContent();
    }

    private static Task<NibrsRemainingAcceptedDto> AcceptRestAsync(
        Guid id, AcceptRemainingNibrsItemsRequest? request, ISender sender, CancellationToken ct) =>
        sender.Send(new AcceptRemainingNibrsItemsCommand(id, request?.AcceptedOn, request?.NothingElseReported ?? false), ct);

    /// <summary>
    /// An item's outcome: 204, the answer carrying nothing (the item's outcome is read again from GET .../items). An item not
    /// in the submission is a 404 (<see cref="NibrsSubmission.ItemNotFoundCode"/>, mapped in <see cref="ApiProblems"/>).
    /// </summary>
    private static async Task<IResult> OutcomeAsync(
        Guid id, Guid itemId, RecordNibrsItemOutcomeRequest request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new RecordNibrsSubmissionOutcomeCommand(id, itemId, request.Outcome, request.Errors, request.AnsweredOn), ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> StateCopyAsync(
        Guid id, Guid itemId, RecordNibrsStateCopyRequest? request, ISender sender, CancellationToken ct)
    {
        await sender.Send(new RecordNibrsStateCopyCommand(id, itemId, request?.ReceivedOn), ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Reads at most <paramref name="max"/> bytes of the body, and no more than a length it states (the server delivers no more
    /// than that), into a buffer that grows with what arrives: a length stated but never sent reserves nothing.
    /// </summary>
    internal static async Task<byte[]> ReadBoundedAsync(HttpRequest request, int max, CancellationToken ct)
    {
        var limit = request.ContentLength is { } stated && stated < max ? (int)stated : max;
        using var read = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while (read.Length < limit && (count = await request.Body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, limit - read.Length)), ct)) > 0)
            read.Write(buffer, 0, count);
        return read.ToArray();
    }
}

/// <summary>The month whose due reports are counted, as query string values.</summary>
/// <param name="Year">The year, such as 2026.</param>
/// <param name="Month">The month, 1 to 12.</param>
public sealed record NibrsDueParameters(int? Year = null, int? Month = null);

/// <summary>A page of the agency's submissions, as query string values. Every one is optional.</summary>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record NibrsPageParameters(int? Page = null, int? PageSize = null);

/// <summary>A submission's items, filtered and paged, as query string values. Every one is optional.</summary>
/// <param name="Filter">Written, Held or Listed; every item when left out.</param>
/// <param name="Outcome">Items with this outcome only.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record NibrsSubmissionItemsParameters(
    NibrsSubmissionItemFilter? Filter = null, NibrsSubmissionOutcome? Outcome = null, int? Page = null, int? PageSize = null);

/// <summary>A submission's unmatched response lines, as query string values.</summary>
/// <param name="Unmatched">Must be true: only the lines matched to no report are listed.</param>
/// <param name="Page">1-based. A page past the last returns the last page.</param>
/// <param name="PageSize">Rows per page, 1 to <see cref="ListPaging.MaxPageSize"/>.</param>
public sealed record NibrsSubmissionResultsParameters(bool? Unmatched = null, int? Page = null, int? PageSize = null);

/// <summary>A response file's name and what the clerk says of it, as query string values beside the file sent as the body.</summary>
/// <param name="FileName">The file's name, as uploaded.</param>
/// <param name="ReceivedOn">The agency's date the state answered (<c>2026-11-20</c>); today when left out.</param>
/// <param name="ThisSubmissionConfirmed">True confirms the response answers this submission, when it would fit another of the same month too.</param>
public sealed record LoadNibrsResponseParameters(string? FileName = null, DateOnly? ReceivedOn = null, bool? ThisSubmissionConfirmed = null);

/// <summary>A month asked for.</summary>
/// <param name="Year">The year, such as 2026.</param>
/// <param name="Month">The month, 1 to 12.</param>
/// <param name="ZeroReport">Write a zero report if nothing happened in the month.</param>
/// <param name="Include">Reports the last preparation listed rather than took, added by their kind and id.</param>
/// <param name="IncludeRejectedFrom">An earlier sent submission whose rejected reports are all added.</param>
public sealed record PrepareNibrsSubmissionRequest(
    int? Year, int? Month, bool? ZeroReport = null, IReadOnlyList<NibrsReportSourceRequest>? Include = null, Guid? IncludeRejectedFrom = null);

/// <summary>A report added by name: the record it is kept under. A null entry goes on to the validator, which refuses it.</summary>
/// <param name="Kind">Incident, Arrest or Citation. Required: left out, it would name another record than meant.</param>
/// <param name="Id">The record's id.</param>
public sealed record NibrsReportSourceRequest([property: JsonRequired] NibrsReportSourceKind Kind, Guid Id);

/// <summary>Discarding a submission.</summary>
/// <param name="NotUploaded">True confirms a downloaded file was not uploaded to the state.</param>
public sealed record DiscardNibrsSubmissionRequest(bool? NotUploaded = null);

/// <summary>That the file was sent to the state program.</summary>
/// <param name="SentOn">The agency's date it was sent (<c>2026-11-20</c>), not after today.</param>
/// <param name="StateReference">The state's reference for the batch, optional.</param>
public sealed record RecordNibrsSubmissionSentRequest(DateOnly? SentOn, string? StateReference = null)
{
    /// <summary>Never prints the state's reference, typed with no format check.</summary>
    public override string ToString() =>
        $"{nameof(RecordNibrsSubmissionSentRequest)} {{ SentOn = {SentOn:yyyy-MM-dd}, StateReference = {(StateReference is null ? "null" : "provided")} }}";
}

/// <summary>Accepting the rest of a submission's written reports.</summary>
/// <param name="AcceptedOn">The agency's date the state accepted them (<c>2026-11-20</c>); today when left out.</param>
/// <param name="NothingElseReported">True confirms the state reported nothing else (the Texas format needs it).</param>
public sealed record AcceptRemainingNibrsItemsRequest(DateOnly? AcceptedOn = null, bool? NothingElseReported = null);

/// <summary>One written report's outcome, recorded by hand.</summary>
/// <param name="Outcome">Accepted, AcceptedWithWarnings, Rejected or Resolved. Required.</param>
/// <param name="Errors">The state's error numbers, for a rejection.</param>
/// <param name="AnsweredOn">The agency's date the state answered (<c>2026-11-20</c>); today when left out.</param>
public sealed record RecordNibrsItemOutcomeRequest(
    [property: JsonRequired] NibrsSubmissionOutcome Outcome, IReadOnlyList<string>? Errors = null, DateOnly? AnsweredOn = null);

/// <summary>That the state holds a copy of a report it refused as a duplicate.</summary>
/// <param name="ReceivedOn">The agency's date the state's answer was received (<c>2026-11-20</c>); today when left out.</param>
public sealed record RecordNibrsStateCopyRequest(DateOnly? ReceivedOn = null);
