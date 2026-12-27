using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;

namespace Modules.Records.Domain.Entities.Interfaces;

// Accepting what comes in without a person (roadmap 1G.0, D17; the owner's ruling of 26 December 2026 in Documents/rulings/1G.0.md).
public sealed partial class InterfaceConnection
{
    /// <summary>
    /// "Accept incoming data automatically" (D17): the engine answers this connection's suggestions itself, where it can do so cleanly, and leaves
    /// the rest in the review queue. Off unless a holder of <c>interface.activate</c> turns it on.
    /// </summary>
    public bool AcceptsAutomatically { get; private set; }

    /// <summary>
    /// Turns it on or off. It says how much a person looks at before our records change, so turning it on is an edit as a rename is (D35): where the
    /// agency requires a second person to put a change live (<paramref name="secondPersonRequired"/>), it is refused on a live connection, which is
    /// paused first and put live by somebody else. Turning it off is always possible at once. A choice that does not change records nothing.
    /// </summary>
    public void AcceptAutomatically(bool on, bool secondPersonRequired, Guid byUserId, DateTime atUtc)
    {
        EnsureNotRetired();
        if (on == AcceptsAutomatically)
            return;
        if (on && secondPersonRequired && Status == InterfaceConnectionStatus.Live)
            throw new DomainException("interface.second-person",
                "Your agency requires a second person to put a change live. Pause this connection, turn this on, then have someone else turn the connection on again.");

        AcceptsAutomatically = on;
        if (on)
            LastEditedByUserId = byUserId;
        AddDomainEvent(new InterfaceConnectionChangedDomainEvent(
            Id, AgencyId, Name, on ? "set to accept incoming data automatically" : "set to leave incoming data to a person"));
        Record(InterfaceConnectionChangeKinds.AutomaticAcceptance,
            on ? "Set to accept incoming data automatically." : "Set to leave incoming data to a person.", byUserId, atUtc);
    }
}
