using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using Modules.Records.UI.Shared;
using Modules.Records.UI.Tests.Authorization;
using Modules.Records.UI.Tests.Printing;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// Classic B0, case 13 (D19), the layout's half: a choice in the header reloads the page from the server once the session
/// has moved, and says so when the move could not be recorded; and before each navigation in the circuit a page whose
/// session works in another agency now loads from the server instead, unless a page holds the selection lock.
/// </summary>
public sealed class MainLayoutAgencyTests : IDisposable
{
    private static readonly Guid Harbor = new("6f1d2c3b-0000-4000-8000-00000000000a");
    private static readonly Guid Orchard = new("6f1d2c3b-0000-4000-8000-00000000000b");
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);

    private readonly BunitContext _context = new();
    private readonly FakeAgency _agency = new();
    private readonly FakeState _state = new();
    private readonly FakeUser _user = new();
    private readonly BunitAuthorizationContext _auth;

    public MainLayoutAgencyTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.ComponentFactories.AddStub<NavMenu>();
        _context.ComponentFactories.AddStub<ApplicationActivityHandler>();
        _context.ComponentFactories.AddStub<KeyboardShortcutHandler>();
        _context.ComponentFactories.AddStub<MaintenanceBanner>();
        _context.ComponentFactories.AddStub<AuditAlertBanner>();
        _context.Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        _context.Services.AddSingleton<IActiveAgencyContext>(_agency);
        _context.Services.AddSingleton<ICurrentUserContext>(_user);
        _context.Services.AddSingleton<IAgencyRolePermissions>(new RenamedRecords());
        _context.Services.AddSingleton<IAgencyClock>(new AgencyClock(
            new FakeAgencyConfigurationService(new() { [ConfigurationKeys.TimeZoneId] = "America/Chicago" }),
            NullLogger<AgencyClock>.Instance, new FixedTime(Now)));
        _context.Services.AddSingleton<IAgencyStateService>(_state);
        _auth = _context.AddAuthorization();
        _auth.SetAuthorized("officer");
    }

    public void Dispose() => _context.Dispose();

    private BunitNavigationManager Navigation => _context.Services.GetRequiredService<BunitNavigationManager>();

    private IRenderedComponent<MainLayout> RenderLayout()
    {
        var layout = _context.Render<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<p>page body</p>"))));
        layout.WaitForAssertion(() => Assert.Contains("page body", layout.Markup));
        return layout;
    }

    private List<NavigationHistory> FullLoads() => Navigation.History.Where(h => h.Options.ForceLoad).ToList();

    [Fact]
    public void Before_a_navigation_a_page_whose_session_works_elsewhere_now_loads_from_the_server()
    {
        _agency.Matches = false;
        var layout = RenderLayout();

        Navigation.NavigateTo("/incidents");

        layout.WaitForAssertion(() => Assert.EndsWith("/incidents", Assert.Single(FullLoads()).Uri));
        Assert.DoesNotContain(Navigation.History, h => !h.Options.ForceLoad && h.State == NavigationState.Succeeded);
    }

    [Fact]
    public void A_page_whose_session_works_where_it_shows_navigates_in_the_circuit()
    {
        var layout = RenderLayout();

        Navigation.NavigateTo("/incidents");

        layout.WaitForAssertion(() => Assert.Contains(Navigation.History, h => h.State == NavigationState.Succeeded));
        Assert.Empty(FullLoads());
        Assert.Equal(1, _agency.MatchChecks);
    }

    [Fact]
    public void A_page_that_holds_the_selection_lock_keeps_its_agency_until_a_later_navigation()
    {
        _agency.Matches = false;
        _agency.Locked = true;
        var layout = RenderLayout();

        Navigation.NavigateTo("/incidents");

        layout.WaitForAssertion(() => Assert.Contains(Navigation.History, h => h.State == NavigationState.Succeeded));
        Assert.Empty(FullLoads());
        Assert.Equal(0, _agency.MatchChecks);
    }

    [Fact]
    public void A_choice_in_the_header_that_moved_the_session_reloads_the_page_from_the_server()
    {
        var layout = RenderLayout();

        layout.Find("#active-agency-selector").Change(Orchard.ToString());

        Assert.Equal([Orchard], _agency.Chosen);
        layout.WaitForAssertion(() => Assert.Single(FullLoads()));
        // If a page with unsaved changes stops the load, the circuit does not keep the old agency's state settings.
        Assert.Equal(1, _state.Resets);
    }

    [Fact]
    public void The_reload_after_a_choice_goes_once_and_leaves_the_next_navigation_checked()
    {
        var browser = new StoppedLoads();
        _context.Services.AddSingleton<NavigationManager>(browser);
        _agency.Matches = false;
        var layout = RenderLayout();

        layout.Find("#active-agency-selector").Change(Orchard.ToString());

        // A reload, which asks no location-changing handler; the browser's leave prompt stopped it here.
        layout.WaitForAssertion(() => Assert.Equal(["http://localhost/"], browser.FullLoads));
        Assert.Equal(0, _agency.MatchChecks);

        // So the page's next navigation is checked, and loads from the server while the circuit is behind the session.
        layout.InvokeAsync(() => browser.NavigateTo("/incidents")).GetAwaiter().GetResult();
        Assert.Equal(["http://localhost/", "http://localhost/incidents"], browser.FullLoads);
        Assert.Equal(1, _agency.MatchChecks);
    }

    [Fact]
    public async Task After_a_load_from_the_server_that_did_not_happen_the_pages_own_navigation_is_checked_again()
    {
        var browser = new StoppedLoads();
        _context.Services.AddSingleton<NavigationManager>(browser);
        _agency.Matches = false;
        var layout = RenderLayout();

        await layout.InvokeAsync(() => browser.NavigateTo("/incidents"));
        Assert.Equal(["http://localhost/incidents"], browser.FullLoads);

        // A page's unsaved-changes prompt stopped the load; the user confirms, and the page navigates in code (or the user
        // goes back): that navigation is checked too, and loads from the server.
        await layout.InvokeAsync(() => browser.NavigateTo("/incidents"));

        Assert.Equal(["http://localhost/incidents", "http://localhost/incidents"], browser.FullLoads);
        Assert.Equal(2, _agency.MatchChecks);
    }

    [Fact]
    public async Task After_a_load_from_the_server_that_did_not_happen_the_next_link_followed_is_checked_again()
    {
        var browser = new StoppedLoads();
        _context.Services.AddSingleton<NavigationManager>(browser);
        _agency.Matches = false;
        var layout = RenderLayout();

        await layout.InvokeAsync(() => browser.NavigateTo("/incidents"));
        Assert.Equal(["http://localhost/incidents"], browser.FullLoads);

        // The load did not happen (a page's unsaved-changes prompt was cancelled), and the user follows a link.
        Assert.False(await layout.InvokeAsync(() => browser.FollowLinkAsync("http://localhost/arrests")));

        Assert.Equal(["http://localhost/incidents", "http://localhost/arrests"], browser.FullLoads);
        Assert.Equal(2, _agency.MatchChecks);
    }

    /// <summary>
    /// A browser as Blazor Server drives it: a navigation in code asks every location-changing handler first, a full load
    /// too, and a reload asks none; here every full load is then stopped (a page's unsaved-changes prompt, cancelled), so the
    /// circuit stays put.
    /// </summary>
    private sealed class StoppedLoads : NavigationManager
    {
        public StoppedLoads() => Initialize("http://localhost/", "http://localhost/");

        public List<string> FullLoads { get; } = [];

        // As Blazor Server's: straight to the browser, asking no location-changing handler.
        public override void Refresh(bool forceReload = false) => FullLoads.Add(Uri);

        public async Task<bool> FollowLinkAsync(string uri)
        {
            if (!await NotifyLocationChangingAsync(uri, null, isNavigationIntercepted: true))
                return false;
            Uri = uri;
            NotifyLocationChanged(isInterceptedLink: true);
            return true;
        }

        protected override void SetNavigationLockState(bool value) { }

        protected override void NavigateToCore(string uri, NavigationOptions options)
        {
            var absolute = ToAbsoluteUri(uri).AbsoluteUri;
            var allowed = NotifyLocationChangingAsync(absolute, null, isNavigationIntercepted: false).AsTask().GetAwaiter().GetResult();
            if (!allowed)
                return;
            if (options.ForceLoad)
            {
                FullLoads.Add(absolute);
                return;
            }
            Uri = absolute;
            NotifyLocationChanged(isInterceptedLink: false);
        }
    }

    [Fact]
    public void A_choice_whose_switch_failed_reloads_the_page_rather_than_ending_the_circuit()
    {
        _agency.Failure = new InvalidOperationException("The accounts database is unavailable.");
        var layout = RenderLayout();

        layout.Find("#active-agency-selector").Change(Orchard.ToString());

        layout.WaitForAssertion(() => Assert.Single(FullLoads()));
    }

    [Fact]
    public void A_choice_that_could_not_be_recorded_says_so_and_shows_where_the_session_works()
    {
        _agency.Answer = AgencySelectionResult.NotRecorded;
        var layout = RenderLayout();

        layout.Find("#active-agency-selector").Change(Orchard.ToString());

        layout.WaitForAssertion(() => Assert.Equal(
            "The agency was not changed: the change could not be recorded. Try again.",
            layout.Find(".top-header-agency [role=alert]").TextContent));
        Assert.Equal(Harbor.ToString(), layout.Find("#active-agency-selector").GetAttribute("value"));
        Assert.Empty(FullLoads());
    }

    /// <summary>The layout's banner for a session in no agency whose account has a home agency (D10).</summary>
    private const string NoAgencyBanner = "its pages are unavailable until an administrator restores your agency access";

    [Fact]
    public void A_session_in_no_agency_whose_account_has_a_home_agency_sees_the_banner_in_place_of_the_page()
    {
        // It holds no agency permission (ActiveAgencyPermissions), so the page would only send requests the server refuses.
        _auth.SetClaims(new System.Security.Claims.Claim("agency", Harbor.ToString()));
        _agency.Active = Guid.Empty;

        var layout = _context.Render<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<p>page body</p>"))));

        layout.WaitForAssertion(() => Assert.Contains(NoAgencyBanner, layout.Markup));
        Assert.DoesNotContain("page body", layout.Markup);
        Assert.Contains("id=\"main-content\"", layout.Markup);
    }

    [Fact]
    public void An_account_with_no_home_agency_keeps_the_page_in_no_agency()
    {
        // A jurisdiction administrator holds the default role set in no agency, as before: the page, and the old banner.
        _agency.Active = Guid.Empty;

        var layout = RenderLayout();

        Assert.Contains("Record creation is disabled", layout.Markup);
        Assert.DoesNotContain(NoAgencyBanner, layout.Markup);
    }

    [Fact]
    public void A_session_in_its_agency_shows_the_page_and_no_banner()
    {
        _auth.SetClaims(new System.Security.Claims.Claim("agency", Harbor.ToString()));

        var layout = RenderLayout();

        Assert.DoesNotContain(NoAgencyBanner, layout.Markup);
        Assert.DoesNotContain("Record creation is disabled", layout.Markup);
    }

    private sealed class FakeAgency : IActiveAgencyContext
    {
        public bool Matches { get; set; } = true;
        public bool Locked { get; set; }
        public AgencySelectionResult Answer { get; set; } = AgencySelectionResult.Reload;
        public Exception? Failure { get; set; }
        public int MatchChecks { get; private set; }
        public List<Guid> Chosen { get; } = [];

        public event Action? Changed { add { } remove { } }
        public IReadOnlyList<ActiveAgencyOption> AvailableAgencies { get; } =
            [new(Harbor, "Harbor Police", "HAR"), new(Orchard, "Orchard Police", "ORC")];
        public Guid Active { get; set; } = Harbor;
        public Guid ActiveAgencyId => Active;
        public string? ActiveAgencyName => "Harbor Police";
        public bool HasLoaded => true;
        public bool HasAvailableAgencies => true;
        public bool HasSelectedAgency => Active != Guid.Empty;
        public bool IsSelectionLocked => Locked;
        public Task EnsureLoadedAsync() => Task.CompletedTask;

        public Task<AgencySelectionResult> SetActiveAgencyAsync(Guid agencyId)
        {
            Chosen.Add(agencyId);
            return Failure is null ? Task.FromResult(Answer) : Task.FromException<AgencySelectionResult>(Failure);
        }

        public Task<bool> MatchesSessionAsync()
        {
            MatchChecks++;
            return Task.FromResult(Matches);
        }

        public IDisposable AcquireSelectionLock() => throw new NotSupportedException();
    }

    private sealed class FakeState : IAgencyStateService
    {
        public int Resets { get; private set; }
        public AgencyStateSettings Current => AgencyStateSettings.Unknown;
        public Task<AgencyStateSettings> GetAsync() => Task.FromResult(AgencyStateSettings.Unknown);
        public void Reset() => Resets++;
    }

    [Fact]
    public void The_header_shows_the_role_held_in_the_agency_by_the_agencys_name_for_it()
    {
        // Roadmap 1.3R, R12: not the sign-in's role claim, which says Officer here.
        _auth.SetRoles(RoleNames.Officer);
        _user.Roles = [RoleNames.Records];
        Assert.All(RoleTexts(RenderLayout()), text => Assert.Equal("Front desk", text));

        // Nobody's role, when none is held here.
        _user.Roles = [];
        Assert.Empty(RenderLayout().FindAll(".top-header-user-role"));

        static List<string> RoleTexts(IRenderedComponent<MainLayout> layout)
        {
            var texts = layout.FindAll(".top-header-user-role").Select(e => e.TextContent).ToList();
            Assert.NotEmpty(texts);
            return texts;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Only_a_demo_visitor_is_not_offered_a_password_and_second_factor_of_their_own(bool demo)
    {
        _user.IsDemoUser = demo;

        var layout = RenderLayout();

        Assert.Equal(demo ? 0 : 2, layout.FindAll(".top-header-icon").Count);
        Assert.Equal(!demo, layout.FindComponent<Stub<NavMenu>>().Instance.Parameters.Get(menu => menu.HasOwnAccount));
    }

    /// <summary>The default roles, one of them renamed by the agency.</summary>
    private sealed class RenamedRecords : TestAuthorization.DefaultRolesOnly, IAgencyRolePermissions
    {
        public string NameOf(Guid agencyId, string role) => role == RoleNames.Records ? "Front desk" : RoleNames.DisplayName(role);
    }

    private sealed class FakeUser : ICurrentUserContext
    {
        public IReadOnlyList<string> Roles { get; set; } = [];
        public bool IsInRole(string roleName) => Roles.Contains(roleName);
        public bool IsDemoUser { get; set; }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
