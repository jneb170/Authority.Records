namespace Modules.Records.Application.Interfaces.Messages;

/// <summary>
/// The interface engine's workers at work (roadmap 1G.0, D24): inside a <see cref="Begin"/> scope a save that adds, changes
/// or deletes an incident, an arrest, a citation or a case, or a part of an incident or arrest report, is refused by
/// <c>AppDbContext</c>. A worker's save has no user, so the lock and the review freeze would let it through and the change
/// would carry nobody's name: what an outside system sends becomes a suggestion a person accepts as themselves (D15), or an
/// outside reference beside the record (D24), never a change made by the engine.
/// </summary>
/// <remarks>
/// An <see cref="AsyncLocal{T}"/> scope, as <see cref="Abstractions.SystemAccess"/> is: it covers the call chain that began it
/// and nothing else. Every engine worker begins it around its whole pass, together with system mode.
/// </remarks>
public static class InterfaceEngineWork
{
    private static readonly AsyncLocal<int> Depth = new();

    /// <summary>True inside a <see cref="Begin"/> scope on this call chain.</summary>
    public static bool IsActive => Depth.Value > 0;

    /// <summary>Begins engine work for this call chain until the returned scope is disposed.</summary>
    public static IDisposable Begin()
    {
        Depth.Value++;
        return new Scope();
    }

    private sealed class Scope : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            Depth.Value--;
        }
    }
}
