using Microsoft.Extensions.DependencyInjection;

namespace Modules.Records.Application.Abstractions;

/// <summary>
/// Creates an <see cref="IApplicationDbContext"/> for one short lookup made by a long-lived
/// service (a scoped validator dependency, a close policy, the lock-state resolver).
/// </summary>
/// <remarks>
/// <para>
/// In a Blazor Server host the DI scope lasts as long as the circuit. A transient
/// <see cref="IApplicationDbContext"/> resolved from that scope is disposable, so the container
/// keeps every one it hands out until the circuit ends. A service that resolves one per call
/// therefore piles up open contexts for the whole session.
/// </para>
/// <para>
/// A context from <see cref="Create"/> is not tracked by the container: dispose the returned
/// <see cref="ApplicationDbContextLease"/> as soon as the lookup is done. The context still uses
/// the current scope's tenant provider and interceptors, so query filters behave exactly as for
/// a context injected into a handler.
/// </para>
/// </remarks>
public interface IApplicationDbContextFactory
{
    ApplicationDbContextLease Create();
}

/// <summary>A context from <see cref="IApplicationDbContextFactory.Create"/>, released on dispose.</summary>
public sealed class ApplicationDbContextLease : IDisposable, IAsyncDisposable
{
    private readonly IDisposable? _owned;

    /// <param name="context">The context to use.</param>
    /// <param name="ownsContext">True when the lease created the context and disposes it.</param>
    public ApplicationDbContextLease(IApplicationDbContext context, bool ownsContext)
    {
        Context = context;
        _owned = ownsContext ? context as IDisposable : null;
    }

    public IApplicationDbContext Context { get; }

    public void Dispose() => _owned?.Dispose();

    public ValueTask DisposeAsync()
    {
        if (_owned is IAsyncDisposable asyncDisposable)
            return asyncDisposable.DisposeAsync();

        _owned?.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Fallback for hosts that register <see cref="IApplicationDbContext"/> themselves (test hosts):
/// hands out the container's own instance and leaves its disposal to the container.
/// Shared.Infrastructure replaces this with a factory that creates and disposes a context.
/// </summary>
internal sealed class ContainerApplicationDbContextFactory(IServiceProvider services) : IApplicationDbContextFactory
{
    public ApplicationDbContextLease Create() =>
        new(services.GetRequiredService<IApplicationDbContext>(), ownsContext: false);
}
