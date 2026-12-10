using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Modules.Records.UI.Endpoints;

/// <summary>
/// The host's clock moved forward by a test (roadmap 1.5 PR 3a): the time the session store, the idle lock, the absolute
/// limit, the sweeper and the cookies read, so an end-to-end test can lock a session without waiting half an hour. Real time
/// plus an offset that only grows or returns to zero. Timers still run on real time.
/// </summary>
public sealed class TestClock : TimeProvider
{
    private long _offsetTicks;

    public TimeSpan Offset => TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));

    public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;

    public void Advance(TimeSpan by)
    {
        if (by < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(by), "The test clock only moves forward.");
        Interlocked.Add(ref _offsetTicks, by.Ticks);
    }

    public void Reset() => Interlocked.Exchange(ref _offsetTicks, 0);
}

/// <summary>
/// The test clock's routes, in a Development host only (roadmap 1.5 PR 3a): <c>GET /test/clock</c> reads it,
/// <c>POST /test/clock/advance?minutes=N</c> moves it forward and <c>POST /test/clock/reset</c> puts it back to real time.
/// Outside Development neither the clock nor the routes exist, so every host that serves people (Production, the demo, CI's
/// crawl) answers them 404. <c>scripts/run-local-demo.sh --test-clock</c> starts such a host.
/// </summary>
/// <remarks>
/// Anonymous and outside the API (no antiforgery, not in the OpenAPI document), so a test drives it from a context of its
/// own; a locked session's cookie would be refused here as on any other path (<c>SessionStateMiddleware</c>).
/// </remarks>
public static class TestClockEndpoints
{
    public const string Path = "/test/clock";

    /// <summary>The longest single step: a day and a half, past any session's 12 hours.</summary>
    private const int MaxMinutes = 36 * 60;

    /// <summary>Puts the test clock in place of the host's <see cref="TimeProvider"/>, in Development only.</summary>
    public static IServiceCollection AddTestClock(this IServiceCollection services, IHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return services;

        services.AddSingleton<TestClock>();
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(sp => sp.GetRequiredService<TestClock>()));
        return services;
    }

    public static IEndpointRouteBuilder MapTestClock(this IEndpointRouteBuilder endpoints, IHostEnvironment environment)
    {
        if (!environment.IsDevelopment())
            return endpoints;

        var clock = endpoints.MapGroup(Path).AllowAnonymous().ExcludeFromDescription();
        clock.MapGet("/", (TestClock time) => Results.Ok(Describe(time)));
        clock.MapPost("/advance", (int minutes, TestClock time) =>
        {
            if (minutes is < 1 or > MaxMinutes)
                return Results.BadRequest($"minutes must be from 1 to {MaxMinutes}.");
            time.Advance(TimeSpan.FromMinutes(minutes));
            return Results.Ok(Describe(time));
        });
        clock.MapPost("/reset", (TestClock time) =>
        {
            time.Reset();
            return Results.Ok(Describe(time));
        });
        return endpoints;
    }

    private static object Describe(TestClock time) => new { nowUtc = time.GetUtcNow().UtcDateTime, offsetMinutes = time.Offset.TotalMinutes };
}
