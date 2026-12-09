using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;
using static Modules.Records.UI.Tests.Api.ApiRecords;

namespace Modules.Records.UI.Tests.Services;

/// <summary>
/// Classic B0, case 13 (D19): the classic header's agency is the session's. A circuit loads the agency the server stored
/// for the session, checked against the account's agencies, not a cookie or the account's own agency; a choice in the
/// header moves the session through the one switch the API uses, recorded in both agencies; and at a navigation the
/// circuit finds out when the session has moved, so the layout can load the page again where it works. On the real host,
/// with a session signed in through the API, so the React app and the circuit share one session row.
/// </summary>
public sealed class ActiveAgencyContextTests(ApiTestHost host) : IClassFixture<ApiTestHost>
{
    private const string CircuitAddress = "203.0.113.7";

    private sealed record Fixture(TestAccount Account, Guid Home, Guid Other, Guid NotAMember, Guid Inactive);

    /// <summary>An account whose home agency is H and which also belongs to O and to an inactive agency; C it is not in.</summary>
    private async Task<Fixture> TwoAgencyAccountAsync()
    {
        var home = Guid.NewGuid();
        var other = Guid.NewGuid();
        var notAMember = Guid.NewGuid();
        var inactive = Guid.NewGuid();
        await host.EnsureAgencyAsync(home, name: "Harbor Police", code: "HAR");
        await host.EnsureAgencyAsync(other, name: "Orchard Police", code: "ORC");
        await host.EnsureAgencyAsync(notAMember, name: "Canyon Police", code: "CAN");
        await host.EnsureAgencyAsync(inactive, name: "Ivy Police", code: "IVY");
        await host.SetAgencyActiveAsync(inactive, false);

        var account = await host.CreateUserAsync(RoleNames.Officer, home);
        await host.AddMembershipAsync(account.UserId, other);
        await host.AddMembershipAsync(account.UserId, inactive);
        return new Fixture(account, home, other, notAMember, inactive);
    }

    private async Task<string> SessionIdAsync(TestAccount account) => Assert.Single(await host.SessionsOfAsync(account.UserId)).Id;

    /// <summary>
    /// A circuit of <paramref name="sessionId"/>, as Blazor opens one: a scope with no request, marked as a circuit as
    /// <c>Routes</c> marks it, whose user is the session's principal (the account's claims, its own agency among them, and
    /// the session's id).
    /// </summary>
    private async Task<AsyncServiceScope> CircuitAsync(TestAccount account, string sessionId)
    {
        var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<CircuitClientAddress>().Set(CircuitAddress);
        var user = await services.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(account.Email)
            ?? throw new InvalidOperationException($"No account {account.Email}.");
        var principal = await services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user);
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(AuditClaims.SessionId, sessionId));
        ((IHostEnvironmentAuthenticationStateProvider)services.GetRequiredService<AuthenticationStateProvider>())
            .SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
        return scope;
    }

    private static async Task SwitchThroughTheApiAsync(ApiClient client, Guid agencyId)
    {
        await JsonAsync(await client.PutAsync("/api/v1/auth/active-agency", new { agencyId }));
        client.StateAgency(agencyId);
    }

    private async Task<List<Modules.Records.Application.ReadModels.AuditLogReadModel>> RowsAsync(TestAccount account, string action) =>
        (await host.AuditRowsOfAsync(account.UserId)).Where(r => r.ActionType == action).ToList();

    [Fact]
    public async Task A_circuit_works_in_the_agency_its_session_works_in_not_the_accounts_own()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        // The React app moved the session; the circuit's principal still names the account's own agency.
        await SwitchThroughTheApiAsync(client, f.Other);

        await using var circuit = await CircuitAsync(f.Account, await SessionIdAsync(f.Account));
        var context = circuit.ServiceProvider.GetRequiredService<IActiveAgencyContext>();
        var tenant = circuit.ServiceProvider.GetRequiredService<ITenantProvider>();
        Assert.IsType<BlazorTenantProvider>(tenant);

        // Before the layout loads it, a circuit works in no agency: never the agency its claims name.
        Assert.Equal(Guid.Empty, tenant.GetAgencyId());

        await context.EnsureLoadedAsync();
        Assert.Equal(f.Other, context.ActiveAgencyId);
        Assert.Equal(f.Other, tenant.GetAgencyId());
        Assert.Equal("Orchard Police", context.ActiveAgencyName);
        // Where it may go: the agencies it may work in now, by name; not the inactive one or one it is not in.
        Assert.Equal([(f.Home, "Harbor Police"), (f.Other, "Orchard Police")], context.AvailableAgencies.Select(a => (a.Id, a.Name)));
        Assert.True(await context.MatchesSessionAsync());
    }

    [Fact]
    public async Task A_choice_in_the_header_moves_the_session_through_the_switch_and_is_recorded_in_both_agencies()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        var sessionId = await SessionIdAsync(f.Account);
        await using var circuit = await CircuitAsync(f.Account, sessionId);
        var context = circuit.ServiceProvider.GetRequiredService<IActiveAgencyContext>();
        await context.EnsureLoadedAsync();
        Assert.Equal(f.Home, context.ActiveAgencyId);

        Assert.Equal(AgencySelectionResult.Reload, await context.SetActiveAgencyAsync(f.Other));
        Assert.Equal(f.Other, context.ActiveAgencyId);
        Assert.Equal(f.Other, circuit.ServiceProvider.GetRequiredService<ITenantProvider>().GetAgencyId());

        // The session moved, not the circuit alone: the React app's next request works there too.
        Assert.Equal(f.Other, Assert.Single(await host.SessionsOfAsync(f.Account.UserId)).ActiveAgencyId);
        Assert.Equal(f.Other, (await JsonAsync(await client.GetAsync("/api/v1/auth/me"))).GetProperty("agencyId").GetGuid());

        // One row in the agency left and one in the agency entered (D8), from the circuit and naming the session.
        var changed = await RowsAsync(f.Account, AuthenticationActions.ActiveAgencyChanged);
        Assert.Equal(new[] { f.Home, f.Other }.Order(), changed.Select(r => r.AgencyId!.Value).Order());
        Assert.All(changed, r =>
        {
            Assert.Equal(AuditOutcomes.Succeeded, r.Outcome);
            Assert.Equal(sessionId, r.SessionId);
            Assert.Equal(AuditSources.Web, r.Source);
            Assert.Equal(ActiveAgencySwitcher.SwitchStep, r.EventType);
            Assert.Equal(CircuitAddress, r.ClientAddress);
        });

        // The agency already active writes nothing; nor does a choice while a page holds the selection lock.
        var before = (await host.AuditRowsOfAsync(f.Account.UserId)).Count;
        Assert.Equal(AgencySelectionResult.Unchanged, await context.SetActiveAgencyAsync(f.Other));
        using (context.AcquireSelectionLock())
            Assert.Equal(AgencySelectionResult.Unchanged, await context.SetActiveAgencyAsync(f.Home));
        Assert.Equal(before, (await host.AuditRowsOfAsync(f.Account.UserId)).Count);
        Assert.Equal(f.Other, Assert.Single(await host.SessionsOfAsync(f.Account.UserId)).ActiveAgencyId);
    }

    [Fact]
    public async Task A_choice_the_account_may_not_work_in_is_refused_recorded_and_moves_nothing()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        await using var circuit = await CircuitAsync(f.Account, await SessionIdAsync(f.Account));
        var context = circuit.ServiceProvider.GetRequiredService<IActiveAgencyContext>();
        await context.EnsureLoadedAsync();

        // An agency the header never offered (a page altered in the browser, or a list out of date): the switch decides,
        // and the page reloads to show where the session may go.
        foreach (var refused in new[] { f.NotAMember, f.Inactive, Guid.Empty })
            Assert.Equal(AgencySelectionResult.Reload, await context.SetActiveAgencyAsync(refused));

        Assert.Equal(f.Home, context.ActiveAgencyId);
        Assert.Null(Assert.Single(await host.SessionsOfAsync(f.Account.UserId)).ActiveAgencyId);
        var rows = await RowsAsync(f.Account, AuthenticationActions.ActiveAgencyRefused);
        Assert.Equal(3, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(AuditOutcomes.Denied, r.Outcome);
            Assert.Equal(f.Home, r.AgencyId);
        });
        Assert.Empty(await RowsAsync(f.Account, AuthenticationActions.ActiveAgencyChanged));
    }

    [Fact]
    public async Task At_a_navigation_the_circuit_finds_the_session_has_moved_and_a_page_loaded_again_works_there()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        var sessionId = await SessionIdAsync(f.Account);
        await using var circuit = await CircuitAsync(f.Account, sessionId);
        var context = circuit.ServiceProvider.GetRequiredService<IActiveAgencyContext>();
        var tenant = circuit.ServiceProvider.GetRequiredService<ITenantProvider>();
        await context.EnsureLoadedAsync();
        Assert.True(await context.MatchesSessionAsync());

        // Another tab, or the React app, moves the session.
        await SwitchThroughTheApiAsync(client, f.Other);
        Assert.False(await context.MatchesSessionAsync());
        // Until the page loads again, the circuit keeps the agency its header shows, so the screen and its actions agree.
        Assert.Equal(f.Home, tenant.GetAgencyId());

        await using (var again = await CircuitAsync(f.Account, sessionId))
        {
            var reloaded = again.ServiceProvider.GetRequiredService<IActiveAgencyContext>();
            await reloaded.EnsureLoadedAsync();
            Assert.Equal(f.Other, reloaded.ActiveAgencyId);
            Assert.True(await reloaded.MatchesSessionAsync());
        }

        // The session ends (signed out elsewhere): the circuit no longer matches it, and a circuit of it works nowhere.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("/api/v1/auth/sign-out")).StatusCode);
        Assert.False(await context.MatchesSessionAsync());
        await using var ended = await CircuitAsync(f.Account, sessionId);
        var endedContext = ended.ServiceProvider.GetRequiredService<IActiveAgencyContext>();
        await endedContext.EnsureLoadedAsync();
        Assert.Equal(Guid.Empty, endedContext.ActiveAgencyId);
        Assert.Empty(endedContext.AvailableAgencies);
    }

    [Fact]
    public async Task A_circuit_whose_account_may_work_in_no_agency_now_works_in_none()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        var sessionId = await SessionIdAsync(f.Account);
        await using var circuit = await CircuitAsync(f.Account, sessionId);
        var context = circuit.ServiceProvider.GetRequiredService<IActiveAgencyContext>();
        await context.EnsureLoadedAsync();
        Assert.Equal(f.Home, context.ActiveAgencyId);

        // Both its agencies are deactivated (no security stamp changes, so the session stays open).
        await host.SetAgencyActiveAsync(f.Home, false);
        await host.SetAgencyActiveAsync(f.Other, false);
        await host.ForgetCachedSessionAsync(sessionId);

        // The open circuit finds out at its next navigation, and the page loaded again works nowhere and offers nothing.
        Assert.False(await context.MatchesSessionAsync());
        await using var again = await CircuitAsync(f.Account, sessionId);
        var reloaded = again.ServiceProvider.GetRequiredService<IActiveAgencyContext>();
        await reloaded.EnsureLoadedAsync();
        Assert.Equal(Guid.Empty, reloaded.ActiveAgencyId);
        Assert.False(reloaded.HasSelectedAgency);
        Assert.Empty(reloaded.AvailableAgencies);
        Assert.Equal(Guid.Empty, again.ServiceProvider.GetRequiredService<ITenantProvider>().GetAgencyId());
    }

    [Fact]
    public async Task A_circuit_put_back_from_an_agency_the_account_left_is_recorded_once()
    {
        var f = await TwoAgencyAccountAsync();
        using var client = await host.SignedInAsync(f.Account);
        var sessionId = await SessionIdAsync(f.Account);
        // The stored choice names an agency the account may no longer work in (D5), with no request since to reset it.
        await host.SetStoredActiveAgencyAsync(sessionId, f.NotAMember);

        await using var circuit = await CircuitAsync(f.Account, sessionId);
        var context = circuit.ServiceProvider.GetRequiredService<IActiveAgencyContext>();
        await context.EnsureLoadedAsync();
        Assert.Equal(f.Home, context.ActiveAgencyId);
        Assert.True(await context.MatchesSessionAsync());

        Assert.Null(Assert.Single(await host.SessionsOfAsync(f.Account.UserId)).ActiveAgencyId);
        var reset = Assert.Single(await RowsAsync(f.Account, AuthenticationActions.ActiveAgencyReset));
        Assert.Equal(ActiveAgencyContext.CircuitStep, reset.EventType);
        Assert.Equal(f.Home, reset.AgencyId);
        Assert.Equal(sessionId, reset.SessionId);
    }

    [Fact]
    public async Task A_circuit_reads_only_its_own_principals_open_session()
    {
        var f = await TwoAgencyAccountAsync();
        var stranger = await host.CreateUserAsync(RoleNames.Officer, f.Other);
        using var client = await host.SignedInAsync(f.Account);
        using var strangerClient = await host.SignedInAsync(stranger);
        await SwitchThroughTheApiAsync(client, f.Other);
        var sessionId = await SessionIdAsync(f.Account);
        var strangersSession = await SessionIdAsync(stranger);

        await using var scope = host.Services.CreateAsyncScope();
        var switcher = scope.ServiceProvider.GetRequiredService<ActiveAgencySwitcher>();
        async Task<ClaimsPrincipal> PrincipalAsync(TestAccount account, string? session)
        {
            var user = await scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(account.Email);
            var principal = await scope.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user!);
            if (session is not null)
                ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(AuditClaims.SessionId, session));
            return principal;
        }

        // Its own session: the agency it works in, and where it may go.
        var own = await switcher.CurrentAsync(await PrincipalAsync(f.Account, sessionId), "Test", CancellationToken.None);
        Assert.Equal(f.Other, own!.AgencyId);
        Assert.Equal([f.Home, f.Other], own.Agencies.Select(a => a.Id));

        // Another account's session id, or none: no agency, never the other session's or the account's own.
        foreach (var principal in new[] { await PrincipalAsync(stranger, sessionId), await PrincipalAsync(f.Account, null),
                     await PrincipalAsync(f.Account, strangersSession) })
        {
            var none = await switcher.CurrentAsync(principal, "Test", CancellationToken.None);
            Assert.Equal(Guid.Empty, none!.AgencyId);
            Assert.Empty(none.Agencies);
        }

        // A principal that works in no agency (Super: no agency claim) gets no answer at all.
        var super = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, f.Account.UserId.ToString()), new Claim(ClaimTypes.Role, RoleNames.Super),
             new Claim(AuditClaims.SessionId, sessionId)], "Test"));
        Assert.Null(await switcher.CurrentAsync(super, "Test", CancellationToken.None));
    }

    [Fact]
    public async Task Work_the_host_runs_as_a_user_with_no_session_keeps_the_accounts_own_agency()
    {
        // The demo seeder signs a scope in as an account, with no session: it works in the account's own agency, as before.
        var f = await TwoAgencyAccountAsync();
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var user = await services.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(f.Account.Email);
        var principal = await services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user!);
        ((IHostEnvironmentAuthenticationStateProvider)services.GetRequiredService<AuthenticationStateProvider>())
            .SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));

        Assert.Equal(f.Home, services.GetRequiredService<ITenantProvider>().GetAgencyId());
    }
}

/// <summary>Classic B0, D8 through the classic header: a switch that cannot be recorded does not happen, and says so.</summary>
public sealed class ActiveAgencyContextAuditFailureTests(FailingSwitchAuditHost host) : IClassFixture<FailingSwitchAuditHost>
{
    [Fact]
    public async Task A_choice_that_cannot_be_recorded_moves_nothing()
    {
        var home = Guid.NewGuid();
        var other = Guid.NewGuid();
        await host.EnsureAgencyAsync(home, name: "Harbor Police", code: "HAR");
        await host.EnsureAgencyAsync(other, name: "Orchard Police", code: "ORC");
        var account = await host.CreateUserAsync(RoleNames.Officer, home);
        await host.AddMembershipAsync(account.UserId, other);
        using var client = await host.SignedInAsync(account);
        var sessionId = Assert.Single(await host.SessionsOfAsync(account.UserId)).Id;

        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        services.GetRequiredService<CircuitClientAddress>().Set("203.0.113.7");
        var user = await services.GetRequiredService<UserManager<ApplicationUser>>().FindByEmailAsync(account.Email);
        var principal = await services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>().CreateAsync(user!);
        ((ClaimsIdentity)principal.Identity!).AddClaim(new Claim(AuditClaims.SessionId, sessionId));
        ((IHostEnvironmentAuthenticationStateProvider)services.GetRequiredService<AuthenticationStateProvider>())
            .SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
        var context = services.GetRequiredService<IActiveAgencyContext>();
        await context.EnsureLoadedAsync();

        host.FailSwitchRows = true;
        try
        {
            Assert.Equal(AgencySelectionResult.NotRecorded, await context.SetActiveAgencyAsync(other));
        }
        finally
        {
            host.FailSwitchRows = false;
        }

        Assert.Equal(home, context.ActiveAgencyId);
        Assert.Null(Assert.Single(await host.SessionsOfAsync(account.UserId)).ActiveAgencyId);
        Assert.Equal(home, (await JsonAsync(await client.GetAsync("/api/v1/auth/me"))).GetProperty("agencyId").GetGuid());
    }
}
