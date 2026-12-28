using Modules.Records.Application.Users.Queries.GetUserDisplayNames;
using System.Security.Claims;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Locks.CanTakeOverRecordLock;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.UI.Api;

/// <summary>
/// What every record's write endpoints share: reading the record back after a write, the lock steps, and the 409
/// for a lock refusal that names the holder. The rules stay the MediatR requests'; this only shapes the answer.
/// </summary>
internal static class ApiRecordWrites
{
    /// <summary>
    /// Codes the lock-ownership checks raise when the caller no longer holds the lock: a refusal with one of them tells a
    /// former holder whether their lock was taken over. The classic pages' lock service shared the list until the last
    /// classic record page went (classic retirement B11).
    /// </summary>
    internal static readonly IReadOnlySet<string> LockLossCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "record.lock.ownership",
        "record.lock.required",
        "record.lock.release.denied",
    };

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

        var me = CallerOf(user);
        var nameOf = Namer(sender, ct);

        if (state is { IsLocked: true, LockedByUserId: { } holder } && holder != me)
        {
            var name = await nameOf(holder);
            extensions["lockedBy"] = new LockHolderResponse(holder, name);
            extensions["canTakeOver"] = await CanTakeOverAsync(record, sender, ct);
            detail = $"{name ?? "Another user"} is editing this {record.What}. Try again when they release it.";
        }

        // The refusals a former holder meets once their lock was taken over (LockLossCodes), and, since 1.25 PR 7, the refusal to lock it again while the user who took it still holds it.
        var lockLoss = LockLossCodes.Contains(refusal.Code);
        if ((lockLoss || refusal.Code == RecordLockedCode)
            && await TakenOverAsync(record.Id, sender, nameOf, ct) is { } notice
            && (lockLoss || StillTheTakenLock(state, notice)))
        {
            var takenOver = notice.Response;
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

    /// <summary>
    /// The record's lock as it stands, for <c>GET /{id}/lock</c> (1.25 PR 7): read through the record's own read, as the
    /// lock refusal reads it, with the same holder, <c>canTakeOver</c> and <c>takenOver</c>. Nothing is taken, renewed
    /// or written. A record the caller cannot see is a 404; one their roles may not read, the read's 403.
    /// </summary>
    public static async Task<IResult> LockStatusAsync(
        LockedRecord record, ISender sender, IUserLookupService users, ClaimsPrincipal user, CancellationToken ct)
    {
        var state = await record.ReadLock(ct);
        if (state is null)
            return ApiProblems.NotFound(record.What, record.Scope);

        var me = CallerOf(user);
        var nameOf = Namer(sender, ct);
        LockHolderResponse? lockedBy = null;
        var canTakeOver = false;
        if (state is { IsLocked: true, LockedByUserId: { } holder })
        {
            lockedBy = new LockHolderResponse(holder, await nameOf(holder));
            canTakeOver = holder != me && await CanTakeOverAsync(record, sender, ct);
        }

        // Only while the user who took it still holds the lock they took: once it has moved on (released, taken again,
        // expired), an old takeover explains nothing.
        var takenOver = await TakenOverAsync(record.Id, sender, nameOf, ct) is { } notice && StillTheTakenLock(state, notice)
            ? notice.Response
            : null;
        return TypedResults.Ok(new RecordLockResponse(state.IsLocked, lockedBy, canTakeOver, takenOver));
    }

    /// <summary>The code of the refusal to change or lock a record another user holds a live lock on.</summary>
    private const string RecordLockedCode = "record.locked";

    /// <summary>The lock is live, held by the user who took it over, and nothing has happened to it since the takeover.</summary>
    private static bool StillTheTakenLock(LockState state, TakenOverNotice notice) =>
        notice.LockUnchangedSince && state is { IsLocked: true } && state.LockedByUserId == notice.Response.UserId;

    /// <summary>A takeover of the caller's lock, and whether the lock is still the one taken.</summary>
    private sealed record TakenOverNotice(LockTakenOverResponse Response, bool LockUnchangedSince);

    private static Guid CallerOf(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var userId) ? userId : Guid.Empty;

    /// <summary>
    /// Users are named by the request <c>GET /users/display-names</c> sends (<see cref="GetUserDisplayNamesQuery"/>): a
    /// name only, never the e-mail address, only a user in the caller's jurisdiction (the shared indices are edited
    /// across its agencies), and only for a caller with <c>records.read</c>, the permission that shows who holds a lock.
    /// Without it the holder is not named (agreed with the Permissions track after #314's review), as the takeover is
    /// not offered.
    /// </summary>
    private static Func<Guid, Task<string?>> Namer(ISender sender, CancellationToken ct) => async id =>
    {
        try
        {
            return (await sender.Send(new GetUserDisplayNamesQuery([id]), ct)).GetValueOrDefault(id);
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    };

    /// <summary>
    /// The takeover of the caller's lock on the record, if that is what refused them, with the taker named afresh (the
    /// notice's name is the audit entry's, which falls back to the e-mail address); null when the read fails, as on
    /// the page.
    /// </summary>
    private static async Task<TakenOverNotice?> TakenOverAsync(
        Guid recordId, ISender sender, Func<Guid, Task<string?>> nameOf, CancellationToken ct)
    {
        try
        {
            return await sender.Send(new GetLockTakeoverNoticeQuery(recordId), ct) is { } notice
                ? new TakenOverNotice(
                    new LockTakenOverResponse(
                        notice.TakenByUserId,
                        await nameOf(notice.TakenByUserId),
                        new DateTimeOffset(DateTime.SpecifyKind(notice.TakenAtUtc, DateTimeKind.Utc)),
                        notice.Reason),
                    notice.LockUnchangedSince)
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
    public string What => Record switch
    {
        LockableRecord.PropertyItem => "property item",
        LockableRecord.ProtectionOrder => "protection order",
        LockableRecord.FieldContact => "field contact",
        _ => Record.ToString().ToLowerInvariant(),
    };
}
