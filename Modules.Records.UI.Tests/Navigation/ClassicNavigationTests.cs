using Microsoft.AspNetCore.Components;
using Modules.Records.UI.Helpers;

namespace Modules.Records.UI.Tests.Navigation;

/// <summary>
/// Classic retirement A1, finding 3: a navigation in code from a classic page to an address the Blazor router has no page
/// for (the React app, a removed page's redirect) shows "not found" in place unless it is loaded from the server, and a
/// full load started before the page's leave prompt is off meets the browser's own "Leave site?" question. The browser
/// half is <c>web/e2e/classic-redirects.spec.ts</c>.
/// </summary>
public sealed class ClassicNavigationTests
{
    [Theory]
    [InlineData("/app/incidents/new", true)]
    [InlineData("/app", true)]
    [InlineData("/app/", true)]
    [InlineData("app/arrests?incident=1", true)]
    [InlineData("https://localhost/APP/citations", true)]
    [InlineData("/", true)]
    [InlineData("/?utm_source=x", true)]
    [InlineData("/incidents", true)]
    [InlineData("/incidents/create", true)]
    [InlineData("/citations?issued=correction", true)]
    [InlineData("/incidents/10000/arrests/create", true)]
    [InlineData("https://example.org/incidents/10000", true)]
    [InlineData("/incidents/10000", true)]
    [InlineData("/incidents/10000?autoModify=true", true)]
    [InlineData("/incidents/10000/arrests/7", false)]
    [InlineData("/arrests/7", false)]
    [InlineData("/application", false)]
    [InlineData("/names/create", true)]
    [InlineData("/locations", true)]
    [InlineData("/locations/create", true)]
    [InlineData("/cases?queue=tasks", true)]
    [InlineData("/names", true)]
    [InlineData("/names/10000", true)]
    [InlineData("/names/10000?autoModify=true", true)]
    // The duplicate queue and the merge page are redirects too since B9; the print page stays a classic page.
    [InlineData("/names/duplicates", true)]
    [InlineData("/names/merge?first=10000&second=10001", true)]
    [InlineData("/names/10000/print", false)]
    [InlineData("/locations/abc", false)]
    [InlineData("/locations/20000", true)]
    [InlineData("/locations/20000?autoModify=true", true)]
    [InlineData("/incidents/10000/case", true)]
    [InlineData("/app/cases/by-incident/10000", true)]
    [InlineData("/citations/10000", true)]
    [InlineData("/incidents/10000/citations/10000?autoModify=true", true)]
    [InlineData("/citations/10000/texas-print?size=4", true)]
    public void An_address_the_Blazor_router_has_no_page_for_is_loaded_from_the_server(string uri, bool fromServer)
    {
        Assert.Equal(fromServer, ClassicNavigation.LoadsFromServer(new RecordingNavigation(), uri));
    }

    [Fact]
    public async Task A_full_load_waits_for_the_next_render_and_a_page_of_the_circuit_does_not()
    {
        var nav = new RecordingNavigation();
        var leave = new LeaveAfterRender();
        var renders = 0;

        leave.Go(nav, "/arrests/10000", () => renders++);
        Assert.Equal([("https://localhost/arrests/10000", false)], nav.Navigations);
        Assert.Equal(0, renders);

        leave.Go(nav, "/app/incidents/new", () => renders++);
        Assert.Single(nav.Navigations);
        Assert.Equal(1, renders);

        await leave.AfterRenderAsync(nav);
        Assert.Equal(("https://localhost/app/incidents/new", true), nav.Navigations[^1]);

        // Once only: a later render starts nothing.
        await leave.AfterRenderAsync(nav);
        Assert.Equal(2, nav.Navigations.Count);
    }

    private sealed class RecordingNavigation : NavigationManager
    {
        public RecordingNavigation() => Initialize("https://localhost/", "https://localhost/incidents/10000");

        public List<(string Uri, bool ForceLoad)> Navigations { get; } = [];

        protected override void NavigateToCore(string uri, NavigationOptions options) =>
            Navigations.Add((ToAbsoluteUri(uri).AbsoluteUri, options.ForceLoad));
    }
}
