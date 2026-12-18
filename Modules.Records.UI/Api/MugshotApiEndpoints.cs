using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Mugshots;
using Modules.Records.Application.Mugshots.Commands.SetPrimaryMugshot;
using Modules.Records.Application.Mugshots.Commands.UnlinkMugshotFromOwner;
using Modules.Records.Application.Mugshots.Commands.UploadMugshot;
using Modules.Records.Application.Mugshots.Queries.GetMugshotsByOwner;
using Modules.Records.Application.Names.Queries.GetNameById;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.UI.Api;

/// <summary>
/// A name's and an arrest's photos over HTTP (1.25 PR 12b, slice E): the gallery, an upload, the primary photo and a
/// removal, with the same routes for both, sending the requests the classic photo gallery sent (removed in classic retirement B11b). The
/// image itself is served by <c>MugshotEndpoints</c> at each photo's <c>publicUrl</c>, under the same sign-in.
/// </summary>
/// <remarks>
/// <para>An upload is <c>multipart/form-data</c>: one <c>file</c> (JPEG, PNG or WebP, at most
/// <see cref="MugshotImages.MaxBytes"/>, whose bytes must be one of those images, stored as the type they are), <c>makePrimary</c> and
/// <c>capturedAt</c> (an instant with its offset). A larger body is refused before it is read (413 <c>too-large</c>).</para>
/// <para>Photos change under the record's write permission (<c>name.write</c>, <c>arrest.write</c>) and its own edit rules
/// (<c>MugshotOwnerRules</c>): a name's while nobody else edits it; an arrest's freely as a draft, under the editor's lock
/// afterwards, never once closed. A refusal for the lock is the lock conflict, naming the holder.</para>
/// </remarks>
internal static class MugshotApiEndpoints
{
    /// <summary>The largest upload body: the photo and the form's other fields and boundaries.</summary>
    private const long MaxUploadBodyBytes = MugshotImages.MaxBytes + 64 * 1024;

    public static RouteGroupBuilder MapMugshotApi(this RouteGroupBuilder api)
    {
        Owner(api.MapGroup("/names").WithTags("Names"), MugshotOwnerTypes.Name, "name", "jurisdiction",
            async (id, sender, ct) => await sender.Send(new GetNameByIdQuery(id), ct) is not null, NameApiEndpoints.Locked);
        Owner(api.MapGroup("/arrests").WithTags("Arrests"), MugshotOwnerTypes.Arrest, "arrest", "agency",
            async (id, sender, ct) => await sender.Send(new GetArrestByIdQuery(id), ct) is not null, ArrestApiEndpoints.Locked);
        return api;
    }

    private static void Owner(
        RouteGroupBuilder group, string ownerType, string what, string scope,
        Func<Guid, ISender, CancellationToken, Task<bool>> exists, Func<Guid, ISender, LockedRecord> locked)
    {
        group.MapGet("/{id:guid}/mugshots",
                async (Guid id, ISender sender, CancellationToken ct) =>
                    await exists(id, sender, ct)
                        ? TypedResults.Ok(await sender.Send(new GetMugshotsByOwnerQuery(ownerType, id), ct))
                        : ApiProblems.NotFound(what, scope))
            .Produces<IReadOnlyList<MugshotDto>>()
            .WithSummary($"The {what}'s photos, the primary first by display order")
            .WithDescription("Each photo's publicUrl serves the image to a signed-in user who may read the record.");

        group.MapPost("/{id:guid}/mugshots",
                async (Guid id, IFormFile file, [FromForm] bool? makePrimary, [FromForm] DateTimeOffset? capturedAt,
                    ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                {
                    if (!await exists(id, sender, ct))
                        return ApiProblems.NotFound(what, scope);
                    if (file.Length > MugshotImages.MaxBytes)
                        return ApiProblems.ForStatus(StatusCodes.Status413PayloadTooLarge);

                    using var buffer = new MemoryStream((int)file.Length);
                    await file.CopyToAsync(buffer, ct);
                    var command = new UploadMugshotCommand(
                        ownerType, id, Path.GetFileName(file.FileName), file.ContentType ?? string.Empty, buffer.ToArray(),
                        makePrimary ?? false, capturedAt?.UtcDateTime);

                    var mugshotId = Guid.Empty;
                    if (await WriteAsync(async c => mugshotId = await sender.Send(command, c), locked(id, sender), what, scope, sender, users, user, ct) is { } refused)
                        return refused;

                    var gallery = await ApiRecordWrites.ReadBackAsync(() => sender.Send(new GetMugshotsByOwnerQuery(ownerType, id), ct));
                    return TypedResults.Created(gallery?.FirstOrDefault(m => m.Id == mugshotId)?.PublicUrl, new MugshotUploadResponse(mugshotId, gallery));
                })
            .Produces<MugshotUploadResponse>(StatusCodes.Status201Created)
            .WithMetadata(new RequestSizeLimitAttribute(MaxUploadBodyBytes))
            // The group's ApiAntiforgeryFilter checks the token, as on every other route, and answers its antiforgery
            // problem. Left on, the framework's own check for a form-bound endpoint refused a missing token first, as a
            // bad request a client would not know to fetch a new token for (1.25 PR 12b review).
            .DisableAntiforgery()
            .WithSummary($"Upload a photo of the {what}")
            .WithDescription("multipart/form-data with one file (JPEG, PNG or WebP, at most 5 MB; stored as the type its bytes are), makePrimary "
                + "and capturedAt (an instant with its offset; now when left out). The first photo is the primary one. Answers the new photo's id "
                + "and the gallery read back. Needs the record's write permission (name.write or arrest.write).");

        group.MapPost("/{id:guid}/mugshots/{mugshotId:guid}/primary",
                (Guid id, Guid mugshotId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                    PhotoAsync(new SetPrimaryMugshotCommand(mugshotId, ownerType, id), locked(id, sender), what, scope, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary($"Make a photo the {what}'s primary one");

        group.MapDelete("/{id:guid}/mugshots/{mugshotId:guid}",
                (Guid id, Guid mugshotId, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
                    PhotoAsync(new UnlinkMugshotFromOwnerCommand(mugshotId, ownerType, id), locked(id, sender), what, scope, sender, users, user, ct))
            .Produces(StatusCodes.Status204NoContent)
            .WithSummary($"Remove a photo from the {what}")
            .WithDescription("Another photo becomes the primary one if this was. A photo on no other record is deleted.");
    }

    private static async Task<IResult> PhotoAsync(
        IRequest command, LockedRecord record, string what, string scope, ISender sender, IUserLookupService users, ClaimsPrincipal user,
        CancellationToken ct) =>
        await WriteAsync(c => sender.Send(command, c), record, what, scope, sender, users, user, ct) ?? TypedResults.NoContent();

    /// <summary>Runs a write; null when it went through, else the answer for its refusal.</summary>
    private static async Task<IResult?> WriteAsync(
        Func<CancellationToken, Task> write, LockedRecord record, string what, string scope, ISender sender, IUserLookupService users,
        ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await write(ct);
            return null;
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await ApiRecordWrites.LockConflictAsync(ex, record, sender, users, user, ct);
        }
        // The handlers' refusals of a record or photo that is not there (two words, which the classifier's
        // "Name record not found." pattern does not read as a record).
        catch (InvalidOperationException ex) when (ex.Message is MugshotLinkNotFound or OwnerNotFound)
        {
            return ex.Message == MugshotLinkNotFound ? ApiProblems.NotFound($"photo on this {what}", scope) : ApiProblems.NotFound(what, scope);
        }
    }

    private const string MugshotLinkNotFound = "Mugshot link not found.";
    private const string OwnerNotFound = "The selected record could not be found for mugshot linking.";
}

/// <summary>The new photo's id, and the gallery read back (null for a role that may add photos but not read them).</summary>
public sealed record MugshotUploadResponse(Guid MugshotId, IReadOnlyList<MugshotDto>? Mugshots);
