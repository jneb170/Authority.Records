using System.Reflection;
using MediatR;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.UI.Services;
using Modules.Records.UI.Tests.Api;
using Shared.Infrastructure.Identity;
using Shared.Infrastructure.Persistence;

namespace Modules.Records.UI.Tests.Services;

/// <summary>
/// Roadmap 1.6D, development plan D3: closing a tab while its page loaded made Blazor dispose the circuit's scope, and
/// with it the records contexts its running requests read through. On PostgreSQL that closed a connection under a
/// running reader (the PostgreSQL smoke's "Cannot access a disposed context instance", and under load Npgsql's own
/// stream and message errors). Through the host's own registrations, closing the circuit as Blazor does (the circuit
/// handlers' closing hooks, then the scope's disposal): the scope outlives the requests running in it.
/// </summary>
public sealed class CircuitRequestsTests(CircuitRequestsTests.Host host) : IClassFixture<CircuitRequestsTests.Host>
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task A_request_running_when_its_circuit_closes_finishes_before_the_scope_is_disposed()
    {
        var (circuit, _) = await OpenCircuitAsync();
        var held = new Gate();
        var request = circuit.ServiceProvider.GetRequiredService<ISender>().Send(new HoldRequest(held));
        await EnteredAsync(held, request);

        var closing = CloseLikeBlazorAsync(circuit);
        await Task.Delay(200);
        Assert.False(closing.IsCompleted, "Blazor went on to dispose the scope while a request in it was still running.");

        held.Release.SetResult();
        Assert.Equal(1, await request.WaitAsync(Wait)); // read through its context after the close: not disposed
        await closing.WaitAsync(Wait);
    }

    [Fact]
    public async Task A_closed_circuit_refuses_its_new_requests_as_cancelled()
    {
        var (circuit, _) = await OpenCircuitAsync();
        var sender = circuit.ServiceProvider.GetRequiredService<ISender>();
        await CloseLikeBlazorAsync(circuit).WaitAsync(Wait);

        var refused = sender.Send(new PingRequest());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => refused);
        Assert.True(refused.IsCanceled, "Blazor ignores a component task that is cancelled, and logs one that faults.");
    }

    [Fact]
    public async Task A_request_sent_from_inside_a_running_one_still_runs_after_the_close()
    {
        var (circuit, _) = await OpenCircuitAsync();
        var held = new Gate();
        var request = circuit.ServiceProvider.GetRequiredService<ISender>().Send(new HoldRequest(held, SendsPing: true));
        await EnteredAsync(held, request);

        var closing = CloseLikeBlazorAsync(circuit);
        await ClosedAsync(circuit); // the ping is sent after the close, or the test proves nothing
        held.Release.SetResult();

        Assert.Equal(2, await request.WaitAsync(Wait));
        await closing.WaitAsync(Wait);
    }

    [Fact]
    public async Task A_request_that_fails_while_its_closing_circuit_waits_is_audited_as_failed()
    {
        // Nothing is disposed under it during the wait, so its failure is its own, not its caller leaving.
        var (circuit, userId) = await OpenCircuitAsync();
        var held = new Gate();
        var request = circuit.ServiceProvider.GetRequiredService<ISender>().Send(new HoldRequest(held, Throws: true));
        await EnteredAsync(held, request);

        var closing = CloseLikeBlazorAsync(circuit);
        await ClosedAsync(circuit);
        held.Release.SetResult();

        await Assert.ThrowsAsync<TimeoutException>(() => request);
        await closing.WaitAsync(Wait);
        var row = Assert.Single(await host.AuditRowsForAsync(userId), r => r.RequestName == nameof(HoldRequest));
        Assert.Equal(AuditOutcomes.Failed, row.Outcome);
        Assert.DoesNotContain("CallerLeft", row.Payload);
    }

    [Fact]
    public async Task Requests_in_a_scope_that_never_closes_are_only_counted()
    {
        // A scope no circuit marked (a prerender, an API request, a background service's own), signed in all the same.
        var (opened, _) = await OpenCircuitAsync(marked: false);
        await using var scope = opened;
        var requests = scope.ServiceProvider.GetRequiredService<CircuitRequests>();
        var held = new Gate();
        var request = scope.ServiceProvider.GetRequiredService<ISender>().Send(new HoldRequest(held));
        await EnteredAsync(held, request);

        Assert.Equal(1, requests.Running);
        held.Release.SetResult();
        Assert.Equal(1, await request.WaitAsync(Wait));
        Assert.Equal(0, requests.Running);
        Assert.False(requests.Closed);
    }

    [Fact]
    public async Task A_close_stops_waiting_after_its_timeout()
    {
        var requests = new CircuitRequests();
        var never = new TaskCompletionSource<int>();
        var running = requests.RunAsync(() => never.Task);

        Assert.False(await requests.CloseAsync(TimeSpan.FromMilliseconds(50)));
        Assert.True(requests.Closed);
        Assert.Equal(1, requests.Running);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => requests.RunAsync(() => Task.FromResult(0)));

        never.SetResult(7);
        Assert.Equal(7, await running);
        Assert.Equal(0, requests.Running);
    }

    [Fact]
    public async Task A_scope_waited_on_and_then_closed_waits_again_for_the_requests_running_then()
    {
        // The exception handler's path (RequestScopeDrainMiddleware): wait without closing, then close after the error
        // page. The first wait's completion must not answer the second.
        var requests = new CircuitRequests();
        var first = new TaskCompletionSource<int>();
        var running = requests.RunAsync(() => first.Task);
        var idle = requests.IdleAsync(Wait);
        first.SetResult(1);
        Assert.True(await idle);
        await running;
        Assert.False(requests.Closed);

        var second = new TaskCompletionSource<int>();
        var stillRunning = requests.RunAsync(() => second.Task);
        var closing = requests.CloseAsync(Wait);
        await Task.Delay(100);
        Assert.False(closing.IsCompleted, "The close took the earlier wait's completion for its own.");

        second.SetResult(2);
        Assert.True(await closing.WaitAsync(Wait));
        Assert.Equal(2, await stillRunning);
    }

    [Fact]
    public void The_host_hands_out_the_counting_sender()
    {
        using var scope = host.Services.CreateScope();
        Assert.IsType<CircuitTrackingSender>(scope.ServiceProvider.GetRequiredService<ISender>());
        Assert.Contains(scope.ServiceProvider.GetServices<CircuitHandler>(), h => h is CircuitCloseHandler);
    }

    [Fact]
    public void No_page_or_service_of_the_host_sends_through_the_mediator_itself()
    {
        // IMediator is MediatR's own: a request sent through it is not counted, so its circuit's scope could be
        // disposed under it. Handlers may hold one (their request is counted by whoever sent it).
        var offenders = typeof(Program).Assembly.GetTypes()
            .SelectMany(t => t.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(p => p.GetCustomAttribute<InjectAttribute>() is not null && Uncounted(p.PropertyType))
                    .Select(p => $"{t.FullName}.{p.Name}")
                .Concat(t.GetConstructors(BindingFlags.Instance | BindingFlags.Public)
                    .SelectMany(c => c.GetParameters())
                    .Where(p => Uncounted(p.ParameterType) && t != typeof(CircuitTrackingSender))
                    .Select(p => $"{t.FullName}({p.Name})")))
            .Distinct()
            .ToList();

        Assert.True(offenders.Count == 0, "Inject ISender instead of IMediator or IPublisher: " + string.Join(", ", offenders));

        static bool Uncounted(Type type) => type == typeof(IMediator) || type == typeof(IPublisher);
    }

    /// <summary>Waits until the held request's handler runs; a request that failed before it says why.</summary>
    private static async Task EnteredAsync(Gate held, Task request)
    {
        if (await Task.WhenAny(held.Entered.Task, request).WaitAsync(Wait) == request)
            await request;
    }

    /// <summary>Waits until the circuit's close has begun refusing new requests.</summary>
    private static async Task ClosedAsync(AsyncServiceScope circuit)
    {
        var requests = circuit.ServiceProvider.GetRequiredService<CircuitRequests>();
        using var timeout = new CancellationTokenSource(Wait);
        while (!requests.Closed)
            await Task.Delay(10, timeout.Token);
    }

    /// <summary>
    /// A scope serving a Blazor circuit, as <c>Routes</c> marks one (unless <paramref name="marked"/> is false), with an
    /// officer signed in to it.
    /// </summary>
    private async Task<(AsyncServiceScope Circuit, Guid UserId)> OpenCircuitAsync(bool marked = true)
    {
        var account = await host.CreateUserAsync(RoleNames.Officer);
        var circuit = host.Services.CreateAsyncScope();
        if (marked)
            circuit.ServiceProvider.GetRequiredService<CircuitClientAddress>().Set("203.0.113.9");
        var users = circuit.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var principal = await circuit.ServiceProvider.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>()
            .CreateAsync((await users.FindByIdAsync(account.UserId.ToString()))!);
        var authentication = (IHostEnvironmentAuthenticationStateProvider)circuit.ServiceProvider.GetRequiredService<AuthenticationStateProvider>();
        authentication.SetAuthenticationState(Task.FromResult(new AuthenticationState(principal)));
        return (circuit, account.UserId);
    }

    /// <summary>
    /// What Blazor's <c>CircuitHost.DisposeAsync</c> does with the scope, on a thread of its own: await each circuit
    /// handler's <see cref="CircuitHandler.OnCircuitClosedAsync"/>, then dispose the scope.
    /// </summary>
    private static Task CloseLikeBlazorAsync(AsyncServiceScope circuit) => Task.Run(async () =>
    {
        foreach (var handler in circuit.ServiceProvider.GetServices<CircuitHandler>().OrderBy(h => h.Order))
            await handler.OnCircuitClosedAsync(null!, CancellationToken.None);
        await circuit.DisposeAsync();
    });

    public sealed class Gate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Holds until released, then reads through its records context (and, if asked, sends a ping).</summary>
    [Audited(AuditKind.View)]
    public sealed record HoldRequest(Gate Gate, bool SendsPing = false, bool Throws = false) : IRequest<int>;

    [Audited(AuditKind.View)]
    public sealed record PingRequest : IRequest<int>;

    public sealed class HoldHandler(AppDbContext db, ISender sender) : IRequestHandler<HoldRequest, int>
    {
        public async Task<int> Handle(HoldRequest request, CancellationToken cancellationToken)
        {
            request.Gate.Entered.SetResult();
            await request.Gate.Release.Task;
            if (request.Throws)
                throw new TimeoutException("The database did not answer in time.");
            var read = await db.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync(cancellationToken);
            return request.SendsPing ? read + await sender.Send(new PingRequest(), cancellationToken) : read;
        }
    }

    public sealed class PingHandler(AppDbContext db) : IRequestHandler<PingRequest, int>
    {
        public Task<int> Handle(PingRequest request, CancellationToken cancellationToken) =>
            db.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\"").SingleAsync(cancellationToken);
    }

    /// <summary>The API tests' host, with the two test requests' handlers.</summary>
    public sealed class Host : ApiTestHost
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddTransient<IRequestHandler<HoldRequest, int>, HoldHandler>();
                services.AddTransient<IRequestHandler<PingRequest, int>, PingHandler>();
            });
        }
    }
}
