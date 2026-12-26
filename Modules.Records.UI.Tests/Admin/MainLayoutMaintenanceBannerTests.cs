using Bunit;
using Bunit.TestDoubles;
using MediatR;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Modules.Records.Application.InstallationNotices;
using Modules.Records.Application.InstallationNotices.Queries;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using Modules.Records.UI.Shared;
using Modules.Records.UI.Tests.Authorization;
using Modules.Records.UI.Tests.Printing;
using Shared.Infrastructure.Identity;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The classic shell mounts the maintenance banner (roadmap 2.9) for a signed-in user, and only then; and the audit alert
/// banner (roadmap 1.4 PR 6c) for those who may read the Logs page, and only then.
/// </summary>
public sealed class MainLayoutMaintenanceBannerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
    private readonly BunitContext _context = new();
    private readonly NoticeSender _sender = new();

    public MainLayoutMaintenanceBannerTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.ComponentFactories.AddStub<NavMenu>();
        _context.ComponentFactories.AddStub<ApplicationActivityHandler>();
        _context.ComponentFactories.AddStub<KeyboardShortcutHandler>();
        _context.Services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        _context.Services.AddSingleton<IActiveAgencyContext>(new FakeAgencyContext());
        _context.Services.AddSingleton<IAgencyStateService>(new FakeStateService());
        _context.Services.AddSingleton<ICurrentUserContext>(new FakeUser());
        _context.Services.AddSingleton<IAgencyRolePermissions>(new TestAuthorization.DefaultRolesOnly());
        _context.Services.AddSingleton<TimeProvider>(new FixedTime(Now));
        _context.Services.AddSingleton<ISender>(_sender);
        _context.Services.AddScoped<IAdminService, AdminService>();
        _context.Services.AddScoped<AuditStatusState>();
        _context.Services.AddSingleton<IAgencyClock>(new AgencyClock(
            new FakeAgencyConfigurationService(new() { [ConfigurationKeys.TimeZoneId] = "America/Los_Angeles", [ConfigurationKeys.TimeDisplayFormat] = "12h" }),
            NullLogger<AgencyClock>.Instance, new FixedTime(Now)));
    }

    public void Dispose() => _context.Dispose();

    private IRenderedComponent<MainLayout> RenderLayout() =>
        _context.Render<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<p>page body</p>"))));

    [Fact]
    public void A_signed_in_user_sees_the_banner_beside_the_page()
    {
        _context.AddAuthorization().SetAuthorized("officer").SetPolicies(Permissions.ConfigRead);

        var layout = RenderLayout();

        // The one for every agency (roadmap 1.6, D32), and the agency's own beside it.
        layout.WaitForAssertion(() => Assert.Collection(layout.FindAll(".maintenance-banner"),
            every => Assert.Contains("System maintenance.", every.TextContent),
            own => Assert.Contains("(12/07/2026 1:07 AM PST)", own.TextContent)));
        Assert.Contains("page body", layout.Markup);
        Assert.Equal([nameof(GetInstallationNoticeQuery), nameof(GetMaintenanceNoticeQuery)], _sender.NoticeReads.Order());
    }

    [Fact]
    public void Super_sees_the_notice_for_every_agency_and_no_agencys_is_asked_for()
    {
        _context.AddAuthorization().SetAuthorized("super").SetRoles(RoleNames.Super).SetPolicies(Permissions.SuperJurisdictions);
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("/super/jurisdictions");

        var layout = RenderLayout();

        layout.WaitForAssertion(() => Assert.Contains("System maintenance.", Assert.Single(layout.FindAll(".maintenance-banner")).TextContent));
        Assert.All(_sender.NoticeReads, r => Assert.Equal(nameof(GetInstallationNoticeForSuperQuery), r));
    }

    /// <summary>An account whose agency is gone, or a role whose agency took config.read from it: each refusal would be logged, on every page.</summary>
    [Fact]
    public void Nobody_is_asked_for_notices_the_server_would_refuse_them()
    {
        _context.AddAuthorization().SetAuthorized("officer").SetPolicies(Permissions.AuditRead);

        var layout = RenderLayout();

        layout.WaitForAssertion(() => Assert.NotEmpty(layout.FindAll(".audit-alert-banner")));
        Assert.Contains("page body", layout.Markup);
        Assert.Empty(layout.FindAll(".maintenance-banner"));
        Assert.Empty(_sender.NoticeReads);
    }

    [Fact]
    public void A_visitor_who_is_not_signed_in_sees_no_banner()
    {
        _context.AddAuthorization().SetNotAuthorized();

        Assert.Empty(RenderLayout().FindAll(".maintenance-banner"));
    }

    /// <summary>Roadmap 1.5 PR 7a (D18): on these pages as in the React app, for whoever could have it put right, and nobody else.</summary>
    [Theory]
    [InlineData(Permissions.AdminUsers, true)]
    [InlineData(Permissions.ConfigRead, false)]
    public void An_administrator_sees_that_the_sign_in_settings_are_below_the_policy(string policy, bool told)
    {
        _context.Services.Configure<SignInSecurityOptions>(o => o.RequireMfa = false);
        _context.AddAuthorization().SetAuthorized("somebody").SetPolicies(policy);

        var layout = RenderLayout();

        layout.WaitForAssertion(() => Assert.Contains("page body", layout.Markup));
        Assert.Equal(told, layout.FindAll(".sign-in-settings-banner").Count == 1);
    }

    [Fact]
    public void An_audit_reader_sees_the_audit_alert_banner_beside_the_page()
    {
        _context.AddAuthorization().SetAuthorized("auditor").SetPolicies(Permissions.AuditRead);

        var layout = RenderLayout();

        layout.WaitForAssertion(() => Assert.Contains("1 open alert.", layout.Find(".audit-alert-banner").TextContent));
        Assert.Equal("/admin/logs", layout.Find(".audit-alert-banner a").GetAttribute("href"));
        Assert.Contains("page body", layout.Markup);
    }

    [Fact]
    public void Super_sees_its_own_audit_alert_banner_on_its_pages()
    {
        _context.AddAuthorization().SetAuthorized("super").SetRoles(RoleNames.Super).SetPolicies(Permissions.SuperAuditRead);
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("/super/logs");

        var layout = RenderLayout();

        layout.WaitForAssertion(() => Assert.Contains("1 open alert.", layout.Find(".audit-alert-banner").TextContent));
        Assert.Equal("/super/logs", layout.Find(".audit-alert-banner a").GetAttribute("href"));
        Assert.Equal(1, _sender.SuperStatusReads);
        Assert.Equal(0, _sender.StatusReads);
    }

    [Fact]
    public void A_user_without_audit_read_sees_no_audit_alert_banner_and_no_status_is_read()
    {
        _context.AddAuthorization().SetAuthorized("officer").SetPolicies(Permissions.ConfigRead);

        var layout = RenderLayout();

        layout.WaitForAssertion(() => Assert.NotEmpty(layout.FindAll(".maintenance-banner")));
        Assert.Empty(layout.FindAll(".audit-alert-banner"));
        Assert.Equal(0, _sender.StatusReads);
    }

    private sealed class NoticeSender : ISender
    {
        public int StatusReads { get; private set; }
        public int SuperStatusReads { get; private set; }
        public List<string> NoticeReads { get; } = [];

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is GetSuperAuditStatusQuery)
            {
                SuperStatusReads++;
                return Task.FromResult((TResponse)(object)AuditStatuses.Status(AuditStatuses.Alert()));
            }
            if (request is GetAuditStatusQuery)
            {
                StatusReads++;
                return Task.FromResult((TResponse)(object)AuditStatuses.Status(AuditStatuses.Alert()));
            }
            NoticeReads.Add(request.GetType().Name);
            var at = new DateTime(2026, 12, 7, 9, 7, 0, DateTimeKind.Utc);
            object notice = request switch
            {
                GetMaintenanceNoticeQuery or GetInstallationNoticeQuery => new MaintenanceNoticeDto("Restart for an update.", at),
                GetInstallationNoticeForSuperQuery => new InstallationNoticeDto("Restart for an update.", at, at.AddDays(-2), "Sam Super", Guid.NewGuid()),
                _ => throw new NotSupportedException(),
            };
            return Task.FromResult((TResponse)notice);
        }
        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeUser : ICurrentUserContext
    {
        public bool IsInRole(string roleName) => false;
        public bool IsDemoUser => false;
    }

    private sealed class FakeStateService : IAgencyStateService
    {
        public AgencyStateSettings Current => AgencyStateSettings.Unknown;
        public Task<AgencyStateSettings> GetAsync() => Task.FromResult(AgencyStateSettings.Unknown);
        public void Reset() { }
    }

    internal sealed class FakeAgencyContext : IActiveAgencyContext
    {
        public event Action? Changed { add { } remove { } }
        public IReadOnlyList<ActiveAgencyOption> AvailableAgencies { get; } = [];
        public Guid ActiveAgencyId => Guid.Empty;
        public string? ActiveAgencyName => "Demo PD";
        public bool HasLoaded => true;
        public bool HasAvailableAgencies => false;
        public bool HasSelectedAgency => true;
        public bool IsSelectionLocked => false;
        public Task EnsureLoadedAsync() => Task.CompletedTask;
        public Task<AgencySelectionResult> SetActiveAgencyAsync(Guid agencyId) => Task.FromResult(AgencySelectionResult.Unchanged);
        public Task<bool> MatchesSessionAsync() => Task.FromResult(true);
        public IDisposable AcquireSelectionLock() => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }
}
