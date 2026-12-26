using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using MediatR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Configurations.Queries.GetMaintenanceNotice;
using Modules.Records.UI.Middleware;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;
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
    /// <summary>
    /// A guard against hanging, not a limit the tests hold the host to: everything waited for with it happens in a
    /// working host, however slowly. It was ten seconds, which the first request through the real host (the pipeline
    /// built, the first render compiled) outran when the run shared its processors with the other test assemblies, and
    /// the tests failed with nothing wrong ("No request 0 was started"). What they prove is an order of events, so the
    /// order is waited for and only a host that never gets there fails, after this long.
    /// </summary>
    private static readonly TimeSpan Wait = TimeSpan.FromMinutes(2);

    /// <summary>How long a pipeline that has returned is given to go on and dispose its scope, if it is going to.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(200);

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
        _app.UseExceptionHandler(new ExceptionHandlerOptions { ExceptionHandlingPath = "/Error", CreateScopeForErrors = true });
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
        // The exception handler re-executes in a scope of its own: a request the error page sends there runs.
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

        await PipelineReturnedAsync(run, response);
        Assert.False(run.Probe.Disposed, "The request's scope was disposed while a request in it was still running.");
        Assert.False(response.IsCompleted, "The request ended without waiting for the request running in its scope.");

        run.Release();
        Assert.False(await run.Result.WaitAsync(Wait), "The running request found its scope disposed under it.");
        Assert.Equal(HttpStatusCode.OK, (await response.WaitAsync(Wait)).StatusCode);
        // Waited for, not read: the host hands the response to the client before it disposes the request's scope.
        await run.Probe.Disposal.WaitAsync(Wait);
    }

    [Fact]
    public async Task A_request_the_re_executed_status_page_left_running_finishes_before_its_scope_is_disposed()
    {
        var response = _client.GetAsync("/record");
        var record = await _abandoned.EnteredAsync(0);
        record.Release(); // the page's own, in the request's scope
        var statusPage = await _abandoned.EnteredAsync(1);
        Assert.NotSame(record.Probe, statusPage.Probe); // a scope of its own

        await PipelineReturnedAsync(statusPage, response);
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
    public async Task After_an_exception_the_scope_is_drained_and_closed_and_the_error_page_runs_in_a_scope_of_its_own()
    {
        var response = _client.GetAsync("/boom");
        var run = await _abandoned.EnteredAsync(0);

        await PipelineReturnedAsync(run, response);
        Assert.False(run.Probe.Disposed, "The failed request's scope was disposed while a request in it was still running.");
        Assert.False(response.IsCompleted, "The failed request went on to its error page without waiting for its scope's request.");

        run.Release();
        Assert.False(await run.Result.WaitAsync(Wait));
        var answered = await response.WaitAsync(Wait);
        Assert.Equal(HttpStatusCode.InternalServerError, answered.StatusCode);
        Assert.Equal("error page", await answered.Content.ReadAsStringAsync());
        // Closed, not only waited on: a request sent between the wait and the disposal would have read under it.
        Assert.True(run.Requests.Closed);
    }

    [Fact]
    public async Task The_host_drains_a_request_scope_through_its_own_pipeline()
    {
        await using var host = new DrainHost();
        using var client = host.CreateClient();

        var response = client.GetAsync("/drain-test/page");
        var run = await host.Abandoned.EnteredAsync(0);

        await PipelineReturnedAsync(run, response);
        Assert.False(run.Probe.Disposed, "Program.cs no longer waits for a request's scope before disposing it.");

        run.Release();
        Assert.False(await run.Result.WaitAsync(Wait));
        Assert.Equal(HttpStatusCode.OK, (await response.WaitAsync(Wait)).StatusCode);
    }

    [Fact]
    public async Task The_real_not_found_page_s_scope_outlives_the_maintenance_notice_it_is_still_reading()
    {
        // What the crawl hit: an unknown address, the not-found page re-executed in a scope of its own by Program.cs's
        // status pages, and the layout's maintenance notice still reading the agency's settings when that render
        // returned. The notice is held here until the test lets it read through its records context.
        await using var host = new DrainHost();
        await host.InitializeAsync();
        using var client = await host.SignedInAsync(await host.CreateUserAsync(RoleNames.Officer));

        var response = client.Http.GetAsync("/drain-test/no-such-page");
        var entered = await Task.WhenAny(host.Notice.Entered.Task, response).WaitAsync(Wait);
        Assert.True(entered == host.Notice.Entered.Task,
            $"The not-found page did not ask for the maintenance notice (answered {(response.IsCompleted ? response.Result.StatusCode : "nothing")}).");

        // Nothing marks the moment this render returns (the notice's scope is the status page's own), so it is only given time.
        await Task.Delay(Settle);
        Assert.False(response.IsCompleted, "The not-found page's request ended while the notice was still reading in its scope.");
        host.Notice.Release.SetResult();

        var answered = await response.WaitAsync(Wait);
        Assert.Equal(HttpStatusCode.NotFound, answered.StatusCode);
        Assert.Equal("read", await host.Notice.Outcome.Task.WaitAsync(Wait));
    }

    /// <summary>
    /// Waits until the pipeline has come back to the drain, which closes the scope's requests before it waits for them,
    /// then gives it <see cref="Settle"/> to go further if it is going to. A fixed delay from the moment the request was
    /// sent said nothing on a busy machine: the pipeline might not have returned yet, and a host that disposed the scope
    /// early would have passed. A host with no drain shows the fault itself instead (the scope disposed, or the response
    /// ended), and that ends the wait too, so the assertions after it name what went wrong.
    /// </summary>
    private static async Task PipelineReturnedAsync(Run run, Task response)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!run.Requests.Closed && !run.Probe.Disposed && !response.IsCompleted)
        {
            Assert.True(waited.Elapsed < Wait, "The pipeline never came back from the page: its scope's requests were not closed.");
            await Task.Delay(10);
        }
        await Task.Delay(Settle);
    }

    /// <summary>Scoped; records that its scope was disposed, and completes <see cref="Disposal"/> when it is.</summary>
    public sealed class ScopeProbe : IAsyncDisposable
    {
        private readonly TaskCompletionSource _disposal = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Disposed => _disposal.Task.IsCompleted;

        public Task Disposal => _disposal.Task;

        public ValueTask DisposeAsync()
        {
            _disposal.TrySetResult();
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

        public NoticeGate Notice { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped<ScopeProbe>();
                services.AddSingleton<IStartupFilter>(new AppendPage(Abandoned));
                services.AddSingleton(Notice);
                services.AddTransient<IRequestHandler<GetMaintenanceNoticeQuery, MaintenanceNoticeDto?>, HeldNoticeHandler>();
            });
        }

        public override async ValueTask DisposeAsync()
        {
            Abandoned.ReleaseAll();
            Notice.Release.TrySetResult();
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

    /// <summary>Holds the first maintenance notice read until released, and says how its read through the context went.</summary>
    public sealed class NoticeGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> Outcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Stands in for the notice's handler: waits, then reads through its records context as the real one does.</summary>
    public sealed class HeldNoticeHandler(AppDbContext db, NoticeGate gate) : IRequestHandler<GetMaintenanceNoticeQuery, MaintenanceNoticeDto?>
    {
        public async Task<MaintenanceNoticeDto?> Handle(GetMaintenanceNoticeQuery request, CancellationToken cancellationToken)
        {
            if (!gate.Entered.TrySetResult())
                return null; // only the first read is held
            await gate.Release.Task;
            try
            {
                await db.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync(CancellationToken.None);
                gate.Outcome.TrySetResult("read");
            }
            catch (ObjectDisposedException)
            {
                gate.Outcome.TrySetResult("disposed under it");
                throw;
            }
            return null;
        }
    }
}
