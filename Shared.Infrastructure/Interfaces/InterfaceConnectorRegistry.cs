using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Release;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Interfaces.Simulators;

namespace Shared.Infrastructure.Interfaces;

/// <summary>
/// The product's connectors (roadmap 1G.0, D1), as the host registered them: every <see cref="IInterfaceConnector"/> in
/// the container, in registration order. A connector whose descriptor leaves anything out, or a key used twice, stops the
/// host at start: either is a programming error, which <c>InterfaceConnectorGuardTests</c> catches first.
/// </summary>
public sealed class InterfaceConnectorRegistry : IInterfaceConnectorRegistry
{
    private readonly Dictionary<string, IInterfaceConnector> _byKey;

    public InterfaceConnectorRegistry(IEnumerable<IInterfaceConnector> connectors)
    {
        All = connectors.ToList();
        foreach (var connector in All)
        {
            if (connector.Descriptor.Problems() is { Count: > 0 } problems)
                throw new InvalidOperationException(
                    $"The connector {connector.GetType().Name} is not complete: {string.Join("; ", problems)}.");
        }
        var twice = All.GroupBy(c => c.Descriptor.Key, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
            throw new InvalidOperationException($"Two connectors have the key {twice.Key}.");
        _byKey = All.ToDictionary(c => c.Descriptor.Key, StringComparer.Ordinal);
    }

    public IReadOnlyList<IInterfaceConnector> All { get; }

    public IInterfaceConnector? Find(string? key) =>
        key is not null && _byKey.TryGetValue(key, out var connector) ? connector : null;
}

/// <summary>Registers the interface engine's connectors and their registry.</summary>
public static class InterfaceConnectorRegistration
{
    /// <summary>
    /// The connectors this release ships, each a singleton (a connector keeps no agency's state beyond what it was sent),
    /// and the registry over them. A new connector is added here; the guard test fails one that is not.
    /// </summary>
    public static IServiceCollection AddInterfaceConnectors(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(IInterfaceConnectorRegistry)))
            return services; // Registered once: a second call would offer every connector twice.
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<LoopbackConnector>();
        services.AddSingleton<IInterfaceConnector>(sp => sp.GetRequiredService<LoopbackConnector>());
        // The file readers (PR 4): a file connector's reader and a mapping's sample.
        services.TryAddSingleton<Modules.Records.Application.Interfaces.Mapping.IInterfaceFileReader, Mapping.InterfaceFileReader>();
        services.TryAddSingleton<TestFileConnector>();
        services.AddSingleton<IInterfaceConnector>(sp => sp.GetRequiredService<TestFileConnector>());
        services.TryAddSingleton<CadFileImportConnector>();
        services.AddSingleton<IInterfaceConnector>(sp => sp.GetRequiredService<CadFileImportConnector>());
        services.TryAddSingleton<CadHttpsConnector>();
        services.AddSingleton<IInterfaceConnector>(sp => sp.GetRequiredService<CadHttpsConnector>());
        // The line to an approved address (PR 13): the host's own name service and trusted certificates.
        services.TryAddSingleton(_ => new Https.ApprovedAddressHandlers());
        services.TryAddSingleton<JailHttpsConnector>();
        services.AddSingleton<IInterfaceConnector>(sp => sp.GetRequiredService<JailHttpsConnector>());
        services.TryAddSingleton<IInterfaceConnectorRegistry, InterfaceConnectorRegistry>();
        services.TryAddSingleton<InterfaceDeliveryWatch>(); // the delivery worker keeps it, the monitor and the alert read it
        return services;
    }

    /// <summary>
    /// The simulators (PR 10): invented systems whose other side runs inside this host. Only a host that shows the demo adds them,
    /// before its registry is built, so one with the demo off offers none.
    /// </summary>
    public static IServiceCollection AddInterfaceSimulators(this IServiceCollection services)
    {
        if (services.Any(d => d.ServiceType == typeof(NorthlineCadConnector)))
            return services;
        services.AddSingleton<NorthlineCadConnector>();
        services.AddSingleton<IInterfaceConnector>(sp => sp.GetRequiredService<NorthlineCadConnector>());
        services.AddSingleton<CountyJailConnector>();
        services.AddSingleton<IInterfaceConnector>(sp => sp.GetRequiredService<CountyJailConnector>());
        return services;
    }
}
