using Bunit;
using Bunit.TestDoubles;
using MediatR;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Modules.Records.Domain.Common;
using Modules.Records.UI.Components;
using Modules.Records.UI.Services;
using Modules.Records.UI.Shared;
using Modules.Records.UI.Tests.Printing;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>The classic shell mounts the maintenance banner (roadmap 2.9) for a signed-in user, and only then.</summary>
public sealed class MainLayoutMaintenanceBannerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 8, 0, 0, TimeSpan.Zero);
    private readonly BunitContext _context = new();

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
        _context.Services.AddSingleton<TimeProvider>(new FixedTime(Now));
        _context.Services.AddSingleton<ISender>(new NoticeSender());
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
        _context.AddAuthorization().SetAuthorized("officer");

        var layout = RenderLayout();

        layout.WaitForAssertion(() => Assert.Contains("(12/07/2026 1:07 AM PST)", layout.Find(".maintenance-banner").TextContent));
        Assert.Contains("page body", layout.Markup);
    }

    [Fact]
    public void A_visitor_who_is_not_signed_in_sees_no_banner()
    {
        _context.AddAuthorization().SetNotAuthorized();

        Assert.Empty(RenderLayout().FindAll(".maintenance-banner"));
    }

    private sealed class NoticeSender : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
            => request is GetMaintenanceNoticeQuery
                ? Task.FromResult((TResponse)(object)new MaintenanceNoticeDto("Restart for an update.", new DateTime(2026, 12, 7, 9, 7, 0, DateTimeKind.Utc)))
                : throw new NotSupportedException();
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
        public Guid DefaultAgencyId => Guid.Empty;
        public string? ActiveAgencyName => "Demo PD";
        public bool HasLoaded => true;
        public bool HasAvailableAgencies => false;
        public bool HasSelectedAgency => true;
        public bool IsSelectionLocked => false;
        public Task EnsureLoadedAsync() => Task.CompletedTask;
        public Task<bool> SetActiveAgencyAsync(Guid agencyId) => Task.FromResult(false);
        public IDisposable AcquireSelectionLock() => new Noop();
        private sealed class Noop : IDisposable { public void Dispose() { } }
    }
}
