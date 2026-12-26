using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// The session gate of a host with browser sessions (roadmap 1.5 PR 3a, D1, D5): the browser session the work comes from
/// (<see cref="ICurrentUserContext.BrowserUser"/>), checked against its server-side row by <see cref="SessionValidator"/>,
/// the check every request's <c>SessionStateMiddleware</c> makes, so a MediatR request or a management-service call of a
/// locked circuit is refused as its page load would be.
/// </summary>
/// <remarks>
/// A browser's user with no <c>sid</c> is refused (D1); work with no browser behind it (background work, or the demo seeder's
/// host-set user) is <see cref="SessionGateStatus.NoSession"/> and passes, as the owner answered on #620.
/// </remarks>
public sealed class SessionGate(ICurrentUserContext currentUser, IServiceProvider services) : ISessionGate
{
    public const string Step = "SessionGate";

    public async Task<SessionGateResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (currentUser.BrowserUser is not { } user || user.Identity?.IsAuthenticated != true)
            return SessionGateResult.NoSession;

        // Resolved only for a browser's session: work with no user never needs the validator or its audit writer.
        var check = await services.GetRequiredService<SessionValidator>().CheckAsync(user, Step, cancellationToken);
        return check.Status switch
        {
            SessionStatus.Open => await OpenAsync(check.Session!, cancellationToken),
            SessionStatus.Locked => new SessionGateResult(SessionGateStatus.Locked),
            _ => new SessionGateResult(SessionGateStatus.Ended),
        };
    }

    // The window comes from the settings the check above has just read its own limits from, so it costs no query of its own.
    private async Task<SessionGateResult> OpenAsync(SessionState session, CancellationToken cancellationToken) =>
        new(SessionGateStatus.Open, session.LastAuthenticatedUtc)
        {
            SessionId = session.Id,
            SignedInUtc = session.SignedInUtc,
            PrivilegedWindow = await services.GetRequiredService<ISessionLimits>().PrivilegedWindowAsync(session.LimitedBy, cancellationToken),
        };
}
