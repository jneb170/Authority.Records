using System.Runtime.CompilerServices;
using MediatR;

namespace Modules.Records.UI.Services;

/// <summary>
/// The MediatR requests running in one DI scope, so that a Blazor circuit's scope is disposed only once they have
/// finished (roadmap 1.6D, development plan D3). Scoped: one per circuit, prerender or HTTP request.
/// </summary>
/// <remarks>
/// <para>
/// When a tab closes, Blazor runs the circuit handlers' closing hooks and then disposes the circuit's scope, without
/// waiting for the work its components started. The records context is transient, so the scope owns every one it
/// handed to a handler, and disposing the scope disposed a context that another thread was still reading through.
/// On PostgreSQL that closed the connection under a running reader: the request failed with a disposed context or a
/// broken stream ("Exception while reading from stream", an index out of range inside Npgsql's message reader),
/// and the connection went back to the pool while that reader was still on it.
/// </para>
/// <para>
/// So <see cref="CircuitCloseHandler"/> calls <see cref="CloseAsync"/>: from then on a new request from the circuit
/// is refused as cancelled (a component's task that is cancelled is ignored by Blazor), a request sent from inside
/// a running one still runs, and the hook waits for the running ones, up to <see cref="DrainTimeout"/>, before
/// Blazor goes on to dispose the scope. They are not cancelled: a save the user started before closing the tab
/// finishes and is audited as it was. A background service's own scope only counts.
/// </para>
/// <para>
/// An HTTP request's scope is closed the same way by <see cref="Middleware.RequestScopeDrainMiddleware"/>, before
/// ASP.NET Core disposes it: the request's own scope, and the scope the status-code page is re-executed in. A
/// prerendered page does not always wait for its components (the not-found page re-executed for a 404 did not),
/// so a request a component sent, such as the layout's maintenance notice, could still be
/// reading when that scope was disposed, and the connection went back to the pool under it. The next request to
/// take that connection failed: on an <c>AgencyConfiguration</c> read, "another read operation is pending", or an
/// index out of range inside Npgsql.
/// </para>
/// </remarks>
public sealed class CircuitRequests
{
    /// <summary>
    /// How long a closing circuit waits for its requests: the database's command timeout (30 seconds), after which a
    /// request that still runs is disposed under, as before.
    /// </summary>
    public static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(30);

    // The scope whose request is running on this flow: a request it sends is part of that one, and is let through
    // after the close.
    private static readonly AsyncLocal<CircuitRequests?> Sending = new();

    private readonly object _gate = new();
    private int _running;
    private bool _closed;
    private TaskCompletionSource? _idle;

    /// <summary>True once the circuit has closed: requests are refused from then on.</summary>
    public bool Closed
    {
        get { lock (_gate) return _closed; }
    }

    /// <summary>How many requests are running in this scope.</summary>
    public int Running
    {
        get { lock (_gate) return _running; }
    }

    /// <summary>
    /// Runs <paramref name="send"/>, counted while it runs. Refused with <see cref="OperationCanceledException"/> once
    /// the circuit has closed, unless it is sent from inside a request already running in this scope.
    /// </summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> send)
    {
        using var entry = Enter();
        // Set inside this async method, so it flows into the request and the requests it sends, and not back out to
        // the caller.
        Sending.Value = this;
        return await send();
    }

    /// <summary>
    /// Counts a request until the returned value is disposed, refused as <see cref="RunAsync{T}"/> is. For a stream,
    /// which <see cref="RunAsync{T}"/> cannot wrap.
    /// </summary>
    public Entry Enter()
    {
        var nested = ReferenceEquals(Sending.Value, this);
        lock (_gate)
        {
            if (_closed && !nested)
                throw new OperationCanceledException("The Blazor circuit that sent this request has closed.");
            _running++;
        }

        return new Entry(this);
    }

    /// <summary>
    /// Refuses new requests and completes when the running ones have finished, or after <paramref name="timeout"/>
    /// (true when they finished).
    /// </summary>
    public Task<bool> CloseAsync(TimeSpan timeout) => WaitAsync(timeout, close: true);

    /// <summary>
    /// Completes when the running requests have finished, or after <paramref name="timeout"/> (true when they
    /// finished), and goes on taking new ones: for a scope that may still be used, such as a request the exception
    /// handler re-executes in its own scope.
    /// </summary>
    public Task<bool> IdleAsync(TimeSpan timeout) => WaitAsync(timeout, close: false);

    private async Task<bool> WaitAsync(TimeSpan timeout, bool close)
    {
        Task idle;
        lock (_gate)
        {
            _closed |= close;
            if (_running == 0)
                return true;
            _idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            idle = _idle.Task;
        }

        try
        {
            await idle.WaitAsync(timeout);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private void Exit()
    {
        TaskCompletionSource? idle = null;
        lock (_gate)
        {
            if (--_running == 0)
            {
                // Taken, so a later wait (a scope waited on, then closed) waits for the requests running then.
                idle = _idle;
                _idle = null;
            }
        }

        idle?.TrySetResult();
    }

    /// <summary>One counted request; disposing it ends the count.</summary>
    public sealed class Entry(CircuitRequests owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Exit();
        }
    }
}

/// <summary>
/// The <see cref="ISender"/> the UI host hands out: MediatR's own, with each request counted in the scope's
/// <see cref="CircuitRequests"/> while it runs (see there).
/// </summary>
public sealed class CircuitTrackingSender(IMediator mediator, CircuitRequests requests) : ISender
{
    public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        => requests.RunAsync(() => mediator.Send(request, cancellationToken));

    public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default)
        where TRequest : IRequest
        => requests.RunAsync(async () =>
        {
            await mediator.Send(request, cancellationToken);
            return true;
        });

    public Task<object?> Send(object request, CancellationToken cancellationToken = default)
        => requests.RunAsync(() => mediator.Send(request, cancellationToken));

    public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default)
        => Counted(mediator.CreateStream(request, cancellationToken), cancellationToken);

    public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default)
        => Counted(mediator.CreateStream(request, cancellationToken), cancellationToken);

    // Counted from the first item asked for until the caller stops enumerating. Unlike a Send, a request the stream's
    // handler sends after the close is refused (nothing sends a stream request today).
    private async IAsyncEnumerable<T> Counted<T>(IAsyncEnumerable<T> stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var entry = requests.Enter();
        await foreach (var item in stream.WithCancellation(cancellationToken))
            yield return item;
    }
}
