using System.Runtime.CompilerServices;

namespace Modules.Records.Application.Common;

/// <summary>
/// Lets a handler of a domain event say that the delivery it is running in could not do all of the event's work, so
/// the event must be delivered once more by the outbox processor.
/// </summary>
/// <remarks>
/// <para>A save delivers its events to their handlers at once, in the scope of whoever saved: in a request, the
/// handlers' queries are limited to that user's agency. An event its handlers finished is then marked delivered, and
/// the outbox processor, which runs with no user and so sees the whole jurisdiction, does not deliver it again. A
/// handler whose work reaches into another agency (the NIBRS report tracker, for an event that names another agency's
/// record) cannot do that part in a request. It calls <see cref="LeaveToOutbox"/>, the event stays undelivered in the
/// outbox, and the processor delivers it to every handler again, jurisdiction-wide. The projections write a row from
/// its record as it stands, so the second delivery costs them a read and changes nothing; a handler that queues work
/// (the report facts' refill of an agency after its time zone or state changes) queues it a second time.</para>
/// <para>Outside a save's own delivery (the processor's, a test that calls a handler) the call does nothing: there is
/// no later delivery to ask for, and that one is already jurisdiction-wide.</para>
/// <para>The flag is a box shared down the call, as in <c>AccountChangeWatch</c>: a handler runs in a child of the
/// dispatcher's flow, where an <see cref="AsyncLocal{T}"/> it set would not be seen by the dispatcher, but a change
/// to a box the dispatcher handed down is.</para>
/// </remarks>
public static class DomainEventDelivery
{
    private static readonly AsyncLocal<StrongBox<bool>?> Current = new();

    /// <summary>Starts the delivery of one event on this flow, until it is disposed. Called by the save.</summary>
    public static Delivery Begin()
    {
        var box = new StrongBox<bool>();
        var previous = Current.Value;
        Current.Value = box;
        return new Delivery(box, previous);
    }

    /// <summary>
    /// True while a save delivers its own events (in the saving user's scope); false in the outbox processor's delivery and
    /// anywhere else. A handler whose work is too large for the saving request (the NIBRS tracker re-checking an agency's
    /// reports after a setting change) leaves it to the processor with <see cref="LeaveToOutbox"/> when this is true.
    /// </summary>
    public static bool InSaveDelivery => Current.Value is not null;

    /// <summary>
    /// Called by a handler that could not do all of the event's work in this scope: the event is left in the outbox
    /// for the processor to deliver again.
    /// </summary>
    public static void LeaveToOutbox()
    {
        if (Current.Value is { } box)
            box.Value = true;
    }

    public sealed class Delivery : IDisposable
    {
        private readonly StrongBox<bool> _box;
        private readonly StrongBox<bool>? _previous;

        internal Delivery(StrongBox<bool> box, StrongBox<bool>? previous)
        {
            _box = box;
            _previous = previous;
        }

        /// <summary>True when a handler asked for the outbox's delivery of this event.</summary>
        public bool LeftToOutbox => _box.Value;

        public void Dispose() => Current.Value = _previous;
    }
}
