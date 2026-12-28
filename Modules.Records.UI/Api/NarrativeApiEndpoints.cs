using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Narratives.Commands.RenewNarrativeLock;
using Modules.Records.Application.Narratives.Commands.RestoreNarrative;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativeById;

namespace Modules.Records.UI.Api;

/// <summary>
/// One narrative over HTTP: read, edit its title, text and kind under its own lock, delete and restore. A narrative is
/// listed and added through the record it belongs to (<c>/api/v1/incidents/{id}/narratives</c>); these routes are for
/// the narrative itself. Each endpoint sends the MediatR request the narrative editor sends (see
/// <c>NarrativeService</c>), so permissions, validation, the closed-report rules and lock ownership are the server's.
/// </summary>
/// <remarks>
/// A narrative is visible to an agency that can see a record it belongs to (<c>AgencyRecordAccess</c>): another
/// agency's narrative is a 404. Editing follows the page: lock, save (renewing while it takes longer than the
/// agency's lock timeout), release.
/// </remarks>
public static class NarrativeApiEndpoints
{
    public static RouteGroupBuilder MapNarrativeApi(this RouteGroupBuilder api)
    {
        var narratives = api.MapGroup("/narratives").WithTags("Narratives");

        narratives.MapGet("/{id:guid}", GetAsync).Produces<NarrativeDto>()
            .WithSummary("One narrative");
        narratives.MapPut("/{id:guid}", SaveAsync).Produces<NarrativeDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Save the narrative's title and text, and its kind where asked (requires the lock while someone else may hold it)")
            .WithDescription("Replaces the title and the text. The title is required; text left out is cleared. The kind changes only "
                + "where changeKind is true: to kindId, an active item of the agency's Narrative Kind list, or to none. A kind that is "
                + "not offered is a 400 validation naming KindId.");
        narratives.MapDelete("/{id:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Delete the narrative (it can be restored)");
        narratives.MapPost("/{id:guid}/restore", RestoreAsync).Produces<NarrativeDto>().Produces(StatusCodes.Status204NoContent)
            .WithSummary("Restore a deleted narrative");

        narratives.MapGet("/{id:guid}/lock", GetLockAsync).Produces<RecordLockResponse>()
            .WithSummary("The narrative's edit lock as it stands, without taking it")
            .WithDescription("Who holds a live lock, whether you may take it over now, and who took your own lock over while they still hold it: the lock refusal's answers, read without taking, renewing or changing anything.");
        narratives.MapPost("/{id:guid}/lock", AcquireLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Acquire the narrative's edit lock");
        narratives.MapPost("/{id:guid}/lock/renew", RenewLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Renew the edit lock you hold");
        narratives.MapDelete("/{id:guid}/lock", ReleaseLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Release the edit lock you hold");
        narratives.MapPost("/{id:guid}/lock/take-over", TakeOverLockAsync).Produces(StatusCodes.Status204NoContent)
            .WithSummary("Take over another user's live lock on the narrative, with the reason")
            .WithDescription("Allowed where the agency's lock takeover setting includes one of your roles and you may edit records.");

        return narratives;
    }

    private static async Task<IResult> GetAsync(Guid id, ISender sender, CancellationToken ct) =>
        await sender.Send(new GetNarrativeByIdQuery(id), ct) is { } narrative
            ? TypedResults.Ok(narrative)
            : ApiProblems.NotFound("narrative");

    private static Task<IResult> SaveAsync(Guid id, UpdateNarrativeRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(
            new UpdateNarrativeContentCommand(
                id, request.Title ?? string.Empty, request.Content ?? string.Empty, request.ExpectedVersion, request.KindId, request.ChangeKind),
            id, sender, users, user, ct);

    private static Task<IResult> RestoreAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ChangeAsync(new RestoreNarrativeCommand(id), id, sender, users, user, ct);

    private static Task<IResult> DeleteAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new SoftDeleteNarrativeCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> AcquireLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new AcquireNarrativeLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> RenewLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new RenewNarrativeLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> ReleaseLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new ReleaseNarrativeLockCommand(id), Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> GetLockAsync(Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.LockStatusAsync(Locked(id, sender), sender, users, user, ct);

    private static Task<IResult> TakeOverLockAsync(Guid id, TakeOverRequest request, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.SendAsync(new TakeOverNarrativeLockCommand(id, request.Reason ?? string.Empty, request.ExpectedHolderUserId), Locked(id, sender), sender, users, user, ct);

    /// <summary>A change, then the narrative read back (204 for a role that may change narratives but not read them).</summary>
    private static Task<IResult> ChangeAsync(IRequest command, Guid id, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct) =>
        ApiRecordWrites.ChangeAsync(command, Locked(id, sender), c => sender.Send(new GetNarrativeByIdQuery(id), c), sender, users, user, ct);

    /// <summary>The narrative's lock as its read reports it, for a lock refusal (also supplement review submit).</summary>
    internal static LockedRecord Locked(Guid id, ISender sender) => new(LockableRecord.Narrative, id, async ct =>
        await sender.Send(new GetNarrativeByIdQuery(id), ct) is { } narrative
            ? new LockState(narrative.IsLocked, narrative.LockedByUserId)
            : null);
}
