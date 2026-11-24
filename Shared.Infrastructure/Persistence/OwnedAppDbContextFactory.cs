using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;

namespace Shared.Infrastructure.Persistence;

/// <summary>
/// Creates an <see cref="AppDbContext"/> that the DI container does not track, for one short
/// lookup, and hands it out in a lease that disposes it.
/// </summary>
/// <remarks>
/// The context is built from the current scope with <see cref="ActivatorUtilities"/>, so it gets
/// the same options, audit interceptor, tenant provider and event dispatcher as one resolved from
/// the container. Resolving it from the container instead would register it for disposal with the
/// scope, which in a Blazor Server host lives as long as the circuit. <see cref="AppDbContext"/>
/// itself stays transient.
/// </remarks>
internal sealed class OwnedAppDbContextFactory(IServiceProvider services) : IApplicationDbContextFactory
{
    public ApplicationDbContextLease Create() =>
        new(ActivatorUtilities.CreateInstance<AppDbContext>(services), ownsContext: true);
}
