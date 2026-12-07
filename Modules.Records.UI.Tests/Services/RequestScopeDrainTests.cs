using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.UI.Middleware;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Api;

namespace Modules.Records.UI.Tests.Services;

/// <summary>
/// The start-up race the PostgreSQL smoke and the crawl hit (roadmap 1.6D): a prerendered page that returned before
/// its components had finished (the not-found page re-executed for a 404) left the layout's
/// maintenance notice reading the agency's settings when ASP.NET Core disposed the request's scope, or the scope the
/// status page is re-executed in. The records context was disposed under the running reader ("Cannot access a disposed
/// context instance" in a split query), the connection went back to the pool mid-read, and the next requests to take it
/// failed ("another read operation is pending", an index out of range inside Npgsql). Here a stand-in for that component
/// starts a request it does not wait for, and the scope it runs in must outlive it.
/// </summary>
public sealed class RequestScopeDrainTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private WebApplication _app = default!;
    private HttpClient _client = default!;
    private readonly Abandoned _abandoned = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddScoped<CircuitRequests>();
        builder.Services.AddScoped<ScopeProbe>();
        builder.Services.AddSingleton(_abandoned);

        // The order of Program.cs: the exception handler, the status pages (each re-execution in a scope of its own),
        // then the drain.
        _app = builder.Build();
        _app.UseExceptionHandler("/Error");
        _app.UseStatusCodePagesWithReExecute("/Error/{0}", createScopeForStatusCodePages: true);
        _app.UseMiddleware<RequestScopeDrainMiddleware>();

        _app.MapGet("/page", (CircuitRequests requests, ScopeProbe probe, Abandoned abandoned) =>
        {
            abandoned.Start(requests, probe);
            return Results.Text("rendered");
        });
        // A page that answers 404 with no body, so the status page is re-executed in a scope of its own.
        _app.MapGet("/record", (CircuitRequests requests, ScopeProbe probe, Abandoned abandoned) =>
        {
            abandoned.Start(requests, probe);
            return Results.NotFound();
        });
        _app.MapGet("/Error/404", (CircuitRequests requests, ScopeProbe probe, Abandoned abandoned) =>
        {
            abandoned.Start(requests, probe);
            return Results.Text("not found");
        });
        _app.MapGet("/boom", (CircuitRequests requests, ScopeProbe probe, Abandoned abandoned) =>
        {
            abandoned.Start(requests, probe);
            throw new InvalidOperationException("kaboom");
        });
        // The exception handler re-executes in the failed request's own scope: a request it sends there must still run.
        _app.MapGet("/Error", async (CircuitRequests requests) =>
            Results.Text(await requests.RunAsync(() => Task.FromResult("error page"))));

        await _app.StartAsync();
        _client = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _abandoned.ReleaseAll();
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task A_request_a_page_left_running_finishes_before_the_request_scope_is_disposed()
    {
        var response = _client.GetAsync("/page");
        var run = await _abandoned.EnteredAsync(0);

        await Task.Delay(200);
        Assert.False(run.Probe.Disposed, "The request's scope was disposed while a request in it was still running.");
        Assert.False(response.IsCompleted, "The request ended without waiting for the request running in its scope.");

        run.Release();
        Assert.False(await run.Result.WaitAsync(Wait), "The running request found its scope disposed under it.");
        Assert.Equal(HttpStatusCode.OK, (await response.WaitAsync(Wait)).StatusCode);
        Assert.True(run.Probe.Disposed);
    }

    [Fact]
    public async Task A_request_the_re_executed_status_page_left_running_finishes_before_its_scope_is_disposed()
    {
        var response = _client.GetAsync("/record");
        var record = await _abandoned.EnteredAsync(0);
        record.Release(); // the page's own, in the request's scope
        var statusPage = await _abandoned.EnteredAsync(1);
        Assert.NotSame(record.Probe, statusPage.Probe); // a scope of its own

        await Task.Delay(200);
        Assert.False(statusPage.Probe.Disposed, "The status page's scope was disposed while a request in it was still running.");

        statusPage.Release();
        Assert.False(await statusPage.Result.WaitAsync(Wait));
        Assert.False(await record.Result.WaitAsync(Wait));
        var answered = await response.WaitAsync(Wait);
        Assert.Equal(HttpStatusCode.NotFound, answered.StatusCode);
        Assert.Equal("not found", await answered.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_request_sent_after_the_page_has_ended_is_refused_as_cancelled()
    {
        var response = _client.GetAsync("/page");
        var run = await _abandoned.EnteredAsync(0);
        run.Release();
        await response.WaitAsync(Wait);

        var late = run.Requests.RunAsync(() => Task.FromResult(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => late);
        Assert.True(late.IsCanceled, "Blazor ignores a component task that is cancelled, and logs one that faults.");
    }

    [Fact]
    public async Task After_an_exception_the_scope_is_waited_on_and_the_error_page_still_runs_in_it()
    {
        var response = _client.GetAsync("/boom");
        var run = await _abandoned.EnteredAsync(0);

        await Task.Delay(200);
        Assert.False(response.IsCompleted, "The failed request went on to its error page without waiting for its scope's request.");

        run.Release();
        Assert.False(await run.Result.WaitAsync(Wait));
        var answered = await response.WaitAsync(Wait);
        Assert.Equal(HttpStatusCode.InternalServerError, answered.StatusCode);
        Assert.Equal("error page", await answered.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_host_drains_a_request_scope_through_its_own_pipeline()
    {
        await using var host = new DrainHost();
        using var client = host.CreateClient();

        var response = client.GetAsync("/drain-test/page");
        var run = await host.Abandoned.EnteredAsync(0);

        await Task.Delay(200);
        Assert.False(run.Probe.Disposed, "Program.cs no longer waits for a request's scope before disposing it.");

        run.Release();
        Assert.False(await run.Result.WaitAsync(Wait));
        Assert.Equal(HttpStatusCode.OK, (await response.WaitAsync(Wait)).StatusCode);
    }

    /// <summary>Scoped; records that its scope was disposed.</summary>
    public sealed class ScopeProbe : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// The requests the stand-in components started and did not wait for, in the order they started. Each holds until
    /// released, then answers whether its scope had been disposed meanwhile.
    /// </summary>
    public sealed class Abandoned
    {
        private readonly List<Run> _runs = [];
        private readonly SemaphoreSlim _started = new(0);

        public void Start(CircuitRequests requests, ScopeProbe probe)
        {
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var result = requests.RunAsync(async () =>
            {
                await release.Task;
                return probe.Disposed;
            });
            lock (_runs)
                _runs.Add(new Run(requests, probe, release, result));
            _started.Release();
        }

        public async Task<Run> EnteredAsync(int index)
        {
            while (true)
            {
                lock (_runs)
                {
                    if (_runs.Count > index)
                        return _runs[index];
                }
                Assert.True(await _started.WaitAsync(Wait), $"No request {index} was started.");
            }
        }

        public void ReleaseAll()
        {
            lock (_runs)
                _runs.ForEach(r => r.Release());
        }
    }

    public sealed record Run(CircuitRequests Requests, ScopeProbe Probe, TaskCompletionSource Gate, Task<bool> Result)
    {
        public void Release() => Gate.TrySetResult();
    }

    /// <summary>
    /// The real host, with a stand-in page appended after its endpoints (an address nothing else answers), so the request
    /// passes through every middleware Program.cs registers.
    /// </summary>
    private sealed class DrainHost : ApiTestHost
    {
        public Abandoned Abandoned { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped<ScopeProbe>();
                services.AddSingleton<IStartupFilter>(new AppendPage(Abandoned));
            });
        }

        public override async ValueTask DisposeAsync()
        {
            Abandoned.ReleaseAll();
            await base.DisposeAsync();
        }

        private sealed class AppendPage(Abandoned abandoned) : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
            {
                next(app);
                app.Run(async context =>
                {
                    if (context.Request.Path != "/drain-test/page")
                    {
                        context.Response.StatusCode = StatusCodes.Status404NotFound;
                        return;
                    }
                    abandoned.Start(
                        context.RequestServices.GetRequiredService<CircuitRequests>(),
                        context.RequestServices.GetRequiredService<ScopeProbe>());
                    await context.Response.WriteAsync("rendered");
                });
            };
        }
    }
}
