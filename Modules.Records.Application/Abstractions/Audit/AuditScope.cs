namespace Modules.Records.Application.Abstractions.Audit;

/// <summary>
/// The outermost MediatR request in progress on this async flow (roadmap 1.4). <c>AuditBehavior</c> opens it; a request
/// sent from inside a handler sees it and is not audited separately (D4). <c>AppDbContext.SaveChangesAsync</c> stamps the
/// change rows it writes with the scope's correlation id and origin, and marks <see cref="ChangeRowsWritten"/>, so a
/// successful command that recorded its change writes no second, access row (D5).
/// </summary>
public sealed class AuditScope
{
    private static readonly AsyncLocal<AuditScope?> CurrentScope = new();

    private int _changeRowsWritten;

    internal AuditScope(Guid correlationId, string source, string? clientAddress, string? sessionId)
    {
        CorrelationId = correlationId;
        Source = source;
        ClientAddress = clientAddress;
        SessionId = sessionId;
    }

    /// <summary>The scope of the request in progress on this flow, or null outside one.</summary>
    public static AuditScope? Current => CurrentScope.Value;

    public Guid CorrelationId { get; }
    public string Source { get; }
    public string? ClientAddress { get; }
    public string? SessionId { get; }

    /// <summary>True once a save in this request committed at least one change row.</summary>
    public bool ChangeRowsWritten => Volatile.Read(ref _changeRowsWritten) == 1;

    /// <summary>Called by <c>AppDbContext</c> after a save that committed change rows.</summary>
    public void MarkChangeRowsWritten() => Interlocked.Exchange(ref _changeRowsWritten, 1);

    /// <summary>Makes <paramref name="scope"/> current until the returned handle is disposed.</summary>
    internal static IDisposable Enter(AuditScope scope)
    {
        var previous = CurrentScope.Value;
        CurrentScope.Value = scope;
        return new Exit(previous);
    }

    private sealed class Exit(AuditScope? previous) : IDisposable
    {
        public void Dispose() => CurrentScope.Value = previous;
    }
}
