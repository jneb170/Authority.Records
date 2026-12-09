using Bunit;
using MediatR;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditStatus;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>
/// The audit alert banner (roadmap 1.4 PR 6c; spec, "Alerting (PR 5)", "Notification"): shown while the reader's logs have
/// open alerts, read once as the circuit starts and at most every five minutes, and never in a page's way.
/// </summary>
public sealed class AuditAlertBannerTests : IDisposable
{
    private readonly BunitContext _context = new();
    private readonly AuditSender _sender = new();
    private readonly MovableTime _time = new(new DateTimeOffset(2026, 12, 9, 7, 0, 0, TimeSpan.Zero));
    private readonly SwitchableAgency _agency = new();

    public AuditAlertBannerTests()
    {
        _context.JSInterop.Mode = JSRuntimeMode.Loose;
        _context.Services.AddSingleton<ISender>(_sender);
        _context.Services.AddSingleton<IActiveAgencyContext>(_agency);
        _context.Services.AddSingleton<TimeProvider>(_time);
        _context.Services.AddScoped<IAdminService, AdminService>();
        _context.Services.AddScoped<AuditStatusState>();
    }

    public void Dispose() => _context.Dispose();

    [Fact]
    public void Shows_the_open_alerts_with_a_link_to_the_logs_page()
    {
        _sender.Answer = _ => AuditStatuses.Status(AuditStatuses.Alert(), AuditStatuses.Alert("The sealer is behind"));

        var banner = _context.Render<AuditAlertBanner>();

        var alert = banner.Find(".audit-alert-banner");
        Assert.Equal("status", alert.GetAttribute("role"));
        Assert.Contains("The audit trail has 2 open alerts.", alert.TextContent);
        Assert.Equal("/admin/logs", banner.Find(".audit-alert-banner a").GetAttribute("href"));
        Assert.IsType<GetAuditStatusQuery>(Assert.Single(_sender.Sent));
    }

    [Fact]
    public void Super_reads_its_own_status_and_is_sent_to_its_logs_page()
    {
        _sender.Answer = _ => AuditStatuses.Status(AuditStatuses.Alert());

        var banner = _context.Render<AuditAlertBanner>(p => p.Add(b => b.IsSuperView, true));

        Assert.Contains("1 open alert.", banner.Find(".audit-alert-banner").TextContent);
        Assert.Equal("/super/logs", banner.Find(".audit-alert-banner a").GetAttribute("href"));
        Assert.IsType<GetSuperAuditStatusQuery>(Assert.Single(_sender.Sent));
    }

    [Fact]
    public void Shows_nothing_without_open_alerts()
    {
        _sender.Answer = _ => AuditStatuses.Status();

        Assert.Empty(_context.Render<AuditAlertBanner>().FindAll(".audit-alert-banner"));
    }

    [Fact]
    public void A_status_that_cannot_be_read_shows_nothing_and_does_not_throw()
    {
        // The audit store down: the status read is refused with a 503 (AuditUnavailableException).
        _sender.Answer = _ => throw new AuditUnavailableException(new InvalidOperationException("audit store down"));

        Assert.Empty(_context.Render<AuditAlertBanner>().FindAll(".audit-alert-banner"));
    }

    [Fact]
    public void Reads_the_status_again_only_after_five_minutes_of_moving_between_pages()
    {
        _sender.Answer = _ => AuditStatuses.Status(AuditStatuses.Alert());
        var banner = _context.Render<AuditAlertBanner>();
        var nav = _context.Services.GetRequiredService<NavigationManager>();

        nav.NavigateTo("/incidents");
        nav.NavigateTo("/arrests");
        _time.Advance(TimeSpan.FromMinutes(4));
        nav.NavigateTo("/names");
        Assert.Single(_sender.SentOf<GetAuditStatusQuery>());

        // Acknowledged meanwhile: the next read after five minutes takes the banner away.
        _sender.Answer = _ => AuditStatuses.Status();
        _time.Advance(TimeSpan.FromMinutes(2));
        nav.NavigateTo("/locations");

        banner.WaitForAssertion(() => Assert.Empty(banner.FindAll(".audit-alert-banner")));
        Assert.Equal(2, _sender.SentOf<GetAuditStatusQuery>().Count());
    }

    [Fact]
    public void A_status_that_cannot_be_read_is_asked_again_only_after_a_minute()
    {
        _sender.Answer = _ => throw new InvalidOperationException("database timeout");
        var banner = _context.Render<AuditAlertBanner>();
        var nav = _context.Services.GetRequiredService<NavigationManager>();

        nav.NavigateTo("/incidents");
        nav.NavigateTo("/arrests");
        Assert.Single(_sender.SentOf<GetAuditStatusQuery>());

        _sender.Answer = _ => AuditStatuses.Status(AuditStatuses.Alert());
        _time.Advance(TimeSpan.FromMinutes(1));
        nav.NavigateTo("/names");

        banner.WaitForAssertion(() => Assert.Contains("1 open alert.", banner.Find(".audit-alert-banner").TextContent));
        Assert.Equal(2, _sender.SentOf<GetAuditStatusQuery>().Count());
    }

    [Fact]
    public void The_alerts_last_read_stay_shown_when_a_later_read_fails()
    {
        _sender.Answer = _ => AuditStatuses.Status(AuditStatuses.Alert());
        var banner = _context.Render<AuditAlertBanner>();
        var nav = _context.Services.GetRequiredService<NavigationManager>();

        // The audit store goes down: the next read is refused.
        _sender.Answer = _ => throw new AuditUnavailableException(new InvalidOperationException("audit store down"));
        _time.Advance(TimeSpan.FromMinutes(6));
        nav.NavigateTo("/incidents");

        banner.WaitForAssertion(() => Assert.Equal(2, _sender.SentOf<GetAuditStatusQuery>().Count()));
        Assert.Contains("1 open alert.", banner.Find(".audit-alert-banner").TextContent);
    }

    [Fact]
    public void A_reader_who_switches_agency_is_never_shown_the_other_agencys_alerts()
    {
        _sender.Answer = _ => AuditStatuses.Status(AuditStatuses.Alert());
        var banner = _context.Render<AuditAlertBanner>();
        Assert.Contains("1 open alert.", banner.Find(".audit-alert-banner").TextContent);

        // Another agency, with none: its status is read at once, not the first agency's held for five minutes.
        _agency.ActiveAgencyId = Guid.NewGuid();
        _sender.Answer = _ => AuditStatuses.Status();
        _context.Services.GetRequiredService<NavigationManager>().NavigateTo("/incidents");

        banner.WaitForAssertion(() => Assert.Empty(banner.FindAll(".audit-alert-banner")));
        Assert.Equal(2, _sender.SentOf<GetAuditStatusQuery>().Count());
        Assert.Null(_context.Services.GetRequiredService<AuditStatusState>().Current(super: true));
    }

    [Fact]
    public void Takes_a_status_the_logs_page_read_without_reading_one_itself()
    {
        _sender.Answer = _ => AuditStatuses.Status(AuditStatuses.Alert());
        var banner = _context.Render<AuditAlertBanner>();

        // The Logs page acknowledged the alert and read the status anew.
        _sender.Answer = _ => AuditStatuses.Status();
        var state = _context.Services.GetRequiredService<AuditStatusState>();
        banner.InvokeAsync(() => state.ReadAsync(super: false, TimeSpan.Zero));

        banner.WaitForAssertion(() => Assert.Empty(banner.FindAll(".audit-alert-banner")));
        Assert.Equal(2, _sender.SentOf<GetAuditStatusQuery>().Count());
    }

    private sealed class SwitchableAgency : IActiveAgencyContext
    {
        public event Action? Changed { add { } remove { } }
        public IReadOnlyList<ActiveAgencyOption> AvailableAgencies { get; } = [];
        public Guid ActiveAgencyId { get; set; } = Guid.NewGuid();
        public string? ActiveAgencyName => "Demo PD";
        public bool HasLoaded => true;
        public bool HasAvailableAgencies => true;
        public bool HasSelectedAgency => true;
        public bool IsSelectionLocked => false;
        public Task EnsureLoadedAsync() => Task.CompletedTask;
        public Task<AgencySelectionResult> SetActiveAgencyAsync(Guid agencyId) => Task.FromResult(AgencySelectionResult.Unchanged);
        public Task<bool> MatchesSessionAsync() => Task.FromResult(true);
        public IDisposable AcquireSelectionLock() => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }

    private sealed class MovableTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
