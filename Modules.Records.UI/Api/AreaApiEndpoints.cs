using System.Globalization;
using MediatR;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Attachments;
using Modules.Records.Application.Geofile;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Areas;

namespace Modules.Records.UI.Api;

/// <summary>
/// The agency's beats, districts and other areas over HTTP (roadmap 1.12, D14 to D16): its layers, the versions of each layer's boundaries, and
/// loading, putting in force and deleting one. Reading takes <c>location.read</c>, for a filter or the map; every change takes
/// <c>admin.geofile</c>. Each endpoint sends one MediatR request and decides nothing: the agency is the caller's own (the query filter), so
/// another agency's layer is a 404.
/// </summary>
public static class AreaApiEndpoints
{
    private const string Reads = "Needs location.read. Another agency's layer is a 404. ";

    private const string Changes = "Needs admin.geofile. Another agency's layer is a 404. ";

    private static readonly string LayerRules = $"kind is one of {string.Join(", ", AreaLayerKinds.All)}. name is "
        + "1 to 100 characters on one line; one the agency has already, case and spacing ignored, is a 422 area-layer.name-taken. parentLayerId is the "
        + "layer whose areas hold this one's (beats within districts), never this one or one within it (422 area-layer.parent). usableInPublicOutputs "
        + "says whether statistics the agency publishes may be broken down by it. ";

    public static RouteGroupBuilder MapAreaApi(this RouteGroupBuilder api)
    {
        var uploads = ((IEndpointRouteBuilder)api).ServiceProvider.GetRequiredService<IOptions<AttachmentUploadOptions>>().Value;
        var layers = api.MapGroup("/area-layers").WithTags("Area layers");

        layers.MapGet("/", (ISender sender, CancellationToken ct) => sender.Send(new GetAreaLayersQuery(), ct))
            .Produces<IReadOnlyList<AreaLayerDto>>()
            .WithSummary("The agency's area layers, such as its beats and its districts, by name")
            .WithDescription("Needs location.read. inForceVersionId is the version in force on the agency's today; null when none is. versions counts "
                + "those put in force, drafts those that are not. version goes back with a change.");

        layers.MapPost("/", async (SaveAreaLayerRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Created((string?)null, await sender.Send(
                    new CreateAreaLayerCommand(request.Kind, request.Name, request.ParentLayerId, request.UsableInPublicOutputs), ct)))
            .Produces<AreaLayerDto>(StatusCodes.Status201Created)
            .WithSummary("Add a layer, with no boundaries yet")
            .WithDescription("Needs admin.geofile. " + LayerRules + $"At most {AreaLayer.MaxPerAgency} (422 area-layer.too-many). A layer is not deleted. Audited.");

        layers.MapPut("/{id:guid}", (Guid id, UpdateAreaLayerRequest request, ISender sender, CancellationToken ct) => sender.Send(
                new UpdateAreaLayerCommand(id, request.Kind, request.Name, request.ParentLayerId, request.UsableInPublicOutputs, request.Version), ct))
            .Produces<AreaLayerDto>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Change a layer's kind, name, place among the others and use in what is published")
            .WithDescription(Changes + LayerRules + "Its boundaries stay as they are. version is the one the change was made from: 400 without it, 409 "
                + "concurrency when somebody else changed any of these in between. Putting boundaries in force changes none of them. Audited.");

        layers.MapGet("/{id:guid}/versions", (Guid id, ISender sender, CancellationToken ct) => sender.Send(new GetAreaVersionsQuery(id), ct))
            .Produces<IReadOnlyList<AreaVersionDto>>()
            .WithSummary("A layer's boundary versions, the latest date first, drafts among them")
            .WithDescription(Reads + "The version in force on a day is the latest one put in force whose effectiveOn is not after that day. status is Draft, "
                + "Active (the one put in force with the latest date) or Superseded; one replaced by another of the same date (replacedByVersionId) is in "
                + "force on no day. farFromAgency says that its areas lie more than 100 km from the map start the agency has set; false when it has set none.");

        layers.MapPost("/{id:guid}/versions", (Guid id, HttpRequest http, ISender sender, CancellationToken ct) => ImportAsync(id, http, sender, uploads, ct))
            .Accepts<AreaVersionUploadForm>("multipart/form-data")
            .Produces<AreaImportDto>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status408RequestTimeout)
            .ProducesValidationProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithMetadata(new RequestSizeLimitAttribute(AreaFileLimits.MaxBytes + FormOverheadBytes))
            .RequireRateLimiting(AttachmentApiEndpoints.UploadConcurrencyPolicy)
            // The group's ApiAntiforgeryFilter checks the token, from the header only, before the form is read; the framework's own would
            // read the form for one.
            .DisableAntiforgery()
            .WithSummary("Load a boundary file as a draft version of the layer")
            .WithDescription(Changes + "multipart/form-data: file, format (GeoJson or AddressRanges), effectiveOn (the first day it applies, as 2026-01-31) and, for "
                + "GeoJson, codeProperty, nameProperty and parentCodeProperty, the names of the properties that hold an area's code, its name and the "
                + "code of the area above it. GeoJson is a FeatureCollection of polygons in longitude and latitude (WGS 84). AddressRanges is CSV with the "
                + "columns StreetName, FromNumber, ToNumber, Side (Odd, Even or Both), AreaCode and City or Zip, and optionally PreDirection, StreetType, "
                + "PostDirection, AreaName and ParentCode; a column of another name is refused. "
                + string.Create(CultureInfo.InvariantCulture, $"At most {AreaFileLimits.MaxMegabytes} MB, {AreaFileLimits.MaxAreas:N0} areas, {AreaFileLimits.MaxVertices:N0} points and {AreaFileLimits.MaxAddressRanges:N0} address ranges. ")
                + $"200 with the draft and what was left out of it, by feature or line (the first {AreaFileLimits.MaxProblemsListed}); 422 area.import-refused, with problems, when nothing "
                + "of the file could be loaded; 413 for a file over the limit. Nothing is in force until the draft is activated. The demo takes no file "
                + $"(422 area.import-demo). A layer keeps at most {ImportAreaVersionHandler.MaxDrafts} drafts (422 area.version-too-many-drafts). Audited: a loaded file's name, size and SHA-256, and that one was refused, not why; never what it holds.");

        layers.MapGet("/{id:guid}/versions/{versionId:guid}/areas", (Guid id, Guid versionId, bool? geometry, ISender sender, CancellationToken ct) =>
                sender.Send(new GetAreasQuery(id, versionId, geometry ?? false), ct))
            .Produces<IReadOnlyList<AreaDto>>()
            .WithSummary("The areas of a version, by code")
            .WithDescription(Reads + "geometry=true adds each area's shape, a GeoJSON MultiPolygon, which for a city can be megabytes; it is null for a version loaded from "
                + "address ranges. box is the smallest rectangle around the shape.");

        layers.MapPost("/{id:guid}/versions/{versionId:guid}/activate",
                (Guid id, Guid versionId, ActivateAreaVersionRequest? request, ISender sender, CancellationToken ct) =>
                    sender.Send(new ActivateAreaVersionCommand(id, versionId, request?.ReplacesVersionId), ct))
            .Produces<AreaVersionDto>()
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Put a draft in force from its date")
            .WithDescription(Changes + "Any date, past or to come. It cannot be changed or deleted afterwards. When a version of the same date is in force already, "
                + "409 area.version-date-taken, until replacesVersionId names it: it is then in force on no day; 409 "
                + "area.version-replaces when it names any other. A version that is not a draft is a 409 area.version-not-draft, and 409 "
                + "concurrency means that somebody else changed the layer or its versions at the same moment. Reports already written keep the areas they have: reportsToRederive says how many of those you can see a re-derive would place by this version. Audited.");

        layers.MapPost("/{id:guid}/rederive", async (Guid id, RederiveAreasRequest request, ISender sender, CancellationToken ct) =>
                TypedResults.Accepted((string?)null, await sender.Send(new RederiveAreaStampsCommand(id, request.FromDate, request.ToDate, request.Reason), ct)))
            .Produces<AreaRederiveDto>(StatusCodes.Status202Accepted)
            .WithSummary("Work out again which area the reports of some days are in, by the boundaries as they are now")
            .WithDescription(Changes + "For a mistake in a boundary file, put right by putting another version in force from a past date: that alone moves no report. "
                + "fromDate and toDate are the first and last day the reports happened, and reason, required, is up to "
                + $"{AreaStampRun.ReasonMaxLength} characters. 202: it is done in the background, within seconds for a few thousand reports, and what each "
                + "report said before is kept. reports is how many of them you can see; those you cannot are gone over too and not counted. One at a time "
                + "for a layer (422 area.rederive-waiting); 422 area.rederive-none-in-force when the layer has no boundaries in force yet. Refused in the demo "
                + "(422 area.rederive-demo). Audited, with the reason.");

        layers.MapDelete("/{id:guid}/versions/{versionId:guid}", async (Guid id, Guid versionId, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteAreaVersionCommand(id, versionId), ct);
                return TypedResults.NoContent();
            })
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Delete a draft")
            .WithDescription(Changes + "One put in force is never deleted (409 area.version-not-draft, or 409 concurrency when that happened at the same moment): load another and put that in force. Audited.");

        return layers;
    }

    /// <summary>What the form's text parts, headers and boundaries may add to the file.</summary>
    internal const int FormOverheadBytes = 64 * 1024;

    /// <summary>
    /// Reads the form, in memory (a boundary file is no secret, and is read whole anyway), and sends it. Refused before anything runs, so
    /// with no audit row: a body that is not the form, one still arriving when its time is up, and a file over the limit.
    /// </summary>
    private static async Task<IResult> ImportAsync(Guid id, HttpRequest http, ISender sender, AttachmentUploadOptions uploads, CancellationToken ct)
    {
        if (http.ContentLength > AreaFileLimits.MaxBytes + FormOverheadBytes)
            return TooLarge();
        if (!http.HasFormContentType || http.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) != true)
            return ApiProblems.InvalidUpload("Send the file and its details as multipart/form-data.");

        IFormCollection form;
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            deadline.CancelAfter(uploads.UploadTimeout);
            try
            {
                form = await http.ReadFormAsync(new FormOptions
                {
                    // Past the limit by enough that the file's own size is what refuses it.
                    MultipartBodyLengthLimit = AreaFileLimits.MaxBytes + FormOverheadBytes,
                    MemoryBufferThreshold = AreaFileLimits.MaxBytes + FormOverheadBytes,
                    ValueCountLimit = 16,
                    ValueLengthLimit = 8 * 1024,
                    MultipartHeadersCountLimit = 8,
                    MultipartHeadersLengthLimit = 4 * 1024
                }, deadline.Token);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                return ApiProblems.UploadTimedOut(uploads.UploadTimeout);
            }
            catch (BadHttpRequestException refused) when (refused.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return TooLarge();
            }
            catch (Exception error) when (error is InvalidDataException or IOException && error is not BadHttpRequestException)
            {
                return ApiProblems.InvalidUpload("The multipart body could not be read: it is malformed, or ended before its closing boundary.");
            }
        }

        if (form.Files.Count != 1 || form.Files[0] is not { Name: "file" } file)
            return ApiProblems.InvalidUpload("Send one file, in a part named file.");
        if (file.Length > AreaFileLimits.MaxBytes)
            return TooLarge();
        DateOnly? effectiveOn = null;
        if (Text(form, "effectiveOn") is { } typed)
        {
            if (!DateOnly.TryParseExact(typed, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                return ApiProblems.Invalid(nameof(ImportAreaVersionCommand.EffectiveOn), "Send the date the boundaries take effect as 2026-01-31.");
            effectiveOn = date;
        }

        var content = new byte[file.Length];
        await using (var stream = file.OpenReadStream())
            await stream.ReadExactlyAsync(content, ct);
        return TypedResults.Ok(await sender.Send(
            new ImportAreaVersionCommand(
                id, effectiveOn, Text(form, "format"), Path.GetFileName(file.FileName), content,
                Text(form, "codeProperty"), Text(form, "nameProperty"), Text(form, "parentCodeProperty")), ct));

        static string? Text(IFormCollection form, string name) =>
            form.TryGetValue(name, out var values) && !string.IsNullOrWhiteSpace(values.ToString()) ? values.ToString().Trim() : null;

        static IResult TooLarge() => ApiProblems.FileRefused(StatusCodes.Status413PayloadTooLarge, ApiProblems.TooLargeCode, "Too large",
            $"A boundary file is at most {AreaFileLimits.MaxMegabytes} MB.");
    }

    /// <summary>The days whose reports are gone over, and why.</summary>
    public sealed record RederiveAreasRequest(DateOnly? FromDate, DateOnly? ToDate, string? Reason);

    /// <summary>The body of <c>POST /area-layers</c>.</summary>
    public sealed record SaveAreaLayerRequest(string? Kind, string? Name, Guid? ParentLayerId, bool UsableInPublicOutputs = false);

    /// <summary>The body of <c>PUT /area-layers/{id}</c>: every field, whatever changed.</summary>
    public sealed record UpdateAreaLayerRequest(
        string? Kind, string? Name, Guid? ParentLayerId, [property: System.Text.Json.Serialization.JsonRequired] bool UsableInPublicOutputs, long? Version);

    /// <summary>The body of <c>POST /area-layers/{id}/versions/{versionId}/activate</c>; it may be left out.</summary>
    public sealed record ActivateAreaVersionRequest(Guid? ReplacesVersionId = null);

    /// <summary>The form of <c>POST /area-layers/{id}/versions</c>, for the OpenAPI document: the route reads it itself.</summary>
    public sealed class AreaVersionUploadForm
    {
        public required IFormFile File { get; init; }

        /// <summary>GeoJson or AddressRanges.</summary>
        public required string Format { get; init; }

        /// <summary>The first day the boundaries apply to.</summary>
        public required DateOnly EffectiveOn { get; init; }

        /// <summary>For GeoJson, the property that holds an area's code.</summary>
        public string? CodeProperty { get; init; }

        public string? NameProperty { get; init; }

        public string? ParentCodeProperty { get; init; }
    }
}
