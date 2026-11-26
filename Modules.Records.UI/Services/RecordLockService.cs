using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;
using Modules.Records.Application.Citations.Commands.TakeOverCitationLock;
using Modules.Records.Application.Common.Locks.CanTakeOverLocks;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Application.Locations.Commands.TakeOverLocationLock;
using Modules.Records.Application.Names.Commands.TakeOverNameLock;
using Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.UI.Services;

/// <summary>The record types whose lock can be taken over (issue #127).</summary>
public enum LockableRecord
{
    Incident,
    Arrest,
    Citation,
    Name,
    Location,
    Narrative,
}

/// <summary>
/// Lock takeover for the record pages (issue #127): whether the viewer may take over a lock, the
/// takeover itself, and the message a former holder sees when their save, renew or release is
/// refused because their lock was taken over.
/// </summary>
public interface IRecordLockService
{
    /// <summary>
    /// True when the viewer may take over a lock on a <paramref name="type"/> record: the agency's LockTakeoverRoles
    /// setting includes one of their roles, and their roles in the agency hold the permission the takeover command
    /// requires (they edit that kind of record).
    /// </summary>
    Task<bool> CanTakeOverAsync(LockableRecord type);

    /// <summary>Takes over another user's live lock on the record, with the reason the viewer typed.</summary>
    Task TakeOverAsync(LockableRecord type, Guid id, string reason);

    /// <summary>
    /// When <paramref name="error"/> is a lock refusal and the viewer's lock on the record was taken
    /// over, a message saying by whom, when and why. Null otherwise, so the caller shows its own message.
    /// </summary>
    Task<string?> DescribeLockLossAsync(Guid id, Exception error);
}

public sealed class RecordLockService(ISender sender, IAgencyClock clock, ICurrentUserContext currentUser) : IRecordLockService
{
    /// <summary>
    /// Codes the lock-ownership checks raise when the caller no longer holds the lock. The HTTP API's lock refusal
    /// (<c>ApiRecordWrites</c>) uses the same list, so a page and a client hear about a takeover on the same refusals.
    /// </summary>
    internal static readonly IReadOnlySet<string> LockLossCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "record.lock.ownership",
        "record.lock.required",
        "record.lock.release.denied",
    };

    public async Task<bool> CanTakeOverAsync(LockableRecord type)
        => currentUser.HasPermission(WritePermission(type)) && await sender.Send(new CanTakeOverLocksQuery());

    /// <summary>The permission each TakeOver*LockCommand requires (<c>RecordLockServiceTests</c> checks they agree).</summary>
    internal static string WritePermission(LockableRecord type) => type switch
    {
        LockableRecord.Incident => Permissions.IncidentWrite,
        LockableRecord.Arrest => Permissions.ArrestWrite,
        LockableRecord.Citation => Permissions.CitationWrite,
        LockableRecord.Name => Permissions.NameWrite,
        LockableRecord.Location => Permissions.LocationWrite,
        LockableRecord.Narrative => Permissions.RecordsWrite,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    public Task TakeOverAsync(LockableRecord type, Guid id, string reason) => type switch
    {
        LockableRecord.Incident => sender.Send(new TakeOverIncidentLockCommand(id, reason)),
        LockableRecord.Arrest => sender.Send(new TakeOverArrestLockCommand(id, reason)),
        LockableRecord.Citation => sender.Send(new TakeOverCitationLockCommand(id, reason)),
        LockableRecord.Name => sender.Send(new TakeOverNameLockCommand(id, reason)),
        LockableRecord.Location => sender.Send(new TakeOverLocationLockCommand(id, reason)),
        LockableRecord.Narrative => sender.Send(new TakeOverNarrativeLockCommand(id, reason)),
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
    };

    public async Task<string?> DescribeLockLossAsync(Guid id, Exception error)
    {
        if (error is not DomainException { Code: var code } || !LockLossCodes.Contains(code))
            return null;

        LockTakeoverNoticeDto? notice;
        try
        {
            notice = await sender.Send(new GetLockTakeoverNoticeQuery(id));
        }
        catch
        {
            return null; // the original refusal still says the lock is gone
        }

        return notice is null ? null : Describe(notice);
    }

    private string Describe(LockTakeoverNoticeDto notice) =>
        $"{notice.TakenByName ?? "Another user"} took over your lock on this record at " +
        $"{clock.Format(notice.TakenAtUtc, clock.DateTimePattern, withZone: true)}. Reason: \"{notice.Reason.TrimEnd('.')}\". " +
        "Changes you made since your last save were not saved.";
}
