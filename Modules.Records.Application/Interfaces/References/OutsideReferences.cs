using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Application.Interfaces.References;

/// <summary>
/// Puts down what another system says of a record of ours (roadmap 1G.0 PR 13b, D24), for the caller to save: the delivery worker, for what comes in the answer to a
/// send, and the inbound worker, for what the other system calls in with. Both in system mode, pinned to the connection's agency.
/// </summary>
/// <remarks>
/// Nobody learns from it whether a record is there. A connection can say something only of a record it was sent, and what it says of one that is gone, that a court
/// sealed or that it was never sent is dropped without a word: the message ends as any other does, for the other system and on the agency's own screens. A row in the log would
/// count those records for anyone who can read it, so there is none.
/// </remarks>
public static class OutsideReferences
{
    /// <summary>What <paramref name="said"/>, in <paramref name="message"/>, says of the arrest it names, when it was sent on the same connection.</summary>
    /// <param name="again">
    /// It came before in the same words. It may have been dropped then, of an arrest that takes it now, so it is looked at like any other; but what they said since of the same
    /// moment is newer, whichever of the two comes last.
    /// </param>
    public static async Task ApplyAsync(
        IApplicationDbContext db, InterfaceMessage message, CustodyStatusSaid said, bool again, DateTime nowUtc, CancellationToken cancellationToken)
    {
        var state = await db.InterfaceSendStates.IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleOrDefaultAsync(s => s.ConnectionId == message.ConnectionId && s.JurisdictionId == message.JurisdictionId && s.AgencyId == message.AgencyId
                                       && s.MessageTypeKey == ArrestForBookingMessage.Key && s.RecordType == RestrictableRecordTypes.Arrest
                                       && s.RecordId == said.ArrestId, cancellationToken);
        if (state is null)
            return;
        if (said.BookingNumber is { } number)
            await SayAsync(db, state, InterfaceReferenceKind.BookingNumber, number, said.AsOfUtc, message.Id, nowUtc, cancellationToken, again);
        if (said.Status is { } status)
            await SayAsync(db, state, InterfaceReferenceKind.CustodyStatus, status, said.AsOfUtc, message.Id, nowUtc, cancellationToken, again);
    }

    /// <summary>
    /// One thing the connection of <paramref name="state"/> says of its record, unless something newer is held. The send state is saved with it: an order that removes the
    /// record at the same moment removes the state too, so this save fails, and no row is left of a record that is gone. An order that takes a person off a record that
    /// stays has the state forget what was sent, for the same reason: what they say is of that person until they took a message about the record as it is now
    /// (<see cref="InterfaceSendState.UnheardUntilDelivered"/>).
    /// </summary>
    /// <param name="asOfUtc">
    /// Since when it is so, by the other system; null for what comes in the answer to a message, which says no time. That is taken as now, but never where it only repeats what is held, nor in the
    /// place of what they called in with: many a system answers each correction with the number it gave first, and that is no news. What they call in with takes the place of what came in an
    /// answer, whichever of the two times is later: the one is their clock's and the other ours.
    /// </param>
    /// <param name="again">See <see cref="ApplyAsync"/>.</param>
    public static async Task SayAsync(
        IApplicationDbContext db, InterfaceSendState state, InterfaceReferenceKind kind, string value, DateTime? asOfUtc, Guid messageId, DateTime nowUtc,
        CancellationToken cancellationToken, bool again = false)
    {
        // Nothing is added to a record that a court closed, nor to one that a restored backup brought back.
        const int closed = (int)(RecordRestrictions.Sealed | RecordRestrictions.HeldForCourtOrder);
        if (state.UnheardUntilDelivered || !InterfaceHandedOver.Of(state).TheyMayHaveIt
            || await db.RestrictedRecords.AsNoTracking().AnyAsync(r => r.RecordId == state.RecordId && (r.Restrictions & closed) != 0, cancellationToken))
            return;
        var held = await db.InterfaceOutsideReferences.IgnoreQueryFilters([QueryFilterNames.Agency])
            .SingleOrDefaultAsync(r => r.ConnectionId == state.ConnectionId && r.JurisdictionId == state.JurisdictionId && r.AgencyId == state.AgencyId
                                       && r.RecordType == state.RecordType && r.RecordId == state.RecordId && r.Kind == kind, cancellationToken);
        if (held is null)
            db.InterfaceOutsideReferences.Add(InterfaceOutsideReference.Of(state, kind, value, asOfUtc ?? nowUtc, messageId, nowUtc));
        else if (!await SaysNewsAsync())
            return;
        db.TouchConcurrencyToken(state);

        async Task<bool> SaysNewsAsync()
        {
            var calledIn = await CalledInAsync(db, held, cancellationToken);
            if (asOfUtc is not { } theirs)
                return !calledIn && held.Value != value && held.Say(value, nowUtc, messageId, nowUtc);
            if (calledIn)
                return !(again && theirs <= held.AsOfUtc) && held.Say(value, theirs, messageId, nowUtc);
            held.SayOverAnAnswer(value, theirs, messageId, nowUtc);
            return true;
        }
    }

    /// <summary>Whether what is held came in a message of theirs, not in the answer to one of ours.</summary>
    private static Task<bool> CalledInAsync(IApplicationDbContext db, InterfaceOutsideReference held, CancellationToken cancellationToken) =>
        db.InterfaceMessages.IgnoreQueryFilters([QueryFilterNames.Agency]).AsNoTracking()
            .AnyAsync(m => m.Id == held.MessageId && m.ConnectionId == held.ConnectionId && m.JurisdictionId == held.JurisdictionId && m.AgencyId == held.AgencyId, cancellationToken);

    /// <summary>
    /// Whether the connection's jail has said that it took the person in, whatever became of them since. A booking number alone does not say so: many a jail gives one as the arrest
    /// arrives, before the person does.
    /// </summary>
    public static async Task<bool> SaysBookedAsync(
        IApplicationDbContext db, Guid connectionId, string recordType, Guid recordId, CancellationToken cancellationToken) =>
        await db.InterfaceOutsideReferences.AsNoTracking()
            .Where(r => r.ConnectionId == connectionId && r.RecordType == recordType && r.RecordId == recordId && r.Kind == InterfaceReferenceKind.CustodyStatus)
            .Select(r => r.Value).SingleOrDefaultAsync(cancellationToken) is { } status
        && JailCustodyStatuses.SaysBooked(status);
}
