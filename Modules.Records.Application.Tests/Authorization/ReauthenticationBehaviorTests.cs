using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Common.Behaviors;
using Modules.Records.Application.Common.Exceptions;
using Modules.Records.Application.Common.Privileged;
using Modules.Records.Application.Configurations.Commands.DeleteAgencyConfiguration;
using Modules.Records.Application.Configurations.Commands.ResetAgencySetting;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations.Region;
using Modules.Records.Application.Roles;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Modules.Records.Application.Tests.Authorization;

/// <summary>
/// Roadmap 1.5 PR 7b (D19; CJIS IA-11, AC-6(1)): a privileged function is refused, before anything is done, unless the person
/// gave their password within the window, and nothing else is ever asked.
/// </summary>
public sealed class ReauthenticationBehaviorTests
{
    private static readonly DateTime SignedIn = new(2026, 12, 7, 15, 0, 0, DateTimeKind.Utc);

    private readonly OpenSession _session = new();
    private readonly Clock _clock = new(SignedIn);
    private readonly ReauthenticationUses _uses = new();

    [Theory]
    [InlineData(0, true)]
    [InlineData(14, true)]
    [InlineData(15, false)]
    [InlineData(240, false)]
    public async Task A_privileged_function_goes_ahead_only_within_the_window(int minutesSincePassword, bool allowed)
    {
        _clock.Now = SignedIn.AddMinutes(minutesSincePassword);

        Assert.Equal(allowed, await GoesAheadAsync(new Change()));
    }

    [Fact]
    public async Task Confirming_the_password_opens_the_window_again()
    {
        _clock.Now = SignedIn.AddHours(3);
        Assert.False(await GoesAheadAsync(new Change()));

        _session.LastAuthenticated = SignedIn.AddHours(3);

        Assert.True(await GoesAheadAsync(new Change()));
        _clock.Now = SignedIn.AddHours(3).AddMinutes(14);
        Assert.True(await GoesAheadAsync(new Change()));
        _clock.Now = SignedIn.AddHours(3).AddMinutes(15);
        Assert.False(await GoesAheadAsync(new Change()));
    }

    [Fact]
    public async Task A_request_that_is_not_privileged_is_never_asked()
    {
        _clock.Now = SignedIn.AddHours(11);

        Assert.True(await GoesAheadAsync(new Ordinary()));
        Assert.Equal(0, _session.Checks);
    }

    [Fact]
    public async Task Work_with_no_browser_behind_it_is_not_asked()
    {
        _session.Status = SessionGateStatus.NoSession;

        Assert.True(await GoesAheadAsync(new Change()));
    }

    [Fact]
    public async Task A_session_that_does_not_say_when_or_how_long_is_asked()
    {
        _session.SaysWhen = false;
        Assert.False(await GoesAheadAsync(new Change()));

        _session.SaysWhen = true;
        _session.Window = null;
        Assert.False(await GoesAheadAsync(new Change()));
    }

    [Theory]
    [InlineData(SessionGateStatus.Locked, typeof(SessionLockedException))]
    [InlineData(SessionGateStatus.Ended, typeof(SessionEndedException))]
    public async Task A_locked_or_ended_session_is_told_that_and_not_asked(SessionGateStatus status, Type refusal)
    {
        _session.Status = status;

        Assert.IsType(refusal, await Record.ExceptionAsync(() => SendAsync(new Change())));
    }

    [Fact]
    public async Task At_zero_the_sign_in_does_not_count_and_each_check_covers_one_change()
    {
        _session.Window = TimeSpan.Zero;
        // Seconds after signing in: 0 asks before every change.
        Assert.False(await GoesAheadAsync(new Change()));

        _clock.Now = SignedIn.AddMinutes(5);
        _session.LastAuthenticated = _clock.Now;
        Assert.True(await GoesAheadAsync(new Change()));
        Assert.False(await GoesAheadAsync(new Change()));

        // The next check covers the next one.
        _clock.Now = SignedIn.AddMinutes(6);
        _session.LastAuthenticated = _clock.Now;
        Assert.True(await GoesAheadAsync(new Change()));
        Assert.False(await GoesAheadAsync(new Change()));
    }

    [Fact]
    public async Task At_zero_a_change_that_is_refused_leaves_the_check_unspent()
    {
        _session.Window = TimeSpan.Zero;
        _session.LastAuthenticated = _clock.Now = SignedIn.AddMinutes(5);

        // A field to correct, a rule, or a confirmation asked: the person sends it again without another password.
        Exception[] refusals =
        [
            new ValidationException("Not that name."),
            new DomainException("last-administrator", "Not that user."),
            new ConfirmationRequiredException([Permissions.RestrictedJuvenile]),
        ];
        foreach (var refusal in refusals)
            await Assert.ThrowsAsync(refusal.GetType(), () => SendAsync(new Change(), _ => throw refusal));

        Assert.True(await GoesAheadAsync(new Change()));
        Assert.False(await GoesAheadAsync(new Change()));
    }

    [Fact]
    public async Task At_zero_a_change_that_stopped_partway_has_spent_the_check()
    {
        _session.Window = TimeSpan.Zero;

        // A connection dropped between two saves, or a failure nobody expected: something may have been changed already.
        foreach (var (stopped, minute) in new (Exception, int)[] { (new OperationCanceledException(), 5), (new TimeoutException(), 6) })
        {
            _session.LastAuthenticated = _clock.Now = SignedIn.AddMinutes(minute);
            await Assert.ThrowsAsync(stopped.GetType(), () => SendAsync(new Change(), _ => throw stopped));
            Assert.False(await GoesAheadAsync(new Change()));
        }
    }

    [Fact]
    public async Task At_zero_a_check_is_too_old_after_the_longest_window()
    {
        _session.Window = TimeSpan.Zero;
        _session.LastAuthenticated = SignedIn.AddMinutes(5);
        _clock.Now = SignedIn.AddMinutes(5 + ConfigurationKeys.MaxPrivilegedReauthenticationMinutes);

        Assert.False(await GoesAheadAsync(new Change()));
    }

    [Fact]
    public async Task At_zero_only_one_of_two_changes_sent_at_once_goes_ahead_on_one_check()
    {
        _session.Window = TimeSpan.Zero;
        _session.LastAuthenticated = _clock.Now = SignedIn.AddMinutes(5);
        var first = new TaskCompletionSource();

        var running = SendAsync(new Change(), async _ =>
        {
            await first.Task;
            return Unit.Value;
        });
        Assert.False(await GoesAheadAsync(new Change()));
        first.SetResult();
        await running;

        Assert.False(await GoesAheadAsync(new Change()));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(14, false)]
    [InlineData(15, true)]
    [InlineData(240, true)]
    public async Task A_page_can_ask_whether_the_password_is_needed_before_it_offers_a_change(int minutesSincePassword, bool needed)
    {
        _clock.Now = SignedIn.AddMinutes(minutesSincePassword);

        Assert.Equal(needed, await IsPasswordNeededAsync());
        Assert.Equal(!needed, await GoesAheadAsync(new Change()));
    }

    [Fact]
    public async Task At_zero_asking_whether_the_password_is_needed_spends_nothing_and_sees_what_is_spent()
    {
        _session.Window = TimeSpan.Zero;
        // Straight after signing in: the sign-in does not count.
        Assert.True(await IsPasswordNeededAsync());

        _clock.Now = SignedIn.AddMinutes(5);
        _session.LastAuthenticated = _clock.Now;
        Assert.False(await IsPasswordNeededAsync());
        Assert.False(await IsPasswordNeededAsync());
        Assert.True(await GoesAheadAsync(new Change()));
        Assert.True(await IsPasswordNeededAsync());

        _clock.Now = SignedIn.AddMinutes(6);
        _session.LastAuthenticated = _clock.Now;
        Assert.False(await IsPasswordNeededAsync());
        _clock.Now = _clock.Now.AddMinutes(ConfigurationKeys.MaxPrivilegedReauthenticationMinutes);
        Assert.True(await IsPasswordNeededAsync());
    }

    [Theory]
    [InlineData(SessionGateStatus.NoSession, false)]
    [InlineData(SessionGateStatus.Locked, true)]
    [InlineData(SessionGateStatus.Ended, true)]
    public async Task The_password_is_needed_in_a_locked_or_ended_session_and_not_where_there_is_none(SessionGateStatus status, bool needed)
    {
        _session.Status = status;

        Assert.Equal(needed, await IsPasswordNeededAsync());
    }

    [Fact]
    public async Task The_password_is_needed_in_a_session_that_does_not_say_when_it_was_given_or_how_long_it_holds()
    {
        _session.SaysWhen = false;
        Assert.True(await IsPasswordNeededAsync());

        _session.SaysWhen = true;
        _session.Window = null;
        Assert.True(await IsPasswordNeededAsync());
    }

    [Fact]
    public async Task What_a_privileged_function_calls_on_its_way_is_part_of_it()
    {
        _session.Window = TimeSpan.Zero;
        _session.LastAuthenticated = _clock.Now = SignedIn.AddMinutes(5);
        var inner = false;

        await SendAsync(new Change(), async _ =>
        {
            inner = await GoesAheadAsync(new Change());
            return Unit.Value;
        });

        Assert.True(inner);
        // And what comes after it is not.
        Assert.False(await GoesAheadAsync(new Change()));
    }

    [Theory]
    [InlineData(ConfigurationKeys.SessionIdleLockMinutes, true)]
    [InlineData(ConfigurationKeys.PrivilegedReauthenticationMinutes, true)]
    [InlineData(ConfigurationKeys.UserAdminRestrictedMode, true)]
    [InlineData(ConfigurationKeys.OrganizationScope, true)]
    [InlineData(ConfigurationKeys.CaseClosureApproval, false)]
    [InlineData("NoSuchSetting", false)]
    public async Task Setting_resetting_or_deleting_a_setting_asks_only_for_the_privileged_ones(string key, bool asks)
    {
        _clock.Now = SignedIn.AddHours(1);

        Assert.Equal(!asks, await GoesAheadAsync(new SetAgencyConfigurationCommand(key, "5")));
        Assert.Equal(!asks, await GoesAheadAsync(new ResetAgencySettingCommand(key)));
        Assert.Equal(!asks, await GoesAheadAsync(new DeleteAgencyConfigurationCommand(key)));
    }

    [Theory]
    [InlineData(ConfigurationKeys.SessionIdleLockMinutes, true)]
    [InlineData(ConfigurationKeys.HotkeySave, false)]
    // The region holds none: refused, whatever the password.
    [InlineData(ConfigurationKeys.UserAdminRestrictedMode, false)]
    public async Task A_regions_value_of_a_sign_in_setting_asks_too(string key, bool asks)
    {
        _clock.Now = SignedIn.AddHours(1);

        Assert.Equal(!asks, await GoesAheadAsync(new SetRegionSettingCommand(key, "5", true)));
        Assert.Equal(!asks, await GoesAheadAsync(new ResetRegionSettingCommand(key)));
    }

    [Fact]
    public async Task Somebody_who_may_not_change_the_setting_is_left_to_its_refusal_and_not_asked()
    {
        _clock.Now = SignedIn.AddHours(1);
        var configures = new Person(Permissions.AdminConfig);

        // The handler refuses it for want of admin.users: SetAgencyConfigurationHandlerTests hold that.
        Assert.True(await GoesAheadAsync(new SetAgencyConfigurationCommand(ConfigurationKeys.SessionIdleLockMinutes, "20"), configures));
        // Its own permission is admin.config, which they hold: asked.
        Assert.False(await GoesAheadAsync(new SetAgencyConfigurationCommand(ConfigurationKeys.OrganizationScope, OrganizationScopes.Units), configures));
    }

    [Fact]
    public void The_check_comes_straight_after_the_permission()
    {
        var services = new ServiceCollection();
        services.AddApplication();

        var order = services.Where(s => s.ServiceType == typeof(IPipelineBehavior<,>)).Select(s => s.ImplementationType!).ToList();

        Assert.Equal(typeof(AuditBehavior<,>), order[0]);
        Assert.Equal(order.IndexOf(typeof(AuthorizationBehavior<,>)) + 1, order.IndexOf(typeof(ReauthenticationBehavior<,>)));
    }

    [Fact]
    public void The_refusal_is_recorded_as_denied_and_says_the_password_was_not_confirmed()
    {
        var refusal = new ReauthenticationRequiredException();

        Assert.Equal(AuditOutcomes.Denied, RequestExceptionClassifier.Classify(refusal));
        Assert.StartsWith("Refused (password not confirmed): ",
            AuditMessages.For(AuditKind.Admin, "DeleteUserAccountCommand", [], null, AuditOutcomes.Denied, refusal), StringComparison.Ordinal);
        // Not a permission refusal, which pages catch and word as one.
        Assert.IsNotAssignableFrom<UnauthorizedAccessException>(refusal);
    }

    private Task<bool> IsPasswordNeededAsync() => new PrivilegedFunctionCheck(_session, _uses, _clock).IsPasswordNeededAsync();

    private async Task<bool> GoesAheadAsync<TRequest>(TRequest request, ICurrentUserContext? user = null) where TRequest : notnull
    {
        var ran = false;
        var refused = await Record.ExceptionAsync(() => SendAsync(request, _ =>
        {
            ran = true;
            return Task.FromResult(Unit.Value);
        }, user));

        Assert.True(refused is null or ReauthenticationRequiredException, refused?.ToString());
        Assert.Equal(refused is null, ran);
        return ran;
    }

    private Task<Unit> SendAsync<TRequest>(TRequest request, RequestHandlerDelegate<Unit>? handler = null, ICurrentUserContext? user = null)
        where TRequest : notnull =>
        new ReauthenticationBehavior<TRequest, Unit>(new PrivilegedFunctionCheck(_session, _uses, _clock), user ?? new Person())
            .Handle(request, handler ?? (_ => Task.FromResult(Unit.Value)), default);

    [PrivilegedFunction]
    private sealed record Change;

    private sealed record Ordinary;

    private sealed class OpenSession : ISessionGate
    {
        public SessionGateStatus Status { get; set; } = SessionGateStatus.Open;

        public DateTime LastAuthenticated { get; set; } = SignedIn;

        public TimeSpan? Window { get; set; } = TimeSpan.FromMinutes(ConfigurationKeys.DefaultPrivilegedReauthenticationMinutes);

        public bool SaysWhen { get; set; } = true;

        public int Checks { get; private set; }

        public Task<SessionGateResult> CheckAsync(CancellationToken cancellationToken = default)
        {
            Checks++;
            return Task.FromResult(Status != SessionGateStatus.Open
                ? new SessionGateResult(Status)
                : new SessionGateResult(Status, SaysWhen ? LastAuthenticated : null)
                {
                    SessionId = "session",
                    SignedInUtc = SignedIn,
                    PrivilegedWindow = Window,
                });
        }
    }

    private sealed class Clock(DateTime now) : TimeProvider
    {
        public DateTime Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => new(Now);
    }

    /// <summary>Somebody who holds the permissions named, or every one.</summary>
    private sealed class Person(params string[] permissions) : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;

        public bool IsDemoUser => false;

        public bool HasPermission(string permission) => permissions.Length == 0 || permissions.Contains(permission);
    }
}
