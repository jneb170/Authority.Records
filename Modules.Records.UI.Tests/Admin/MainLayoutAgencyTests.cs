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
        _context.Services.AddSingleton<ICurrentUserContext>(new FakeUser());
        _context.Services.AddSingleton<IAgencyClock>(new AgencyClock(
            new FakeAgencyConfigurationService(new() { [ConfigurationKeys.TimeZoneId] = "America/Chicago" }),
            NullLogger<AgencyClock>.Instance, new FixedTime(Now)));
        _context.Services.AddSingleton<IAgencyStateService>(_state);
        _context.AddAuthorization().SetAuthorized("officer");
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
        public Guid ActiveAgencyId => Harbor;
        public string? ActiveAgencyName => "Harbor Police";
        public bool HasLoaded => true;
        public bool HasAvailableAgencies => true;
        public bool HasSelectedAgency => true;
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

    private sealed class FakeUser : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool IsDemoUser => false;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
