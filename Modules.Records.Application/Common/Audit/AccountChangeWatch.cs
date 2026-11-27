using System.Runtime.CompilerServices;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Tells a caller whether the account layer recorded what a call did (roadmap 1.4, PR 4b part 2). A user's own password
/// change is an <c>Account</c> row, written by the user manager and the accounts interceptor, so the administration
/// proxy writes no <c>Admin</c> row for it, unless the call was refused before it reached them (a demo account, an
/// account that does not exist).
/// </summary>
/// <remarks>
/// The flag is a box shared down the call: the user manager runs in a child of the caller's flow, where an
/// <see cref="AsyncLocal{T}"/> it set would not be seen by the caller, but a change to a box the caller handed down is.
/// </remarks>
public static class AccountChangeWatch
{
    private static readonly AsyncLocal<StrongBox<bool>?> Current = new();

    /// <summary>Starts watching the calls made on this flow, until the watch is disposed.</summary>
    public static Watch Begin()
    {
        var box = new StrongBox<bool>();
        var previous = Current.Value;
        Current.Value = box;
        return new Watch(box, previous);
    }

    /// <summary>Called by the account layer when it records the attempt in progress.</summary>
    public static void MarkRecorded()
    {
        if (Current.Value is { } box)
            box.Value = true;
    }

    public sealed class Watch : IDisposable
    {
        private readonly StrongBox<bool> _box;
        private readonly StrongBox<bool>? _previous;

        internal Watch(StrongBox<bool> box, StrongBox<bool>? previous)
        {
            _box = box;
            _previous = previous;
        }

        /// <summary>True when the account layer recorded the call.</summary>
        public bool Recorded => _box.Value;

        public void Dispose() => Current.Value = _previous;
    }
}
