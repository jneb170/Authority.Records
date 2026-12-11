using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Web.HtmlRendering;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Domain.Abstractions;
using Modules.Records.UI.Authorization;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using Modules.Records.UI.Services.Audit;

namespace Modules.Records.UI.Tests.Authorization;

/// <summary>
/// Roadmap 1.3, access review: the refused page's answer depends on the active agency (its modules and its roles), so
/// switching agency on the same page explains it again. It used to be cached per page type: a page of a module agency
/// A switched off kept saying so after the user switched to agency B, where the module is on and their role is what
/// refuses them.
/// </summary>
public sealed class PageNotAuthorizedTests
{
    private static readonly Guid AgencyA = Guid.NewGuid();
    private static readonly Guid AgencyB = Guid.NewGuid();

    /// <summary>
    /// A page that needs citation.write, as the classic citation create page did until classic retirement A1 removed it
    /// (no page that stays asks for a write permission of a module an agency can switch off). A switches citations off;
    /// in B the role reads citations but may not write them.
    /// </summary>
    private static readonly Type RefusedPage = typeof(CitationWritePage);

    [Microsoft.AspNetCore.Authorization.Authorize(Policy = Permissions.CitationWrite)]
    private sealed class CitationWritePage : ComponentBase;

    private const string SwitchedOff = "data-module-switched-off=\"citations\"";
    private const string RoleMessage = "data-page-refused=\"role\"";

    [Fact]
    public async Task Switching_agency_explains_the_refusal_again_in_the_new_agency()
    {
        await using var fixture = await Fixture.StartAsync(AgencyA);
        Assert.Contains(SwitchedOff, await fixture.HtmlAsync());

        await fixture.SwitchAgencyAsync(AgencyB, announce: true);

        var html = await fixture.HtmlAsync();
        Assert.Contains(RoleMessage, html);
        Assert.DoesNotContain(SwitchedOff, html);
    }

    [Fact]
    public async Task A_refusal_by_the_router_is_one_denied_row_however_often_it_is_explained_again()
    {
        // Roadmap 1.4 PR 4c (CJIS AU-2): the router refuses an in-app navigation before any request runs. One row per
        // page refused: explaining it again after an agency switch, or rendering it again, is not another attempt.
        await using var fixture = await Fixture.StartAsync(AgencyB);
        await fixture.HtmlAsync();
        await fixture.SwitchAgencyAsync(AgencyA, announce: true);
        await fixture.RenderAgainAsync();
        await fixture.HtmlAsync();

        var row = Assert.Single(fixture.Rows);
        Assert.Equal((nameof(AuditKind.View), AuditOutcomes.Denied), (row.Category, row.Outcome));
        Assert.Equal((PageRefusalAuditRecorder.EventType, nameof(CitationWritePage)), (row.EventType, row.RequestName));
        Assert.Equal(AgencyB, row.AgencyId);
        Assert.Equal(("203.0.113.9", "session-9"), (row.ClientAddress, row.SessionId));
        Assert.Contains("\"Refusal\":\"Role\"", row.Payload);
        Assert.Contains(Permissions.CitationWrite, row.Payload);
    }

    [Fact]
    public async Task A_refusal_whose_explanation_fails_is_still_recorded()
    {
        // The page was refused whatever the reason turns out to be; a failure to say why must not lose the attempt.
        var rows = new Rows();

        await Assert.ThrowsAnyAsync<Exception>(() => Fixture.StartAsync(AgencyB, new FailingModules(), rows));

        var row = Assert.Single(rows.Entries);
        Assert.Equal(AuditOutcomes.Denied, row.Outcome);
        Assert.Contains("\"Refusal\":null", row.Payload);
    }

    [Fact]
    public async Task Trying_the_same_refused_page_again_is_another_denied_row()
    {
        // Each navigation is an attempt (CJIS AU-2), the same page clicked again included: the router answers each with
        // a new RouteData, and renders again with the same one.
        await using var fixture = await Fixture.StartAsync(AgencyB);
        await fixture.HtmlAsync();
        await fixture.NavigateAgainAsync();
        await fixture.HtmlAsync();

        Assert.Equal(2, fixture.Rows.Count);
    }

    [Fact]
    public async Task The_page_rendered_again_after_an_agency_switch_is_explained_for_the_new_agency()
    {
        // The layout refreshes the page after a switch, so the router renders this again with the same page type.
        await using var fixture = await Fixture.StartAsync(AgencyB);
        Assert.Contains(RoleMessage, await fixture.HtmlAsync());

        await fixture.SwitchAgencyAsync(AgencyA, announce: false);
        await fixture.RenderAgainAsync();

        Assert.Contains(SwitchedOff, await fixture.HtmlAsync());
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly HtmlRenderer _renderer;
        private readonly HtmlRootComponent _root;
        private readonly Host _host;
        private readonly FakeActiveAgency _agency;

        private Fixture(ServiceProvider provider, HtmlRenderer renderer, HtmlRootComponent root, Host host, FakeActiveAgency agency)
        {
            _provider = provider;
            _renderer = renderer;
            _root = root;
            _host = host;
            _agency = agency;
        }

        public static async Task<Fixture> StartAsync(Guid agencyId, IAgencyModules? modules = null, Rows? rows = null)
        {
            var agency = new FakeActiveAgency(agencyId);
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton(agency);
            services.AddSingleton<IActiveAgencyContext>(agency);
            services.AddSingleton<ITenantProvider>(new AgencyTenant(agency));
            services.AddSingleton<IAgencyModules>(modules ?? new CitationsOffInAgencyA());
            services.AddSingleton<ICurrentUserContext>(new ReaderOfCitations(agency));
            services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor());
            services.AddScoped(sp => new PageRefusalExplainer(
                sp.GetRequiredService<ICurrentUserContext>(), sp.GetRequiredService<IAgencyModules>(),
                sp.GetRequiredService<ITenantProvider>(), sp.GetRequiredService<IActiveAgencyContext>()));
            rows ??= new Rows();
            services.AddSingleton(rows);
            services.AddSingleton<IAuditWriter>(rows);
            services.AddSingleton<IAuditOrigin>(new CircuitOrigin());
            services.AddSingleton<IAuditIdentifierTokenizer, NoAuditIdentifierTokenizer>();
            services.AddSingleton(new AuditReadCoalescer());
            services.AddScoped<PageRefusalAuditRecorder>();
            var provider = services.BuildServiceProvider();
            var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());

            Host? host = null;
            var root = await renderer.Dispatcher.InvokeAsync(() => renderer.RenderComponentAsync<Host>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(Host.Created)] = (Action<Host>)(h => host = h) })));
            await root.QuiescenceTask;
            return new Fixture(provider, renderer, root, host!, agency);
        }

        public IReadOnlyList<AuditAccessEntry> Rows => _provider.GetRequiredService<Rows>().Entries;

        public async Task SwitchAgencyAsync(Guid agencyId, bool announce)
        {
            await _renderer.Dispatcher.InvokeAsync(() => _agency.Switch(agencyId, announce));
            await _root.QuiescenceTask;
        }

        public async Task RenderAgainAsync()
        {
            await _renderer.Dispatcher.InvokeAsync(_host.RenderAgain);
            await _root.QuiescenceTask;
        }

        public async Task NavigateAgainAsync()
        {
            await _renderer.Dispatcher.InvokeAsync(_host.NavigateAgain);
            await _root.QuiescenceTask;
        }

        /// <summary>The page once every pending render and explanation has finished.</summary>
        public async Task<string> HtmlAsync()
        {
            for (var i = 0; i < 50; i++)
            {
                var html = await _renderer.Dispatcher.InvokeAsync(() => _root.ToHtmlString());
                if (!html.Contains("loading-state", StringComparison.Ordinal))
                    return html;
                await Task.Delay(10);
            }

            return await _renderer.Dispatcher.InvokeAsync(() => _root.ToHtmlString());
        }

        public async ValueTask DisposeAsync()
        {
            await _renderer.DisposeAsync();
            await _provider.DisposeAsync();
        }
    }

    /// <summary>Renders the refusal as Routes.razor does, and renders it again on request, as a router refresh does.</summary>
    private sealed class Host : ComponentBase
    {
        [Parameter] public Action<Host>? Created { get; set; }

        protected override void OnInitialized() => Created?.Invoke(this);

        // The router's answer for the current navigation: a new one for each, the same one when it only renders again.
        private RouteData _navigation = new(RefusedPage, new Dictionary<string, object?>());

        public void RenderAgain() => StateHasChanged();

        public void NavigateAgain()
        {
            _navigation = new RouteData(RefusedPage, new Dictionary<string, object?>());
            StateHasChanged();
        }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            builder.OpenComponent<PageNotAuthorized>(0);
            builder.AddAttribute(1, nameof(PageNotAuthorized.PageType), RefusedPage);
            builder.AddAttribute(2, nameof(PageNotAuthorized.RouteData), _navigation);
            builder.CloseComponent();
        }
    }

    private sealed class FailingModules : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => throw new TimeoutException("The agency's modules could not be read.");
        public bool IsEnabled(Guid agencyId, string moduleKey) => throw new TimeoutException("The agency's modules could not be read.");
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }

    private sealed class Rows : IAuditWriter
    {
        private readonly List<AuditAccessEntry> _entries = [];

        public IReadOnlyList<AuditAccessEntry> Entries { get { lock (_entries) return [.. _entries]; } }

        public Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            lock (_entries)
                _entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class CircuitOrigin : IAuditOrigin
    {
        public string Source => AuditSources.Web;
        public string? ClientAddress => "203.0.113.9";
        public string? SessionId => "session-9";
    }

    private sealed class FakeActiveAgency(Guid agencyId) : IActiveAgencyContext
    {
        public event Action? Changed;

        public Guid ActiveAgencyId { get; private set; } = agencyId;

        public void Switch(Guid agencyId, bool announce)
        {
            ActiveAgencyId = agencyId;
            if (announce)
                Changed?.Invoke();
        }

        public IReadOnlyList<ActiveAgencyOption> AvailableAgencies =>
            [new(AgencyA, "Agency A", "A"), new(AgencyB, "Agency B", "B")];
        public string? ActiveAgencyName => null;
        public bool HasLoaded => true;
        public bool HasAvailableAgencies => true;
        public bool HasSelectedAgency => true;
        public bool IsSelectionLocked => false;
        public Task EnsureLoadedAsync() => Task.CompletedTask;
        public Task<AgencySelectionResult> SetActiveAgencyAsync(Guid agencyId) => Task.FromResult(AgencySelectionResult.Unchanged);
        public Task<bool> MatchesSessionAsync() => Task.FromResult(true);
        public IDisposable AcquireSelectionLock() => throw new NotSupportedException();
    }

    private sealed class AgencyTenant(FakeActiveAgency agency) : ITenantProvider
    {
        public Guid GetJurisdictionId() => Guid.Empty;
        public Guid GetAgencyId() => agency.ActiveAgencyId;
        public Guid GetUserId() => Guid.Empty;
        public void SetJurisdictionId(Guid jurisdictionId) { }
    }

    /// <summary>Agency A switched citations off; agency B uses every module.</summary>
    private sealed class CitationsOffInAgencyA : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => !(agencyId == AgencyA && moduleKey == ModuleCatalog.Citations);
        public bool IsEnabled(Guid agencyId, string moduleKey) => IsSwitchedOn(agencyId, moduleKey);
        public bool Allows(Guid agencyId, string permission) =>
            ModuleCatalog.ForPermission(permission) is not { } module || IsEnabled(agencyId, module.Key);
        public bool Allows(Guid agencyId, Guid userId, string permission) => Allows(agencyId, permission);
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }

    /// <summary>A role that reads citations but may not write them, in whichever agency is active, as its modules allow.</summary>
    private sealed class ReaderOfCitations(FakeActiveAgency agency) : ICurrentUserContext
    {
        private static readonly IAgencyModules Modules = new CitationsOffInAgencyA();

        public bool IsInRole(string roleName) => false;
        public bool HasPermission(string permission) =>
            permission != Permissions.CitationWrite && Modules.Allows(agency.ActiveAgencyId, permission);
        public bool IsDemoUser => false;
    }
}
