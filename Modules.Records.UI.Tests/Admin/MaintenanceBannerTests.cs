using Bunit;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Printing;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>The maintenance banner on the classic pages (roadmap 2.9): shown while a notice applies, dismissed for the session, and never in the way.</summary>
public sealed class MaintenanceBannerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
    private readonly BunitContext _context = new();

    public MaintenanceBannerTests() => _context.JSInterop.Mode = JSRuntimeMode.Loose;

    public void Dispose() => _context.Dispose();

    private IRenderedComponent<MaintenanceBanner> Render(Func<MaintenanceNoticeDto?> answer, Dictionary<string, string>? settings = null)
    {
        _context.Services.AddSingleton<IActiveAgencyContext>(new MainLayoutMaintenanceBannerTests.FakeAgencyContext());
        _context.Services.AddSingleton<IAgencyClock>(new AgencyClock(
            new FakeAgencyConfigurationService(settings ?? new() { [ConfigurationKeys.TimeZoneId] = "America/Los_Angeles" }),
            NullLogger<AgencyClock>.Instance, new FixedTime(Now)));
        _context.Services.AddSingleton<ISender>(new FakeSender(answer));
        _context.Services.AddSingleton<TimeProvider>(new FixedTime(Now));
        return _context.Render<MaintenanceBanner>();
    }

    [Fact]
    public void Shows_the_message_and_time_until_dismissed()
    {
        var banner = Render(() => new MaintenanceNoticeDto("Restart for an update.", new DateTime(2026, 12, 7, 9, 7, 0, DateTimeKind.Utc)));

        var alert = banner.Find(".maintenance-banner");
        Assert.Equal("status", alert.GetAttribute("role"));
        Assert.Contains("Restart for an update.", alert.TextContent);
        // The agency's zone and clock, as the React banner shows it: 09:07 UTC is 01:07 PST in Los Angeles.
        Assert.Contains("(12/07/2026 01:07 PST)", alert.TextContent);
        Assert.Equal("2026-12-07T09:07:00Z", banner.Find("time").GetAttribute("datetime"));

        banner.Find("button.btn-close").Click();
        Assert.Empty(banner.FindAll(".maintenance-banner"));
        // Remembered in the key and id the React app reads.
        var set = _context.JSInterop.Invocations.Single(i => i.Identifier == "sessionStorage.setItem");
        Assert.Equal(MaintenanceBanner.DismissedKey, set.Arguments[0]);
        Assert.Equal("2026-12-07T09:07:00Z|Restart for an update.", set.Arguments[1]);
    }

    [Fact]
    public void Shows_the_time_on_the_agencys_twelve_hour_clock_when_it_uses_one()
    {
        var banner = Render(
            () => new MaintenanceNoticeDto("Restart for an update.", new DateTime(2026, 12, 7, 21, 7, 0, DateTimeKind.Utc)),
            new() { [ConfigurationKeys.TimeZoneId] = "America/Los_Angeles", [ConfigurationKeys.TimeDisplayFormat] = "12h" });

        Assert.Contains("(12/07/2026 1:07 PM PST)", banner.Find(".maintenance-banner").TextContent);
    }

    [Fact]
    public void Stays_hidden_when_this_notice_was_dismissed_already_and_is_hidden_after_its_time()
    {
        _context.JSInterop.Setup<string?>("sessionStorage.getItem", MaintenanceBanner.DismissedKey).SetResult("2026-12-07T09:07:00Z|Restart for an update.");
        Assert.Empty(Render(() => new MaintenanceNoticeDto("Restart for an update.", new DateTime(2026, 12, 7, 9, 7, 0, DateTimeKind.Utc))).FindAll(".maintenance-banner"));
    }

    [Fact]
    public void Is_hidden_once_its_time_has_passed()
        => Assert.Empty(Render(() => new MaintenanceNoticeDto("Late", new DateTime(2026, 12, 7, 7, 0, 0, DateTimeKind.Utc))).FindAll(".maintenance-banner"));

    [Fact]
    public void Shows_nothing_without_a_notice()
        => Assert.Empty(Render(() => null).FindAll(".maintenance-banner"));

    [Fact]
    public void A_failed_read_shows_nothing_and_does_not_throw()
        => Assert.Empty(Render(() => throw new InvalidOperationException("db down")).FindAll(".maintenance-banner"));

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeSender(Func<MaintenanceNoticeDto?> answer) : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
            => request is GetMaintenanceNoticeQuery ? Task.FromResult((TResponse)(object?)answer()!) : throw new NotSupportedException();

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest
            => throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
}
