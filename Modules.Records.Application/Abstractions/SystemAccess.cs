namespace Modules.Records.Application.Abstractions;

/// <summary>
/// System mode (roadmap 1.3, D19): work done for the system rather than for the signed-in user, which must see every
/// record whatever its restrictions: domain-event dispatch and the projections it runs, the outbox processor, the
/// read-model rebuild, background services, start-up tasks and the demo seeder. Outside it the Visibility filter is on,
/// and a context with no user, or whose user's access cannot be read, sees no restricted record.
/// </summary>
/// <remarks>
/// An <see cref="AsyncLocal{T}"/> scope: it covers the call chain that began it and nothing else, so a Blazor component's
/// query interleaved with a dispatch on the same circuit stays filtered. Begin it around the system work only, and never
/// around anything that shows records to a user.
/// </remarks>
public static class SystemAccess
{
    private static readonly AsyncLocal<int> Depth = new();

    /// <summary>True inside a <see cref="Begin"/> scope on this call chain.</summary>
    public static bool IsActive => Depth.Value > 0;

    /// <summary>Begins system mode for this call chain until the returned scope is disposed.</summary>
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
