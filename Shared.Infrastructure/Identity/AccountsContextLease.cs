using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Shared.Infrastructure.Persistence;

namespace Shared.Infrastructure.Identity;

/// <summary>
/// An accounts context for one call, from a scope of its own, disposed with it. <see cref="AuthDbContext"/> is scoped,
/// and a Blazor circuit (or a page's prerender) is one scope, so a service that injected it, or the scope's
/// <see cref="UserManager{TUser}"/> whose store holds it, would share it between requests the scope runs at once. On one
/// context the second throws "A second operation was started on this context instance" (roadmap 1.6D), as it did for the
/// records context (see <see cref="IApplicationDbContextFactory"/>). <see cref="Users"/> works on <see cref="Context"/>,
/// so a call that changes a user and their agencies writes both on one context.
/// </summary>
public sealed class AccountsContextLease : IAsyncDisposable
{
    private readonly AsyncServiceScope _scope;
    private UserManager<ApplicationUser>? _users;

    private AccountsContextLease(AsyncServiceScope scope)
    {
        _scope = scope;
        Context = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
    }

    public AuthDbContext Context { get; }

    /// <summary>
    /// The lease's user manager, whose store is <see cref="Context"/>. Raw Identity: it checks none of the rules on who may
    /// change whom (D27, D37, the agency boundary) and writes no audit row, so a change to another user's account, roles
    /// or agencies goes through <c>IUserManagementService</c>, never through this.
    /// </summary>
    public UserManager<ApplicationUser> Users => _users ??= _scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

    /// <summary>The lease's own scope, for a service that must work on the same context (the password rules, roadmap 1.5).</summary>
    public IServiceProvider Services => _scope.ServiceProvider;

    public static AccountsContextLease Create(IServiceScopeFactory scopes) => new(scopes.CreateAsyncScope());

    public ValueTask DisposeAsync() => _scope.DisposeAsync();
}
