using System.Text.Json.Serialization;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.UI.Api;

/// <summary>
/// A connection's mappings, crosswalks, unmatched list and sample over HTTP (roadmap 1G.0 PR 4; <c>Documents/specs/1G.0-interface-engine.md</c>,
/// "Mapping and crosswalks", "HTTP API"), under <c>/api/v1/interfaces/connections/{id}</c>. Each endpoint sends MediatR requests
/// and decides nothing: reading takes <c>interface.read</c>; a draft, its lines, a crosswalk answer and a sample
/// <c>interface.configure</c>; putting a mapping live <c>interface.activate</c>; opening the sample (its examples, "suggest
/// matches", the preview), answering a crosswalk and seeing a value no one has answered <c>interface.content</c> as well. Another agency's connection, or another connection's mapping, is a 404.
/// </summary>
/// <remarks>
/// The sample travels as the request's body, as it is (CSV, JSON or XML), not as a form: it is at most 1 MB, so it is read
/// into memory within that limit, with the length and the content type checked from the headers before a byte is read, and
/// it never touches the disk unencrypted. A compressed body (<c>Content-Encoding</c>) is refused.
/// </remarks>
public static class InterfaceMappingApiEndpoints
{
    public static void MapInterfaceMappingApi(this RouteGroupBuilder connections)
    {
        var connection = connections.MapGroup("/{id:guid}");

        connection.MapGet("/mappings", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetInterfaceMappingsQuery(id), ct))
            .Produces<IReadOnlyList<InterfaceMappingSummaryDto>>()
            .WithSummary("A connection's mapping versions")
            .WithDescription("Needs interface.read. Every version of each message type's mapping, newest first: at most one live, "
                + "at most one draft, the earlier and discarded ones kept.");

        connection.MapPost("/mappings", async (Guid id, CreateInterfaceMappingDraftRequest body, ISender sender, CancellationToken ct) =>
            {
                var mappingId = await sender.Send(new CreateInterfaceMappingDraftCommand(
                    id, body.MessageTypeKey ?? "", body.MessageTypeVersion, body.CopyFromMappingId), ct);
                return TypedResults.Created($"/api/v1/interfaces/connections/{id}/mappings/{mappingId}",
                    await sender.Send(new GetInterfaceMappingQuery(id, mappingId), ct));
            })
            .Produces<InterfaceMappingDto>(StatusCodes.Status201Created)
            .WithSummary("Start a draft of a connection's mapping")
            .WithDescription("Needs interface.configure. For a message type the connection's mapped connector receives: empty, or a "
                + "copy of another version (copyFromMappingId; rolling back is a copy of an earlier version, put live). Refused while "
                + "a draft of the type is open (interface.mapping.draft-open) or for a connector that is not mapped (interface.mapping.not-mapped).");

        connection.MapGet("/mappings/{mappingId:guid}", (Guid id, Guid mappingId, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceMappingQuery(id, mappingId), ct))
            .Produces<InterfaceMappingDto>()
            .WithSummary("One version of a connection's mapping, with its lines")
            .WithDescription("Needs interface.read. beforeLive lists, in plain words, what stands between a draft and going live. "
                + "fields are our fields in its message type, each with the changes that can make it; sample is the type's stored sample by "
                + "size and count (null when none is stored), never what it holds.");

        connection.MapPut("/mappings/{mappingId:guid}/lines", (Guid id, Guid mappingId, SaveInterfaceMappingLinesRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, mappingId, new SaveInterfaceMappingDraftCommand(id, mappingId, body.Lines ?? [], body.ExpectedRevision), sender, ct))
            .Produces<InterfaceMappingDto>()
            .WithSummary("Replace a draft's lines")
            .WithDescription("Needs interface.configure. Each line makes one of our fields with one change of the fixed list (copy, "
                + "combine, split, date and time, units, case and spacing, constant, crosswalk): no formula, script or expression. A "
                + "draft may be incomplete; a line that names no field of the type, or a change that cannot make its field, is refused "
                + "(interface.mapping.lines). Refused for a version that is not a draft (interface.mapping.not-draft).");

        connection.MapPost("/mappings/{mappingId:guid}/put-live", (Guid id, Guid mappingId, PutMappingLiveRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, mappingId, new PutInterfaceMappingLiveCommand(id, mappingId, body.ExpectedRevision, body.AcceptanceGoesOn ?? false), sender, ct))
            .Produces<InterfaceMappingDto>()
            .WithSummary("Put a draft live")
            .WithDescription("Needs interface.activate. The live version before it becomes an earlier one, and the sample of its message "
                + "type is deleted. Refused while incomplete (interface.mapping.incomplete), and to the person who last edited it when "
                + "the agency requires a second person (interface.second-person). acceptanceGoesOn says that the connection's automatic "
                + "acceptance goes on under the new matching; left out or false, a connection that accepts a kind of this message type "
                + "automatically stops accepting (stop reason MappingChanged) until someone starts it again, and its incoming data waits "
                + "for a person meanwhile.");

        connection.MapPost("/mappings/{mappingId:guid}/discard", (Guid id, Guid mappingId, MappingRevisionRequest body, ISender sender, CancellationToken ct) =>
                ChangeAsync(id, mappingId, new DiscardInterfaceMappingDraftCommand(id, mappingId, body.ExpectedRevision), sender, ct))
            .Produces<InterfaceMappingDto>()
            .WithSummary("Discard a draft")
            .WithDescription("Needs interface.configure. It is kept, discarded; its number is not used again.");

        connection.MapGet("/mappings/{mappingId:guid}/preview", (Guid id, Guid mappingId, ISender sender, CancellationToken ct) =>
                sender.Send(new PreviewInterfaceMappingQuery(id, mappingId), ct))
            .Produces<InterfaceMappingPreviewDto>()
            .WithSummary("Run a mapping version on the sample")
            .WithDescription("Needs interface.configure and interface.content: it shows what the sample holds. What the inbound worker "
                + "would do with a message holding the sample's items (held and why, skipped, or mapped), and 25 of its items as "
                + "mapped, those with a problem taken first. Times without an offset are read in the agency's time zone, the repeated hour at the end of daylight "
                + "saving as the first. unmatchedCodes lists the values of the whole sample no crosswalk answers, at most 500. Refused when no sample is stored (interface.sample.none).");

        connection.MapGet("/mappings/{mappingId:guid}/recent", (Guid id, Guid mappingId, ISender sender, CancellationToken ct) =>
                sender.Send(new RunInterfaceMappingOnRecentQuery(id, mappingId), ct))
            .Produces<InterfaceMappingOnRecentDto>()
            .WithSummary("Run a mapping version on the last messages that came")
            .WithDescription("Needs interface.configure, interface.content and what the message type takes to open (GET /interfaces/messages/{id}/content): 403 without, which a "
                + "version's recentRefusal says beforehand. Any version, a draft or an earlier one, on the last 100 messages of its type whose "
                + "content is kept, beside the live version (comparedWith; null when none is live, or it is the one that was run), both with today's crosswalk answers. "
                + "Nothing is applied. The counts are of messages: mapped, held and skipped by the version; same, different, heldOnlyNow and heldOnlyLive against the live "
                + "one. fields says which of our fields differ, and in how many messages. examples shows at most 25 messages with what each version makes "
                + "of them. leftOut counts the messages about a record the caller may not see: they are not run, and in no other number.");

        connection.MapPut("/samples/{messageTypeKey}/{messageTypeVersion:int}", UploadSampleAsync)
            .Accepts<byte[]>("text/csv", "text/plain", "application/json", "application/xml", "text/xml")
            .Produces<InterfaceMappingSampleSummaryDto>()
            .ProducesProblem(StatusCodes.Status408RequestTimeout)
            .ProducesValidationProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesValidationProblem(StatusCodes.Status415UnsupportedMediaType)
            .WithMetadata(new RequestSizeLimitAttribute(InterfaceFileLimits.Sample.MaxBytes + 1))
            .WithSummary("Store a sample file to map against")
            .WithDescription("Needs interface.configure. The body is the file as it is: CSV with a header row, JSON (an array of objects "
                + "or one object) or XML, UTF-8, at most 1 MB, not compressed (413 too-large, 415 unsupported-media-type), arriving within the "
                + "server's time for an upload (408 upload-timeout). It must be one "
                + "the connection's connector can read (interface.sample.unreadable: a DTD, nesting past the limit, a value over its "
                + "length, and the like). It replaces the message type's sample before it, is stored encrypted, and is deleted when a "
                + "mapping of its type goes live or after 30 days. The answer gives its size and item count only.");

        connection.MapGet("/samples/{messageTypeKey}/{messageTypeVersion:int}",
                async (Guid id, string messageTypeKey, int messageTypeVersion, ISender sender, CancellationToken ct) =>
                    await sender.Send(new GetInterfaceMappingSampleQuery(id, messageTypeKey, messageTypeVersion), ct) is { } sample
                        ? Results.Ok(sample)
                        : ApiProblems.NotFound("sample"))
            .Produces<InterfaceMappingSampleDto>()
            .WithSummary("Open a sample: its fields and \"suggest matches\"")
            .WithDescription("Needs interface.configure and interface.content. Each of the source's fields with up to three of its "
                + "values (cut to 100 characters), and the lines \"suggest matches\" offers by field names and the values' shape. "
                + "Nothing is saved. 404 when no sample is stored.");

        connection.MapGet("/crosswalks", (Guid id, bool? unmatchedOnly, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceCrosswalksQuery(id, unmatchedOnly ?? false), ct))
            .Produces<IReadOnlyList<InterfaceCrosswalkDto>>()
            .WithSummary("A connection's crosswalks")
            .WithDescription("Needs interface.read. One per code list of ours its mapped message types use: our codes, the answers a "
                + "connection may give, and each value of theirs with its answer. unmatchedOnly=true keeps the values with no answer. "
                + "A value with no answer came from a message: without interface.content it is counted, with valueHidden and no value. "
                + "Always recorded in the audit log.");

        connection.MapGet("/unmatched-codes", (Guid id, ISender sender, CancellationToken ct) =>
                sender.Send(new GetInterfaceCrosswalksQuery(id, UnmatchedOnly: true), ct))
            .Produces<IReadOnlyList<InterfaceCrosswalkDto>>()
            .WithSummary("A connection's unmatched codes")
            .WithDescription("Needs interface.read. The values a crosswalk had no answer for when a message carried them: each holds "
                + "its messages until it is answered and they are processed again. Nothing falls back to \"other\". Each value is "
                + "shown only with interface.content (valueHidden otherwise).");

        connection.MapPut("/crosswalks/{listKey}/entries", async (Guid id, string listKey, SetInterfaceCrosswalkEntryRequest body, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new SetInterfaceCrosswalkEntryCommand(id, listKey, body.TheirValue ?? "",
                    body.Disposition, body.OurValue, body.ExpectedRevision), ct);
                var lists = await sender.Send(new GetInterfaceCrosswalksQuery(id), ct);
                return lists.Single(l => l.ListKey == listKey);
            })
            .Produces<InterfaceCrosswalkDto>()
            .WithSummary("Answer a value of theirs in a crosswalk")
            .WithDescription("Needs interface.configure and interface.content (the values with no answer are content). Map to one of "
                + "our codes (ourValue), unknown, not recorded, skip the message, or back to no answer (disposition is required). A value not met yet is added answered. expectedRevision is the entry's revision as loaded, "
                + "left out for a value added: one changed meanwhile is a 409 concurrency. It takes effect for the next message processed.");
    }

    private static async Task<InterfaceMappingDto> ChangeAsync(Guid id, Guid mappingId, IRequest<long> change, ISender sender, CancellationToken ct)
    {
        await sender.Send(change, ct);
        return await sender.Send(new GetInterfaceMappingQuery(id, mappingId), ct);
    }

    /// <summary>The sample's body, read within the sample's limit (<see cref="InterfaceFileBody"/>), then stored.</summary>
    private static async Task<IResult> UploadSampleAsync(
        Guid id, string messageTypeKey, int messageTypeVersion, HttpRequest http, IOptions<AttachmentUploadOptions> uploads, ISender sender,
        CancellationToken ct)
    {
        var max = InterfaceFileLimits.Sample.MaxBytes;
        var (content, refused) = await InterfaceFileBody.ReadAsync(
            http, max, "sample", $"A sample is at most {max / 1024 / 1024} MB: a few items are enough to map.", uploads.Value.UploadTimeout, ct);
        return refused ?? Results.Ok(await sender.Send(new UploadInterfaceMappingSampleCommand(id, messageTypeKey, messageTypeVersion, content!), ct));
    }

    /// <summary>The engine's mapping enumerations as strings, for HTTP only.</summary>
    public static void AddJsonConverters(System.Text.Json.JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter<InterfaceMappingStatus>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceMappingChangeKind>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceDatePattern>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceUnitConversion>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceLetterCase>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceCrosswalkDisposition>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceValueState>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceMappingProblemKind>());
        options.Converters.Add(new JsonStringEnumConverter<InterfaceHeldCause>());
        options.Converters.Add(new JsonStringEnumConverter<Modules.Records.Application.Interfaces.InterfaceFieldKind>());
    }

    /// <summary>The body of <c>POST .../mappings</c>.</summary>
    public sealed record CreateInterfaceMappingDraftRequest(string? MessageTypeKey, [property: JsonRequired] int MessageTypeVersion, Guid? CopyFromMappingId);

    /// <summary>The body of <c>PUT .../mappings/{mappingId}/lines</c>: every line, replacing the draft's.</summary>
    public sealed record SaveInterfaceMappingLinesRequest(IReadOnlyList<InterfaceMappingLineDto>? Lines, [property: JsonRequired] long ExpectedRevision);

    /// <summary>The body of putting a draft live or discarding it: the revision the client loaded.</summary>
    public sealed record MappingRevisionRequest([property: JsonRequired] long ExpectedRevision);

    /// <summary>The body of putting a draft live.</summary>
    /// <param name="AcceptanceGoesOn">True when the connection's automatic acceptance goes on under the new matching.</param>
    public sealed record PutMappingLiveRequest([property: JsonRequired] long ExpectedRevision, bool? AcceptanceGoesOn);

    /// <summary>
    /// The body of <c>PUT .../crosswalks/{listKey}/entries</c>. The answer is required: one left out would otherwise put the value
    /// back to no answer, holding every message that carries it.
    /// </summary>
    public sealed record SetInterfaceCrosswalkEntryRequest(
        string? TheirValue, [property: JsonRequired] InterfaceCrosswalkDisposition Disposition, string? OurValue, long? ExpectedRevision);
}
