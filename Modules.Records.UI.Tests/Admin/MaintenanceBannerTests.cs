using Bunit;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Modules.Records.UI.Components;

namespace Modules.Records.UI.Tests.Admin;

/// <summary>The maintenance banner on the classic pages (roadmap 2.9): shown while a notice applies, dismissed for the session, and never in the way.</summary>
public sealed class MaintenanceBannerTests : IDisposable
{
    private readonly BunitContext _context = new();

    public void Dispose() => _context.Dispose();

    private IRenderedComponent<MaintenanceBanner> Render(Func<MaintenanceNoticeDto?> answer)
    {
        _context.Services.AddSingleton<ISender>(new FakeSender(answer));
        return _context.Render<MaintenanceBanner>();
    }

    [Fact]
    public void Shows_the_message_and_time_until_dismissed()
    {
        var banner = Render(() => new MaintenanceNoticeDto("Restart for an update.", new DateTime(2026, 12, 7, 9, 7, 0, DateTimeKind.Utc)));

        var alert = banner.Find(".maintenance-banner");
        Assert.Equal("status", alert.GetAttribute("role"));
        Assert.Contains("Restart for an update.", alert.TextContent);
        Assert.Contains("2026-12-07 09:07 UTC", alert.TextContent);

        banner.Find("button.btn-close").Click();
        Assert.Empty(banner.FindAll(".maintenance-banner"));
    }

    [Fact]
    public void Shows_nothing_without_a_notice()
        => Assert.Empty(Render(() => null).FindAll(".maintenance-banner"));

    [Fact]
    public void A_failed_read_shows_nothing_and_does_not_throw()
        => Assert.Empty(Render(() => throw new InvalidOperationException("db down")).FindAll(".maintenance-banner"));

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
