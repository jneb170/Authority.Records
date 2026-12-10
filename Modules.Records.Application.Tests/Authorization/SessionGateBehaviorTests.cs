using MediatR;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Common.Exceptions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.5 PR 3a (D1, D5; CJIS AC-11, IA-5 j (11)): the pipeline refuses every request of a browser session that is
/// locked for inactivity or has ended, before the handler runs, and lets through work that is no browser's session (work
/// with no user, the demo seeder's host-set user).
/// </summary>
public sealed class SessionGateBehaviorTests
{
    [Fact]
    public async Task A_locked_session_is_refused_before_the_handler_runs()
    {
        var ran = false;

        await Assert.ThrowsAsync<SessionLockedException>(() => Gate(SessionGateStatus.Locked).Handle(new Ping(), _ =>
        {
            ran = true;
            return Task.FromResult(Unit.Value);
        }, default));

        Assert.False(ran);
    }

    [Fact]
    public async Task An_ended_session_or_a_browsers_user_without_one_is_refused_as_a_session_that_has_ended()
    {
        var ran = false;

        var refused = await Assert.ThrowsAsync<SessionEndedException>(() => Gate(SessionGateStatus.Ended).Handle(new Ping(), _ =>
        {
            ran = true;
            return Task.FromResult(Unit.Value);
        }, default));

        Assert.False(ran);
        Assert.Equal(SessionGateExtensions.EndedMessage, refused.Message);
        // What catches a refusal still catches it, and the audit records it as one.
        Assert.IsAssignableFrom<UnauthorizedAccessException>(refused);
        Assert.Equal(AuditOutcomes.Denied, RequestExceptionClassifier.Classify(refused));
    }

    [Theory]
    [InlineData(SessionGateStatus.Open)]
    [InlineData(SessionGateStatus.NoSession)]
    public async Task An_open_session_and_work_that_is_no_browsers_session_go_through(SessionGateStatus status)
    {
        var ran = false;

        await Gate(status).Handle(new Ping(), _ =>
        {
            ran = true;
            return Task.FromResult(Unit.Value);
        }, default);

        Assert.True(ran);
    }

    [Fact]
    public async Task The_default_gate_of_a_host_without_sessions_has_none()
    {
        Assert.Equal(SessionGateStatus.NoSession, (await new NoSessionGate().CheckAsync()).Status);
        ICurrentUserContext user = new ClaimsOnlyUser();
        Assert.Null(user.BrowserUser);
        Assert.Null(user.SessionId);
    }

    [Fact]
    public void A_locked_session_refusal_is_recorded_as_denied()
    {
        Assert.Equal(AuditOutcomes.Denied, RequestExceptionClassifier.Classify(new SessionLockedException()));
    }

    [Fact]
    public void The_gate_runs_after_the_audit_and_before_the_permission_check()
    {
        // The order AddApplication registers the open behaviors in is the order MediatR runs them, outermost first.
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddApplication();
        var behaviors = services
            .Where(d => d.ServiceType == typeof(IPipelineBehavior<,>) && d.ImplementationType is not null)
            .Select(d => d.ImplementationType!)
            .ToList();
        var audit = behaviors.IndexOf(typeof(AuditBehavior<,>));
        var gate = behaviors.IndexOf(typeof(SessionGateBehavior<,>));
        var authorization = behaviors.IndexOf(typeof(AuthorizationBehavior<,>));
        Assert.True(audit >= 0 && gate == audit + 1 && authorization == gate + 1,
            $"Expected AuditBehavior, SessionGateBehavior, AuthorizationBehavior in that order, got {string.Join(", ", behaviors.Select(b => b.Name))}.");
    }

    private static SessionGateBehavior<Ping, Unit> Gate(SessionGateStatus status) => new(new FixedGate(status));

    private sealed record Ping : IRequest<Unit>;

    private sealed class FixedGate(SessionGateStatus status) : ISessionGate
    {
        public Task<SessionGateResult> CheckAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SessionGateResult(status, status == SessionGateStatus.Open ? DateTime.UnixEpoch : null));
    }

    /// <summary>A host's user context that knows nothing of browsers: the interface's defaults.</summary>
    private sealed class ClaimsOnlyUser : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;

        public bool IsDemoUser => false;
    }
}
