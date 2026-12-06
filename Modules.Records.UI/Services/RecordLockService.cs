using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.TakeOverArrestLock;
using Modules.Records.Application.Citations.Commands.TakeOverCitationLock;
using Modules.Records.Application.Common.Locks;
using Modules.Records.Application.Common.Locks.CanTakeOverRecordLock;
using Modules.Records.Application.Common.Locks.GetLockTakeoverNotice;
using Modules.Records.Application.Incidents.Commands.TakeOverIncidentLock;
using Modules.Records.Application.Locations.Commands.TakeOverLocationLock;
using Modules.Records.Application.Names.Commands.TakeOverNameLock;
using Modules.Records.Application.Narratives.Commands.TakeOverNarrativeLock;
using Modules.Records.Application.PropertyItems.Commands.PropertyItemLocks;
using Modules.Records.Application.ProtectionOrders.Commands;
using Modules.Records.Application.Vehicles.Commands;
using Modules.Records.Application.Warrants.Commands;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.UI.Services;

/// <summary>
/// Lock takeover for the record pages (issue #127): whether the viewer may take over a lock, the
/// takeover itself, and the message a former holder sees when their save, renew or release is
/// refused because their lock was taken over.
/// </summary>
public interface IRecordLockService
{
    /// <summary>
    /// True when the viewer may take over the lock on this record now, by every check the takeover makes
    /// (<see cref="CanTakeOverRecordLockQuery"/>): the take-over command's permission, the agency's LockTakeoverRoles,
    /// the holder's agency for a shared record, and the record's state.
    /// </summary>
    Task<bool> CanTakeOverAsync(LockableRecord type, Guid id);

    /// <summary>
    /// Takes over another user's live lock on the record, with the reason the viewer typed. With
    /// <paramref name="expectedHolderUserId"/>, refused when someone else holds it by then (1.25 PR 7).
    /// </summary>
    Task TakeOverAsync(LockableRecord type, Guid id, string reason, Guid? expectedHolderUserId = null);

    /// <summary>
    /// When <paramref name="error"/> is a lock refusal and the viewer's lock on the record was taken
    /// over, a message saying by whom, when and why. Null otherwise, so the caller shows its own message.
    /// </summary>
    Task<string?> DescribeLockLossAsync(Guid id, Exception error);
}

public sealed class RecordLockService(ISender sender, IAgencyClock clock) : IRecordLockService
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

    public Task<bool> CanTakeOverAsync(LockableRecord type, Guid id)
        => sender.Send(new CanTakeOverRecordLockQuery(type, id));

    public Task TakeOverAsync(LockableRecord type, Guid id, string reason, Guid? expectedHolderUserId = null) => type switch
    {
        LockableRecord.Incident => sender.Send(new TakeOverIncidentLockCommand(id, reason, expectedHolderUserId)),
        LockableRecord.Arrest => sender.Send(new TakeOverArrestLockCommand(id, reason, expectedHolderUserId)),
        LockableRecord.Citation => sender.Send(new TakeOverCitationLockCommand(id, reason, expectedHolderUserId)),
        LockableRecord.Name => sender.Send(new TakeOverNameLockCommand(id, reason, expectedHolderUserId)),
        LockableRecord.Location => sender.Send(new TakeOverLocationLockCommand(id, reason, expectedHolderUserId)),
        LockableRecord.Narrative => sender.Send(new TakeOverNarrativeLockCommand(id, reason, expectedHolderUserId)),
        LockableRecord.PropertyItem => sender.Send(new TakeOverPropertyItemLockCommand(id, reason, expectedHolderUserId)),
        LockableRecord.ProtectionOrder => sender.Send(new TakeOverProtectionOrderLockCommand(id, reason, expectedHolderUserId)),
        LockableRecord.Warrant => sender.Send(new TakeOverWarrantLockCommand(id, reason, expectedHolderUserId)),
        LockableRecord.Vehicle => sender.Send(new TakeOverVehicleLockCommand(id, reason, expectedHolderUserId)),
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
