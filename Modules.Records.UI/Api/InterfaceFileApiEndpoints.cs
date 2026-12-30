using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Interfaces.Acceptance;
using Modules.Records.Application.Interfaces.Files;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// Files uploaded to a connection (roadmap 1G.0 PR 5a, "Inbound, step by step"): the daily import to a live connection
/// (<c>interface.review</c>), a file for one in test (<c>interface.configure</c>), what became of an upload, and the breaks in a
/// dispatch system's own numbering. An upload is stored and answered at once (202); the engine's worker then takes each item.
/// </summary>
public static class InterfaceFileApiEndpoints
{
    /// <summary>The most any import may send; a connector's own limit is checked with the file.</summary>
    private const int MaxBytes = InterfaceMessage.MaxContentBytes;

    private const string FileRules = "The body is the file as it is: CSV with a header row, JSON (an array of objects or one object) or "
        + "XML, UTF-8, at most 8 MB, not compressed (413 too-large, 415 unsupported-media-type), arriving within the server's time "
        + "for an upload (408 upload-timeout). The whole file is read and checked "
        + "before anything of it is stored: one that cannot be read is refused whole (interface.file.unreadable), with no item kept, and so is one whose items come to more than 32 MB once each is stored with its fields' names "
        + "(interface.file.size). "
        + "202 with the batch: the items are processed one by one, and the Location says how far that has come. ";

    public static void MapInterfaceFileApi(this RouteGroupBuilder interfaces, RouteGroupBuilder connections)
    {
        interfaces.MapGet("/file-connections", (ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceFileConnectionsQuery(), ct))
            .Produces<IReadOnlyList<InterfaceFileConnectionDto>>()
            .WithSummary("The live connections a file can be imported to")
            .WithDescription("Needs interface.review. The daily import's choices, with the most a file of each may hold.");

        interfaces.MapGet("/batches/{batchId:guid}", async (Guid batchId, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetInterfaceBatchQuery(batchId), ct) is { } batch ? TypedResults.Ok(batch) : ApiProblems.NotFound("batch"))
            .Produces<InterfaceBatchDto>()
            .WithSummary("What has become of an uploaded file")
            .WithDescription("Needs interface.review. How many of its items ended each way: Stored (a call added or brought up to date), "
                + "Superseded (older than what is held), Duplicate (nothing new), Skipped, Held (with the cause), Failed, Tested, or still "
                + "Waiting. finished is true once none is waiting. acceptance says what of it is accepted automatically and the count that waits to be "
                + "confirmed; null where the connection accepts nothing. Counts only: nothing an item holds.");

        interfaces.MapPost("/batches/{batchId:guid}/confirm", async (Guid batchId, ConfirmBatchCountRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new ConfirmInterfaceFileCountCommand(batchId, body.Reports, body.Corrections), ct);
                return await sender.Send(new GetInterfaceBatchQuery(batchId), ct);
            })
            .Produces<InterfaceBatchDto>()
            .WithSummary("Confirm the count of an uploaded file")
            .WithDescription("Needs interface.review. " + InterfaceAcceptanceApiEndpoints.ConfirmRules);

        interfaces.MapGet("/test-batches/{batchId:guid}", async (Guid batchId, ISender sender, CancellationToken ct) =>
                await sender.Send(new GetInterfaceTestBatchQuery(batchId), ct) is { } batch ? TypedResults.Ok(batch) : ApiProblems.NotFound("batch"))
            .Produces<InterfaceBatchDto>()
            .WithSummary("What has become of a file uploaded to a connection in test")
            .WithDescription("Needs interface.configure. As GET /interfaces/batches/{batchId}, for a test file only: a live connection's is "
                + "not found.");

        Upload(connections.MapPost("/{id:guid}/files", (Guid id, HttpRequest http, IOptions<AttachmentUploadOptions> uploads, ISender sender, CancellationToken ct) =>
                ReceiveAsync(http, content => new ImportInterfaceFileCommand(id, content), "batches", uploads, sender, ct)))
            .WithSummary("Import a file to a live connection")
            .WithDescription("Needs interface.review. " + FileRules + "The same file sent again adds no call still held, and changes "
                + "nothing a later file said. Refused for a connection that "
                + "is not live (interface.file.status) or whose connector takes no file (interface.file.connector), and for a demo visitor.");

        Upload(connections.MapPost("/{id:guid}/test-files", (Guid id, HttpRequest http, IOptions<AttachmentUploadOptions> uploads, ISender sender, CancellationToken ct) =>
                ReceiveAsync(http, content => new TestInterfaceFileCommand(id, content), "test-batches", uploads, sender, ct)))
            .WithSummary("Upload a file to a connection in test")
            .WithDescription("Needs interface.configure. " + FileRules + "Each item is mapped and ends as Tested, Held or Skipped, and adds "
                + "nothing; test messages are deleted after 7 days. Refused for a connection that is not in test (interface.file.status).");

        connections.MapGet("/{id:guid}/numbering-breaks", (Guid id, DateOnly from, DateOnly to, ISender sender, CancellationToken ct) =>
                sender.Send(new GetCallNumberingBreaksQuery(id, from, to), ct))
            .Produces<CallNumberingBreaksDto>()
            .WithSummary("Breaks in the numbering of the calls a connection sent")
            .WithDescription("Needs interface.review. For up to 31 days of the agency's calendar, by when dispatch received the calls: the "
                + "numbers missing between the lowest and highest of each series (numbers alike but for their last digits). A message held "
                + "or skipped, a dispatch center that numbers several agencies together, or a call deleted after the agency's period for calls "
                + "also leaves a break. It names no call.");
    }

    private static RouteHandlerBuilder Upload(RouteHandlerBuilder route) => route
        .Accepts<byte[]>("text/csv", "text/plain", "application/json", "application/xml", "text/xml")
        .Produces<InterfaceFileReceiptDto>(StatusCodes.Status202Accepted)
        .ProducesValidationProblem(StatusCodes.Status413PayloadTooLarge)
        .ProducesValidationProblem(StatusCodes.Status415UnsupportedMediaType)
        .ProducesProblem(StatusCodes.Status408RequestTimeout)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .WithMetadata(new RequestSizeLimitAttribute(MaxBytes + 1))
        .RequireRateLimiting(AttachmentApiEndpoints.UploadConcurrencyPolicy);

    private static async Task<IResult> ReceiveAsync(
        HttpRequest http, Func<byte[], IRequest<InterfaceFileReceiptDto>> request, string batches, IOptions<AttachmentUploadOptions> uploads, ISender sender, CancellationToken ct)
    {
        var (content, refused) = await InterfaceFileBody.ReadAsync(
            http, MaxBytes, "file", $"A file is at most {MaxBytes / 1024 / 1024} MB: send a shorter period.", uploads.Value.UploadTimeout, ct);
        if (refused is not null)
            return refused;
        var receipt = await sender.Send(request(content!), ct);
        return TypedResults.Accepted($"/api/v1/interfaces/{batches}/{receipt.BatchId}", receipt);
    }
}
