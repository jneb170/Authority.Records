using System.Security.Claims;
using System.Threading.RateLimiting;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Attachments.Commands.AddAttachment;
using Modules.Records.Application.Attachments.Commands.DownloadAttachment;
using Modules.Records.Application.Attachments.Commands.RemoveAttachment;
using Modules.Records.Application.Attachments.Commands.RestoreAttachment;
using Modules.Records.Application.Attachments.Commands.UnclearAttachmentOfProtectedNames;
using Modules.Records.Application.Attachments.Queries.GetAttachment;
using Modules.Records.Application.Attachments.Queries.GetAttachmentContent;
using Modules.Records.Application.Attachments.Queries.GetAttachmentsByOwner;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.UI.Api;

/// <summary>
/// Files on records over HTTP (roadmap 1.8, PR 5, "HTTP API"): the list and the upload under each report owner
/// (<c>/incidents</c>, <c>/arrests</c>, <c>/citations</c>, <c>/cases</c>, and since PR 4c <c>/names</c>, <c>/locations</c>,
/// <c>/property</c> and <c>/vehicles</c>), and a file's details, edit, content, download, removal, restore and clearing under
/// <c>/attachments/{id}</c>. Each route sends the MediatR request
/// of PR 4a or 4b and decides nothing itself: the owner check, the pseudonym rule, the permissions, the owner's lock and
/// lifecycle, the agency's limits and kinds, the demo's, the scan, the hash and the audit are the requests'.
/// </summary>
/// <remarks>
/// <para>The upload (D19, D20, A6) is <c>multipart/form-data</c> read as it arrives (<see cref="AttachmentUploadReader"/>):
/// the file streamed to the buffer, never held in memory, then <see cref="AddAttachmentCommand"/>. The route refuses only at
/// the transport, with no audit row: a body over the host's limit (413), an upload past <c>api-upload</c> (429
/// <c>upload-busy</c>: two at once per user, <c>Attachments:MaxConcurrentUploads</c> for the host), a body that is not the
/// form (400 <c>invalid-upload</c>), a <c>takenAt</c> without its offset (400 <c>validation</c>) and one still arriving after <c>Attachments:UploadTimeoutSeconds</c> (408
/// <c>upload-timeout</c>, so a slow client cannot hold the host's places). It reads no agency setting: the agency's size and kinds, and the demo's 2 MB, are the
/// validator's, refused with their audit row (413 <c>too-large</c>, 415 <c>attachment-kind-not-allowed</c>).</para>
/// <para>Content and download (D16, D17, A7) send the file the request checked whole before the first byte, through
/// <see cref="Sha256Stream.CopyVerifiedAsync"/>, which checks again before the last byte leaves; a failure there raises
/// the alarm (<see cref="AttachmentIntegrityAlarm"/>) and the response is aborted, so the client never holds a complete
/// wrong file. Both carry <c>no-store</c>, <c>nosniff</c>, a sandboxing policy and <c>Cross-Origin-Resource-Policy</c>; a
/// download is named by the request, never by the original file name.</para>
/// </remarks>
public static class AttachmentApiEndpoints
{
    /// <summary>The rate limiter policy of the upload routes (A6): <see cref="UploadsAtOncePerUser"/> per user, and the host's limit.</summary>
    public const string UploadConcurrencyPolicy = "api-upload";

    /// <summary>How many uploads one user may have read at once (A6): a fixed bound, as a search's.</summary>
    public const int UploadsAtOncePerUser = 2;

    /// <summary>
    /// What a served file may do in a browser that opens it as a page (D17): nothing but show itself. The host's own
    /// policy is set on HTML only, so this one stands.
    /// </summary>
    public const string FileContentSecurityPolicy = "default-src 'none'; img-src 'self'; sandbox";

    public static RouteGroupBuilder MapAttachmentApi(this RouteGroupBuilder api)
    {
        var uploads = ((IEndpointRouteBuilder)api).ServiceProvider.GetRequiredService<IOptions<AttachmentUploadOptions>>().Value;
        Owner(api, "incidents", AttachmentOwnerTypes.Incident, "incident", uploads);
        Owner(api, "arrests", AttachmentOwnerTypes.Arrest, "arrest", uploads);
        Owner(api, "citations", AttachmentOwnerTypes.Citation, "citation", uploads);
        Owner(api, "cases", AttachmentOwnerTypes.Case, "case", uploads);
        Owner(api, "names", AttachmentOwnerTypes.Name, "name", uploads);
        Owner(api, "locations", AttachmentOwnerTypes.Location, "location", uploads);
        Owner(api, "property", AttachmentOwnerTypes.Property, "property item", uploads);
        Owner(api, "vehicles", AttachmentOwnerTypes.Vehicle, "vehicle", uploads);

        var attachments = api.MapGroup("/attachments").WithTags("Attachments");

        attachments.MapGet("/{id:guid}", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetAttachmentQuery(id), ct))
            .Produces<AttachmentDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("One attachment's details, with the version to send back with a change")
            .WithDescription("Needs records.read and the record the file is on. A file you may not see, or one removed when you do not "
                + "hold records.delete, is a 404, as is one withheld because it may name a protected victim (the list shows it as withheld).");

        attachments.MapPatch("/{id:guid}", (Guid id, UpdateAttachmentRequest request, ISender sender, IUserLookupService users,
                    ClaimsPrincipal user, CancellationToken ct) =>
                ChangeAsync(id, async c => TypedResults.Ok(await sender.Send(request.ToCommand(id), c)), sender, users, user, ct))
            .Produces<AttachmentDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Change an attachment's type, title, description and taken-at (never the file)")
            .WithDescription("Replaces all four: a description or takenAt left out is cleared. expectedVersion is the version you read; "
                + "a change over a newer one is a 409 (concurrency). Needs records.write and the record's own write rules, as an upload: "
                + "an arrest or citation past draft under your edit lock (a 409 naming the holder otherwise), a closed report never.");

        attachments.MapGet("/{id:guid}/content", ContentAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), "image/jpeg", "image/png", "image/webp", "image/gif")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("An image attachment, to show inline")
            .WithDescription("JPEG, PNG, WebP and GIF only, by what the file's bytes are; any other kind is a 404 here and is downloaded "
                + "instead. Needs records.read and the record the file is on; a view of a restricted record's file is recorded as an "
                + "open of the record. Sent with Cache-Control no-store, nosniff, a sandboxing Content-Security-Policy and "
                + "Cross-Origin-Resource-Policy same-origin. The file is checked against its SHA-256 before the first byte: one that "
                + "fails is a 500 attachment-integrity with nothing of it sent, and one that fails while it is sent is cut off.");

        attachments.MapPost("/{id:guid}/download", DownloadAsync)
            .Produces(StatusCodes.Status200OK, typeof(IFormFile), "application/octet-stream", "image/jpeg", "image/png", "image/webp", "image/gif")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithSummary("Download an attachment as it was stored (a numbered output)")
            .WithDescription("Any kind. A POST with the antiforgery token: it writes an output row naming the record, with no permission "
                + "beyond reading it. Saved as {reference}-{record number}.{extension} (INC-A3-123.pdf), never the original file name; "
                + "an image a browser shows keeps its type, anything else is application/octet-stream. The headers and the SHA-256 "
                + "checks are the content route's.");

        attachments.MapDelete("/{id:guid}", (Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReasonRequest? request,
                    ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                ChangeAsync(id, async c =>
                {
                    await sender.Send(new RemoveAttachmentCommand(id, request?.Reason ?? string.Empty), c);
                    return TypedResults.NoContent();
                }, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Remove an attachment added in error, with the reason (it can be restored)")
            .WithDescription("{ \"reason\": \"...\" }, 5 to 500 characters. Needs records.delete and the record's write rules, as an "
                + "upload. The row and the file stay: a holder of records.delete still sees it with includeRemoved.");

        attachments.MapPost("/{id:guid}/restore", (Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user,
                    CancellationToken ct) =>
                ChangeAsync(id, async c =>
                {
                    await sender.Send(new RestoreAttachmentCommand(id), c);
                    return TypedResults.NoContent();
                }, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Restore a removed attachment")
            .WithDescription("Needs records.delete and the record's write rules. Refused (422 attachment-limit-reached) when the record "
                + "already holds as many attachments as the agency allows.");

        attachments.MapPost("/{id:guid}/clear-protected-names", async (Guid id,
                    [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ClearProtectedNamesRequest? request, ISender sender,
                    CancellationToken ct) =>
            {
                await sender.Send((request ?? new ClearProtectedNamesRequest(null)).ToCommand(id), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Confirm a file withheld for a protected victim neither names nor shows one")
            .WithDescription("Needs records.pseudonym covering the file's report. An incident's or a case's file only, while a victim "
                + "pseudonym is in force on its incident (mayNameProtectedVictim): users without records.pseudonym then see it, until "
                + "a pseudonym is recorded on the report after the clearance. A name's file (it stands for the victim), an arrest's, a "
                + "removed one, one with nothing to clear or already cleared are refused (422). pseudonymsRecordedUpToUtc and "
                + "expectedVersion are the file's pseudonymsRecordedUpToUtc and version as you saw them: a pseudonym recorded since "
                + "refuses the clearing (422 attachment.clear.changed), as does a change to the file (409 concurrency). "
                + "A file withheld from you is a 404. "
                + "Allowed while the report waits for review: it changes who may see the file, not the report.");

        attachments.MapPost("/{id:guid}/unclear-protected-names", async (Guid id, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReasonRequest? request, ISender sender,
                    CancellationToken ct) =>
            {
                await sender.Send(new UnclearAttachmentOfProtectedNamesCommand(id, request?.Reason ?? string.Empty), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Withdraw a file's clearance, with the reason")
            .WithDescription("{ \"reason\": \"...\" }, 5 to 500 characters. Needs records.pseudonym covering the file's report. The file is "
                + "withheld again from users without records.pseudonym wherever a pseudonym is in force on its report. A file not "
                + "cleared is refused (422).");

        return attachments;
    }

    private static void Owner(RouteGroupBuilder api, string route, string ownerType, string what, AttachmentUploadOptions uploads)
    {
        var owners = api.MapGroup($"/{route}").WithTags("Attachments");

        owners.MapGet("/{id:guid}/attachments", (Guid id, bool? includeRemoved, ISender sender, CancellationToken ct) =>
                sender.Send(new GetAttachmentsByOwnerQuery(ownerType, id, includeRemoved ?? false), ct))
            .Produces<AttachmentListDto>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary($"The {what}'s attachments, in sequence order")
            .WithDescription($"Needs records.read and the {what}; one you may not see is a 404. Your agency's files only. A file that may "
                + "name a protected victim is listed as withheld (its id, sequence, reference, type and date added; every other value "
                + "null) when your records.pseudonym does not cover its report. includeRemoved lists removed files too, for a holder of "
                + "records.delete. newFilesWithheld says that a file you add here now would be withheld from you at once: the upload "
                + "dialog says so before the file is sent.");

        owners.MapPost("/{id:guid}/attachments", (Guid id, HttpContext http, ISender sender, IAttachmentUploadBuffer buffer,
                    IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                UploadAsync(ownerType, id, http, sender, buffer, uploads, users, user, ct))
            .Accepts<AttachmentUploadForm>("multipart/form-data")
            .Produces<AttachmentDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status408RequestTimeout)
            .ProducesProblem(StatusCodes.Status409Conflict)
            // The file's own refusals carry errors keyed Upload, as a validation failure does; routing's 415 for another
            // Content-Type has none.
            .ProducesValidationProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesValidationProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithMetadata(new RequestSizeLimitAttribute(uploads.MaxUploadBytes + AttachmentUploadReader.FormOverheadBytes))
            .RequireRateLimiting(UploadConcurrencyPolicy)
            // The group's ApiAntiforgeryFilter checks the token, from the header only, before a byte of the body is read
            // (A5). The framework's own check, which would read the form for a token, is not asked for: nothing here binds a form.
            .DisableAntiforgery()
            .WithSummary($"Attach a file to the {what}")
            .WithDescription($"multipart/form-data: one file part named file and, as text, typeCode (an AttachmentType picklist code), "
                + "title (1 to 120 characters, one line), description (up to 2,000) and takenAt (an instant with its offset, not in the "
                + "future), in any order. What the file is is decided by its bytes, never its name or declared type. Needs records.write "
                + $"and the {what}'s own write rules. 201 with the attachment (shown as withheld when it may name a protected victim "
                + "and your records.pseudonym does not cover the report). Refused before anything runs, with no audit row: a body that "
                + "is not the form (400 invalid-upload), a takenAt without its offset (400 validation on TakenAtUtc), a file over "
                + $"the server's {uploads.MaxUploadMegabytes} MB (413 too-large), "
                + $"a third upload of yours at once or past the server's {uploads.MaxConcurrentUploads} (429 upload-busy), and a body "
                + $"still arriving after {uploads.UploadTimeoutSeconds} seconds (408 upload-timeout). Then, "
                + "audited: a file over the agency's limit or a demo account's (413 too-large), a kind the agency does not take (415 "
                + "attachment-kind-not-allowed), the record full (422 attachment-limit-reached), the details (400 validation), the "
                + "record's lock (409) and lifecycle (422). GET /agency/settings gives attachmentFileKinds and attachmentMaxFileMegabytes.");
    }

    private static async Task<IResult> UploadAsync(
        string ownerType, Guid id, HttpContext http, ISender sender, IAttachmentUploadBuffer buffer, AttachmentUploadOptions uploads,
        IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        // The body holds one of the host's places while it arrives, so it has a time to arrive in (A6): a client sending
        // slowly, by chance or to hold the places, is refused when it runs out, and its place freed.
        AttachmentUploadReader.Form? form;
        IResult? refusal;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            deadline.CancelAfter(uploads.UploadTimeout);
            try
            {
                (form, refusal) = await AttachmentUploadReader.ReadAsync(
                    http.Request, buffer, uploads.MaxUploadBytes, uploads.MaxUploadMegabytes, deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return ApiProblems.UploadTimedOut(uploads.UploadTimeout);
            }
        }

        if (refusal is not null)
            return refusal;

        // Disposing the upload deletes its buffered file, which the store has moved into place when it was accepted.
        await using var upload = form!.Upload;
        try
        {
            var added = await sender.Send(
                new AddAttachmentCommand(ownerType, id, upload, form.TypeCode, form.Title, form.Description, form.TakenAtUtc), ct);
            return TypedResults.Created($"{ApiRoutes.V1}/attachments/{added.Id}", added);
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex) && LockedOwner(ownerType, id, sender) is { } owner)
        {
            return await ApiRecordWrites.LockConflictAsync(ex, owner, sender, users, user, ct);
        }
    }

    private static async Task<IResult> ContentAsync(Guid id, ISender sender, AttachmentIntegrityAlarm alarm, HttpContext http, CancellationToken ct)
    {
        await using var file = await sender.Send(new GetAttachmentContentQuery(id), ct);
        return await SendAsync(http, file, nameof(GetAttachmentContentQuery), alarm, ct);
    }

    private static async Task<IResult> DownloadAsync(Guid id, ISender sender, AttachmentIntegrityAlarm alarm, HttpContext http, CancellationToken ct)
    {
        await using var file = await sender.Send(new DownloadAttachmentCommand(id), ct);
        return await SendAsync(http, file, nameof(DownloadAttachmentCommand), alarm, ct);
    }

    /// <summary>
    /// Sends a file the request served (D17), checking its bytes against its SHA-256 before the last of them leave (D16).
    /// A mismatch raises the alarm: with nothing sent yet, the answer is the integrity problem; once the response has started,
    /// it is aborted, so the client is left with a failed download, never a complete wrong file.
    /// </summary>
    private static async Task<IResult> SendAsync(
        HttpContext http, AttachmentContent file, string requestName, AttachmentIntegrityAlarm alarm, CancellationToken ct)
    {
        var response = http.Response;
        SetFileHeaders(response, file.ContentType, file.Length, file.FileName);

        try
        {
            await file.Content.CopyVerifiedAsync(response.Body, file.Length, ct);
            return Results.Empty;
        }
        catch (RecordFileIntegrityException mismatch)
        {
            await alarm.RaiseAsync(new AttachmentIntegrityFault(file.AttachmentId, file.OwnerType, file.OwnerId, file.Reference,
                file.Sha256, AttachmentFileProblem.Mismatch, mismatch.ActualSha256, requestName), mismatch);
            if (!response.HasStarted)
            {
                response.Clear();
                return ApiProblems.ForException(new AttachmentIntegrityException())!;
            }

            http.Abort();
            return Results.Empty;
        }
    }

    /// <summary>
    /// What a response says of a file it sends (D17): its type and length, never stored, never sniffed, sandboxed if a browser opens it
    /// as a page, and, where it has a name, a download saved under it.
    /// </summary>
    internal static void SetFileHeaders(HttpResponse response, string contentType, long length, string? fileName)
    {
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = contentType;
        response.ContentLength = length;
        var headers = response.Headers;
        headers.CacheControl = "no-store";
        headers.XContentTypeOptions = "nosniff";
        headers.ContentSecurityPolicy = FileContentSecurityPolicy;
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        if (fileName is not null)
        {
            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(fileName);
            headers.ContentDisposition = disposition.ToString();
        }
    }

    /// <summary>
    /// Runs a change to an attachment named by id; a refusal for the lock of its record is the lock conflict, naming the holder.
    /// The record is read only on that path (the change does not say which record the file is on).
    /// </summary>
    private static async Task<IResult> ChangeAsync(
        Guid id, Func<CancellationToken, Task<IResult>> change, ISender sender, IUserLookupService users, ClaimsPrincipal user,
        CancellationToken ct)
    {
        try
        {
            return await change(ct);
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await OwnerOfAsync(id, sender, ct) is { } owner
                ? await ApiRecordWrites.LockConflictAsync(ex, owner, sender, users, user, ct)
                : ApiProblems.Problem(StatusCodes.Status409Conflict, ex.Code, "Record lock", ex.Message);
        }
    }

    /// <summary>The lock of the record a file is on, or null when the file cannot be read or its record takes no lock.</summary>
    private static async Task<LockedRecord?> OwnerOfAsync(Guid id, ISender sender, CancellationToken ct)
    {
        try
        {
            var file = await sender.Send(new GetAttachmentQuery(id), ct);
            return LockedOwner(file.OwnerType, file.OwnerId, sender);
        }
        // Advice for the conflict, not the answer: without it the conflict is still a 409.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// The record whose lock refuses a change to its files: an arrest's or a citation's past draft (D6), an incident's for its
    /// read, and a name's, location's, property item's or vehicle's while another user holds it (PR 4c).
    /// </summary>
    private static LockedRecord? LockedOwner(string ownerType, Guid ownerId, ISender sender) => ownerType switch
    {
        AttachmentOwnerTypes.Incident => IncidentApiEndpoints.Locked(ownerId, sender),
        AttachmentOwnerTypes.Arrest => ArrestApiEndpoints.Locked(ownerId, sender),
        AttachmentOwnerTypes.Citation => CitationApiEndpoints.Locked(ownerId, sender),
        AttachmentOwnerTypes.Name => NameApiEndpoints.Locked(ownerId, sender),
        AttachmentOwnerTypes.Location => LocationApiEndpoints.Locked(ownerId, sender),
        AttachmentOwnerTypes.Property => PropertyApiEndpoints.Locked(ownerId, sender),
        AttachmentOwnerTypes.Vehicle => VehicleApiEndpoints.Locked(ownerId, sender),
        _ => null,
    };

    /// <summary>
    /// The rate limiter policy <see cref="UploadConcurrencyPolicy"/> (A6): each user's uploads at once, chained to the host's,
    /// so a third of one user's, or one past <c>Attachments:MaxConcurrentUploads</c> of everyone's, is refused at once (no
    /// queue) with <c>upload-busy</c>. Created once, with the host's limiter, by the rate limiter.
    /// </summary>
    internal sealed class UploadLimiterPolicy(IOptions<AttachmentUploadOptions> options) : IRateLimiterPolicy<string>
    {
        private readonly ConcurrencyLimiter _host = new(new ConcurrencyLimiterOptions
        {
            PermitLimit = options.Value.MaxConcurrentUploads,
            QueueLimit = 0,
        });

        /// <summary>The options' answer (<see cref="RecordsApi.RateLimitRefusal"/>), by the policy's name.</summary>
        public Func<OnRejectedContext, CancellationToken, ValueTask>? OnRejected => null;

        public RateLimitPartition<string> GetPartition(HttpContext httpContext) =>
            RateLimitPartition.Get(httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,
                _ => RateLimiter.CreateChained(
                    new ConcurrencyLimiter(new ConcurrencyLimiterOptions { PermitLimit = UploadsAtOncePerUser, QueueLimit = 0 }),
                    _host));
    }
}
