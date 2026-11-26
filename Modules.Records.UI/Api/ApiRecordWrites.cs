using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.UI.Api;

/// <summary>
/// What every record's write endpoints share: reading the record back after a write, the lock steps, and the 409
/// for a lock refusal that names the holder. The rules stay the MediatR requests'; this only shapes the answer.
/// </summary>
internal static class ApiRecordWrites
{
    /// <summary>
    /// Reads a record back after a write. Null when the caller's roles may write it but not read it (agencies edit
    /// their roles): the write stands, so the answer must still report success rather than a 403.
    /// </summary>
    public static async Task<T?> ReadBackAsync<T>(Func<Task<T>> read) where T : class?
    {
        try
        {
            return await read();
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Sends a lock command (acquire, renew, release): 204 when it succeeds, the lock conflict when the domain refuses
    /// it, and any other refusal as <see cref="ApiProblems"/> maps it.
    /// </summary>
    public static async Task<IResult> LockStepAsync(
        IRequest command, LockedRecord record, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await sender.Send(command, ct);
            return TypedResults.NoContent();
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await LockConflictAsync(ex, record, users, user, ct);
        }
    }

    /// <summary>
    /// A 409 for a lock refusal, naming the holder when someone else holds a live lock (the read reports the lock as
    /// it stands now, so an expired lock names nobody). A record the caller cannot see is still a 404.
    /// </summary>
    public static async Task<IResult> LockConflictAsync(
        DomainException refusal, LockedRecord record, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        LockState? state;
        try
        {
            state = await record.ReadLock(ct);
        }
        catch (UnauthorizedAccessException)
        {
            // May edit but not read: still the lock refusal, without the holder.
            return ApiProblems.Problem(StatusCodes.Status409Conflict, refusal.Code, "Record lock", refusal.Message);
        }

        if (state is null)
            return ApiProblems.NotFound(record.What, record.Scope);

        var me = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : Guid.Empty;
        if (state is not { IsLocked: true, LockedByUserId: { } holder } || holder == me)
            return ApiProblems.Problem(StatusCodes.Status409Conflict, refusal.Code, "Record lock", refusal.Message);

        var name = await users.GetDisplayNameAsync(holder, ct);
        return ApiProblems.Problem(StatusCodes.Status409Conflict, refusal.Code, "Record lock",
            $"{name ?? "Another user"} is editing this {record.What}. Try again when they release it.",
            new Dictionary<string, object?> { ["lockedBy"] = new LockHolderResponse(holder, name) });
    }
}

/// <summary>A record's lock as a read reports it.</summary>
internal sealed record LockState(bool IsLocked, Guid? LockedByUserId);

/// <summary>
/// The record a lock refusal is about: what to call it ("incident", "name"), how to read its lock (null when the
/// caller cannot see it), and where it is looked up ("agency", or "jurisdiction" for the shared indices).
/// </summary>
internal sealed record LockedRecord(string What, Func<CancellationToken, Task<LockState?>> ReadLock, string Scope = "agency");
