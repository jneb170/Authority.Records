using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Locks.CanTakeOverRecordLock;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.UI.Services;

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
    /// Sends a command that answers nothing (a lock step, a delete, a takeover): 204 when it succeeds, the lock
    /// conflict when the domain refuses it for the lock, and any other refusal as <see cref="ApiProblems"/> maps it.
    /// </summary>
    public static async Task<IResult> SendAsync(
        IRequest command, LockedRecord record, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            await sender.Send(command, ct);
            return TypedResults.NoContent();
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await LockConflictAsync(ex, record, sender, users, user, ct);
        }
    }

    /// <summary>
    /// Sends a command that answers something of its own (a property item's save or restore, which answer its
    /// cross-references): 200 with that answer, the lock conflict when the domain refuses it for the lock, and any
    /// other refusal as <see cref="ApiProblems"/> maps it.
    /// </summary>
    public static async Task<IResult> SendAsync<TResult>(
        IRequest<TResult> command, LockedRecord record, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        try
        {
            return TypedResults.Ok(await sender.Send(command, ct));
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await LockConflictAsync(ex, record, sender, users, user, ct);
        }
    }

    /// <summary>
    /// Sends a change to a record (a save, a lifecycle transition, a restore) and reads the record back: 200 with it,
    /// or 204 when the caller's roles may make the change but not read the record. A lock refusal is the lock
    /// conflict; any other refusal is mapped by <see cref="ApiProblems"/>.
    /// </summary>
    /// <param name="shape">What the response carries of the record read back (a name's SSN masked), if not all of it.</param>
    public static async Task<IResult> ChangeAsync<T>(
        IRequest command, LockedRecord record, Func<CancellationToken, Task<T?>> readBack,
        ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct, Func<T, T>? shape = null)
        where T : class
    {
        try
        {
            await sender.Send(command, ct);
        }
        catch (DomainException ex) when (ApiProblems.IsLockConflict(ex))
        {
            return await LockConflictAsync(ex, record, sender, users, user, ct);
        }

        return await ReadBackAsync(() => readBack(ct)) is { } changed
            ? TypedResults.Ok(shape is null ? changed : shape(changed))
            : TypedResults.NoContent();
    }

    /// <summary>
    /// A 409 for a lock refusal. It names the holder when someone else holds a live lock (the read reports the lock
    /// as it stands now, so an expired lock names nobody), with <c>canTakeOver</c>: whether the caller may take this
    /// lock over now, by every check the takeover makes (<see cref="CanTakeOverRecordLockQuery"/>: the take-over
    /// command's permission, the agency's takeover roles, the holder's agency for a shared record, the record's state). When the caller's own lock was taken over, <c>takenOver</c> says by whom, when and
    /// why (<see cref="GetLockTakeoverNoticeQuery"/>). A record the caller cannot see is still a 404.
    /// </summary>
    public static async Task<IResult> LockConflictAsync(
        DomainException refusal, LockedRecord record, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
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

        var extensions = new Dictionary<string, object?>();
        var detail = refusal.Message;

        var me = Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : Guid.Empty;
        // Users are named as GET /users/display-names names them: a name only, never the e-mail address, and only a
        // user in the caller's jurisdiction (the shared indices are edited across its agencies).
        var jurisdiction = Guid.TryParse(user.FindFirstValue("jurisdiction"), out var jurisdictionId) ? jurisdictionId : Guid.Empty;
        async Task<string?> NameOf(Guid id) => (await users.GetNamesInJurisdictionAsync([id], jurisdiction, ct)).GetValueOrDefault(id);

        if (state is { IsLocked: true, LockedByUserId: { } holder } && holder != me)
        {
            var name = await NameOf(holder);
            extensions["lockedBy"] = new LockHolderResponse(holder, name);
            extensions["canTakeOver"] = await CanTakeOverAsync(record, sender, ct);
            detail = $"{name ?? "Another user"} is editing this {record.What}. Try again when they release it.";
        }

        // The refusals a former holder meets once their lock was taken over: the page's list, so both say the same.
        if (RecordLockService.LockLossCodes.Contains(refusal.Code) && await TakenOverAsync(record.Id, sender, ct) is { } notice)
        {
            // The notice's name is the audit entry's, which falls back to the e-mail address; name the user afresh.
            var takenOver = notice with { DisplayName = await NameOf(notice.UserId) };
            extensions["takenOver"] = takenOver;
            detail = $"{takenOver.DisplayName ?? "Another user"} took over your lock on this {record.What}. " +
                $"Reason: \"{takenOver.Reason.TrimEnd('.')}\". Changes you made since your last save were not saved.";
        }

        return ApiProblems.Problem(StatusCodes.Status409Conflict, refusal.Code, "Record lock", detail, extensions);
    }

    /// <summary>
    /// Advice for showing a takeover button: the server's whole answer for this caller and this record
    /// (<see cref="CanTakeOverRecordLockQuery"/>, the checks the takeover runs); false when the caller cannot even ask.
    /// </summary>
    private static async Task<bool> CanTakeOverAsync(LockedRecord record, ISender sender, CancellationToken ct)
    {
        try
        {
            return await sender.Send(new CanTakeOverRecordLockQuery(record.Record, record.Id), ct);
        }
        // Advice, not the answer: the lock refusal is, so a failure to work out the advice says no rather than turn
        // the 409 into a 500, as the takeover notice's read does.
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>The takeover of the caller's lock on the record, if that is what refused them; null when the read fails, as on the page.</summary>
    private static async Task<LockTakenOverResponse?> TakenOverAsync(Guid recordId, ISender sender, CancellationToken ct)
    {
        try
        {
            return await sender.Send(new GetLockTakeoverNoticeQuery(recordId), ct) is { } notice
                ? new LockTakenOverResponse(
                    notice.TakenByUserId,
                    notice.TakenByName,
                    new DateTimeOffset(DateTime.SpecifyKind(notice.TakenAtUtc, DateTimeKind.Utc)),
                    notice.Reason)
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null; // the refusal itself still says the lock is gone
        }
    }
}

/// <summary>A record's lock as a read reports it.</summary>
internal sealed record LockState(bool IsLocked, Guid? LockedByUserId);

/// <summary>
/// The record a lock refusal is about: what to call it ("incident", "name"), its id, how to read its lock (null when
/// the caller cannot see it), and where it is looked up ("agency", or "jurisdiction" for the shared indices).
/// </summary>
internal sealed record LockedRecord(LockableRecord Record, Guid Id, Func<CancellationToken, Task<LockState?>> ReadLock, string Scope = "agency")
{
    /// <summary>The record type as the problem details name it ("incident", "name").</summary>
    public string What => Record == LockableRecord.PropertyItem ? "property item" : Record.ToString().ToLowerInvariant();
}
