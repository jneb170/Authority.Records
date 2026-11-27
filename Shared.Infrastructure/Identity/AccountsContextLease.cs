using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// An accounts context for one call, from a scope of its own, disposed with it. <see cref="AuthDbContext"/> is scoped,
/// and a Blazor circuit is one scope, so a service that injected it would share it between requests the circuit runs at
/// once. SQLite never minded, its async calls finishing synchronously; on PostgreSQL the second one throws (roadmap
/// 1.6D), as it did for the records context (see <see cref="IApplicationDbContextFactory"/>).
/// </summary>
internal sealed class AccountsContextLease : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;

    private AccountsContextLease(AsyncServiceScope scope)
    {
        _scope = scope;
        Context = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
    }

    public AuthDbContext Context { get; }

    public static AccountsContextLease Create(IServiceScopeFactory scopes) => new(scopes.CreateAsyncScope());

    public ValueTask DisposeAsync() => _scope.DisposeAsync();
}
