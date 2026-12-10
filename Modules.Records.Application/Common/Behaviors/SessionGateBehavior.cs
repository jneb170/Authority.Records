using MediatR;
using Modules.Records.Application.Abstractions;

namespace Modules.Records.Application.Common.Behaviors;

/// <summary>
/// Refuses every MediatR request of a browser session that is locked for inactivity or has ended (roadmap 1.5 PR 3a, D1,
/// D5; CJIS AC-11, IA-5 j (11)), before any permission check or handler runs: <see cref="Exceptions.SessionLockedException"/>
/// while locked, <see cref="Exceptions.SessionEndedException"/> once ended. Work with no user, and work the host runs as a user
/// outside any request or circuit (the demo seeder), passes (<see cref="SessionGateStatus.NoSession"/>; the owner's answer
/// on #620).
/// </summary>
/// <remarks>
/// After <see cref="AuditBehavior{TRequest,TResponse}"/>, so the refused request is recorded <c>Denied</c> as any other
/// refused attempt is, and before <see cref="AuthorizationBehavior{TRequest,TResponse}"/>, so a locked session learns nothing
/// about what it may do. A circuit's requests never pass <c>SessionStateMiddleware</c>, so this is where a locked circuit is
/// stopped.
/// </remarks>
public sealed class SessionGateBehavior<TRequest, TResponse>(ISessionGate gate) : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        await gate.EnsureOpenAsync(cancellationToken);
        return await next();
    }
}
