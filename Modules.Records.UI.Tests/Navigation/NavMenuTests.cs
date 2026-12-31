using System.Security.Claims;
using Bunit;
using Bunit.TestDoubles;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.UI.Authorization;
using Modules.Records.UI.Shared;

namespace Modules.Records.UI.Tests.Navigation;

/// <summary>
/// The menu on the pages the host still serves is the React app's own (<see cref="HostMenu"/>): what it shows to whom, which
/// links leave Blazor's router, and the counts beside two of its entries.
/// </summary>
public sealed class NavMenuTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly Counts _counts = new();
    private readonly BunitAuthorizationContext _auth;

    public NavMenuTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.Services.AddSingleton<ISender>(_counts);
        _context.Services.AddSingleton(TimeProvider.System);
        _auth = _context.AddAuthorization().SetAuthorized("admin");
    }

    public void Dispose() => _context.Dispose();

    private IRenderedComponent<NavMenu> Render(bool demoOffered = false, string at = "/admin/logs", params string[] roles)
    {
        _context.Services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection([new("Demo:Enabled", demoOffered ? "true" : "false")]).Build());
        Navigation.NavigateTo(at);
        return _context.Render<NavMenu>(p => p.Add(m => m.Roles, roles));
    }

    private BunitNavigationManager Navigation => _context.Services.GetRequiredService<BunitNavigationManager>();

    private static string[] Labels(IRenderedComponent<NavMenu> menu) =>
        [.. menu.FindAll(".menu-link > span:first-of-type").Select(e => e.TextContent)];

    private static string[] Groups(IRenderedComponent<NavMenu> menu) =>
        [.. menu.FindAll(".menu-fold > span:first-child").Select(e => e.TextContent)];

    [Fact]
    public void Shows_what_the_user_may_open_and_no_empty_section()
    {
        _auth.SetPolicies(Permissions.AdminNameIndex, Permissions.CaseRead);

        var menu = Render();

        // Cases needs incident.read too. My settings and Help are everybody's, and so are the theme and density under Display.
        Assert.Equal(["Nicknames", "Name index settings", "My settings", "Help"], Labels(menu));
        Assert.Equal(["Administration", "Personal", "Display"], Groups(menu));
        Assert.Equal(["Lists and templates", "System"], menu.FindAll("h3").Select(h => h.TextContent));
        Assert.Empty(_counts.Asked);
    }

    private static string[] OpenGroups(IRenderedComponent<NavMenu> menu) =>
        [.. menu.FindAll(".menu-fold[aria-expanded=true]").Select(b => b.GetAttribute("data-group")!)];

    [Fact]
    public void Opens_with_the_places_of_the_persons_job_in_its_order_and_folds_the_rest()
    {
        _auth.SetPolicies(Permissions.RecordsRead, Permissions.IncidentRead, Permissions.CaseRead, Permissions.CitationRead,
            Permissions.NameRead, Permissions.AdminOrg);

        var menu = Render(roles: RoleNames.Investigator);

        // As the React app has it (navigation.test.ts): each place once, and out of the group it came from.
        Assert.Equal(["Home", "Search", "Cases", "Incidents", "Names", "Citations", "Organizations"], Labels(menu)[..7]);
        Assert.Equal(["Daily work", "Patrol", "Indexes", "Administration", "Personal", "Display"], Groups(menu));
        Assert.Equal(["Daily work", "Personal"], OpenGroups(menu));
    }

    [Theory]
    [InlineData("Administration", Permissions.AdminOrg)]
    [InlineData("Investigations", Permissions.AdminOrg, Permissions.EvidenceRead)]
    public void Opens_the_first_group_for_somebody_whose_job_names_no_place(string open, params string[] permissions)
    {
        _auth.SetPolicies(permissions);

        Assert.Equal([open, "Personal"], OpenGroups(Render()));
    }

    [Fact]
    public void Reads_the_work_of_a_role_the_agency_made_from_what_it_may_do()
    {
        HashSet<string> held = [Permissions.IncidentWrite, Permissions.EvidenceCustody];

        Assert.Equal(["/app/incidents", "/app/evidence", "/app/property"], HostMenu.DailyPlaces(["custom-1"], held));
        // Beside a standard role, the work it brings and not what that role may write for coverage.
        Assert.Equal(["/admin/logs", "/app/evidence", "/app/admin/interfaces", "/app/property"],
            HostMenu.DailyPlaces([RoleNames.Auditor, "custom-1"], held));
        // Custodian of records is a standard role with no places, held beside another: it takes none away.
        Assert.Equal(HostMenu.DailyPlaces(["custom-1"], held), HostMenu.DailyPlaces([RoleNames.CustodianOfRecords, "custom-1"], held));
        Assert.Empty(HostMenu.DailyPlaces([], held));
    }

    [Fact]
    public void Names_the_person_whose_folds_the_script_keeps_and_a_list_for_each_heading()
    {
        var id = Guid.NewGuid();
        _auth.SetClaims(new Claim(ClaimTypes.NameIdentifier, id.ToString()));
        _auth.SetPolicies(Permissions.IncidentRead, Permissions.AdminOrg, Permissions.SuperJurisdictions);

        var menu = Render();

        // As the React app keeps them: `ar.menu.{userId}`, by the group's title.
        Assert.Equal(id.ToString(), menu.Find("nav").GetAttribute("data-user"));
        Assert.Equal(["Patrol", "Administration", "Personal", "System", "Display"], menu.FindAll(".menu-fold").Select(b => b.GetAttribute("data-group")));
        Assert.All(menu.FindAll(".menu-fold"), b => Assert.Single(menu.FindAll($"#{b.GetAttribute("aria-controls")}")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shows_a_demo_entry_only_where_the_demo_is_offered(bool offered)
    {
        _auth.SetPolicies(Permissions.AdminConfig);

        Assert.Equal(offered, Labels(Render(offered)).Contains("Added fields"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shows_an_entry_that_waits_for_a_setting_only_while_the_agency_has_it_on(bool on)
    {
        _auth.SetPolicies(Permissions.IncidentRead, Permissions.IncidentRecordsCheck);
        _counts.RecordsReviewOn = on;

        Assert.Equal(on, Labels(Render()).Contains("Reports to check"));
        Assert.Equal([typeof(GetClientSettingsQuery)], _counts.Asked);
    }

    [Fact]
    public void Nobody_who_may_not_open_such_an_entry_has_the_setting_read_for_it()
    {
        _auth.SetPolicies(Permissions.IncidentRead);
        _counts.RecordsReviewOn = true;

        Assert.DoesNotContain("Reports to check", Labels(Render()));
        Assert.Empty(_counts.Asked);
    }

    [Fact]
    public void A_React_screen_is_left_to_the_browser_and_the_page_shown_is_marked()
    {
        _auth.SetPolicies(Permissions.AdminNameIndex, PermissionPolicyProvider.AnyOf(Permissions.AdminRoles, Permissions.AuditRead));

        var menu = Render(at: "/admin/nicknames");

        // Blazor's router takes no link that names a target.
        Assert.Equal("_top", menu.Find("a[href='/app/admin/roles']").GetAttribute("target"));
        Assert.False(menu.Find("a[href='/admin/nicknames']").HasAttribute("target"));
        Assert.Equal("/admin/nicknames", Assert.Single(menu.FindAll("[aria-current=page]")).GetAttribute("href"));
    }

    [Fact]
    public void Shows_the_counts_beside_their_entries_and_reads_them_once_a_minute_at_most()
    {
        _auth.SetPolicies(Permissions.InterfaceReview, Permissions.InterfaceRead);

        var menu = Render();

        menu.WaitForAssertion(() => Assert.Equal(2, menu.FindAll(".menu-link .menu-count").Count));
        Assert.Contains("5 waiting, 2 too long", menu.Find("a[href='/app/incoming'] .menu-count").TextContent);
        Assert.Contains("1 connection needs attention", menu.Find("a[href='/app/admin/interfaces'] .menu-count").TextContent);
        // Also beside each group's heading, where the stylesheet shows it while the group is folded.
        Assert.Contains("5 waiting", menu.Find("[data-group=Records] .menu-count").TextContent);
        Assert.Contains("1 connection", menu.Find("[data-group=Administration] .menu-count").TextContent);
        Navigation.NavigateTo("/admin/hotkeys");
        Assert.Equal([typeof(GetSuggestionCountsQuery), typeof(GetInterfaceAlertQuery)], _counts.Asked);
    }

    [Fact]
    public void A_count_that_cannot_be_read_leaves_the_menu_without_it()
    {
        _auth.SetPolicies(Permissions.InterfaceReview, Permissions.InterfaceRead);
        _counts.Fails = true;

        var menu = Render();

        menu.WaitForAssertion(() => Assert.Equal(2, _counts.Asked.Count));
        Assert.Empty(menu.FindAll(".menu-count"));
        Assert.Contains("Incoming review", Labels(menu));
    }

    [Fact]
    public void The_users_own_password_and_second_factor_are_offered_to_those_who_have_them()
    {
        Assert.Empty(Render().FindAll(".menu-account"));

        var links = _context.Render<NavMenu>(p => p.Add(m => m.HasOwnAccount, true)).FindAll(".menu-account a");

        Assert.Equal(["/account/change-password", "/account/mfa"], links.Select(a => a.GetAttribute("href")));
    }

    private sealed class Counts : ISender
    {
        public bool Fails { get; set; }
        public bool RecordsReviewOn { get; set; }
        public List<Type> Asked { get; } = [];

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            Asked.Add(request.GetType());
            if (Fails) return Task.FromException<TResponse>(new InvalidOperationException("Not now."));
            object answer = request switch
            {
                GetSuggestionCountsQuery => new SuggestionCountsDto(5, 2, 0),
                GetInterfaceAlertQuery => new InterfaceAlertDto([
                    new InterfaceProblemDto(Guid.NewGuid(), "Dispatch", 1, 0, 0, DateTime.UnixEpoch, DateTime.UnixEpoch, null, 0, 0, [])]),
                GetClientSettingsQuery => new ClientSettingsDto(Guid.NewGuid(), null, "America/Chicago", "TX", "24h", "", "", 0, 0, [],
                    ClientHotkeysDto.Default, true, false, false, [], 0, false, false, [], false, false, [], false, false, false, 17, RecordsReviewOn, IncidentReviewOn: true, NibrsReportsCargoTheft: true, AssignmentEndingNoticeDays: 14),
                _ => throw new NotSupportedException(request.GetType().Name),
            };
            return Task.FromResult((TResponse)answer);
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
