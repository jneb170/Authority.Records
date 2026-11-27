using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Audit;

/// <summary>
/// Who made an account change, and from where, for the <c>Account</c> rows the accounts interceptor writes (roadmap 1.4,
/// D14, D19; CJIS AU-3). The administration services save through a scope of their own (one per call, #338), which knows
/// neither the circuit nor the request: read there, the actor would be no one and the source <c>System</c>. So the
/// caller's actor and origin travel with the call: the administration proxy sets them around each call, and inside a
/// MediatR request they are the request's (<see cref="AuditScope"/>).
/// </summary>
public static class AccountAuditContext
{
    /// <summary>The caller of an account change, read in the caller's own scope.</summary>
    public sealed record Caller(
        (Guid? JurisdictionId, Guid? AgencyId, Guid? UserId) Actor,
        string Source,
        string? ClientAddress,
        string? SessionId,
        Guid CorrelationId) : IAuditOrigin;

    private static readonly AsyncLocal<Caller?> Current_ = new();

    /// <summary>
    /// The administration call in progress on this flow, else the MediatR request in progress, else null (background work,
    /// the seeder, a sign-in), when the scope that saves is the caller's own.
    /// </summary>
    public static Caller? Current =>
        Current_.Value
        ?? (AuditScope.Current is { } request
            ? new Caller(request.Actor, request.Source, request.ClientAddress, request.SessionId, request.CorrelationId)
            : null);

    /// <summary>Sets the caller for the calls made on this flow until the result is disposed.</summary>
    public static IDisposable Begin(Caller caller)
    {
        var previous = Current_.Value;
        Current_.Value = caller;
        return new Restore(previous);
    }

    private sealed class Restore(Caller? previous) : IDisposable
    {
        public void Dispose() => Current_.Value = previous;
    }
}
