using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Interfaces.Simulators;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// Guards on the product's connectors (roadmap 1G.0, D1 and the testing plan): every connector in the code is registered,
/// passes the connector contract through a test class of its own, and declares itself completely; the registry stops a
/// host that offers an incomplete connector or one key twice.
/// </summary>
public sealed class InterfaceConnectorGuardTests
{
    private static readonly Type[] ConnectorTypes = typeof(InterfaceConnectorRegistry).Assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IInterfaceConnector).IsAssignableFrom(t))
        .ToArray();

    /// <summary>A host with the demo's simulators, unless <paramref name="simulators"/> is false: an agency's own installation.</summary>
    private static ServiceProvider Host(bool simulators = true)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInterfaceConnectors();
        if (simulators)
            services.AddInterfaceSimulators();
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Every_connector_in_the_code_is_registered()
    {
        using var host = Host();
        var registered = host.GetRequiredService<IInterfaceConnectorRegistry>().All.Select(c => c.GetType()).ToHashSet();

        Assert.NotEmpty(ConnectorTypes);
        Assert.All(ConnectorTypes, type => Assert.True(registered.Contains(type),
            $"{type.Name} is not registered: add it to InterfaceConnectorRegistration.AddInterfaceConnectors (a simulator, to AddInterfaceSimulators)."));
    }

    [Fact]
    public void Only_a_host_with_the_demos_simulators_offers_one()
    {
        using var agencys = Host(simulators: false);
        using var demos = Host();
        var simulators = ConnectorTypes.Where(t => t.Namespace == typeof(NorthlineCadConnector).Namespace).ToHashSet();
        var offered = agencys.GetRequiredService<IInterfaceConnectorRegistry>().All;

        Assert.Contains(typeof(NorthlineCadConnector), simulators);
        Assert.DoesNotContain(offered, c => simulators.Contains(c.GetType()));
        Assert.Equal(ConnectorTypes.Length - simulators.Count, offered.Count);
        // What a simulator plays runs inside the host: it reaches no real system, so it needs no agreement (D3, D5).
        Assert.All(demos.GetRequiredService<IInterfaceConnectorRegistry>().All.Where(c => simulators.Contains(c.GetType())), c =>
            Assert.Equal((InterfaceTransport.InProcess, false, false), (c.Descriptor.Transport, c.Descriptor.ReachesRealSystem, c.Descriptor.NeedsAgreement)));
    }

    [Fact]
    public void Every_connector_that_sends_passes_the_contract_in_a_test_class_of_its_own()
    {
        var tested = typeof(InterfaceConnectorGuardTests).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && t.IsSubclassOf(typeof(InterfaceConnectorContract)))
            .Select(t => ((InterfaceConnectorContract)Activator.CreateInstance(t)!).ConnectorType)
            .ToHashSet();

        Assert.All(ConnectorTypes.Where(t => typeof(IInterfaceSender).IsAssignableFrom(t)), type => Assert.True(tested.Contains(type),
            $"{type.Name} has no contract tests: derive a test class from InterfaceConnectorContract for it."));
    }

    [Fact]
    public void A_connector_that_declares_sending_can_send()
    {
        using var host = Host();

        Assert.All(host.GetRequiredService<IInterfaceConnectorRegistry>().All
                .Where(c => c.Descriptor.Direction is InterfaceDirection.Outbound or InterfaceDirection.Both),
            connector => Assert.IsAssignableFrom<IInterfaceSender>(connector));
    }

    [Fact]
    public void A_connector_that_declares_receiving_can_read_what_it_receives()
    {
        using var host = Host();

        // The message store refuses a type the connector does not read, and the worker holds one it cannot (1G.0 PR 2).
        Assert.All(host.GetRequiredService<IInterfaceConnectorRegistry>().All
                .Where(c => c.Descriptor.Direction is InterfaceDirection.Inbound or InterfaceDirection.Both),
            connector =>
            {
                Assert.IsAssignableFrom<IInterfaceReceiver>(connector);
                Assert.Contains(connector.Descriptor.MessageTypes, t => t.Direction == InterfaceDirection.Inbound);
            });
    }

    [Fact]
    public void Every_registered_connector_declares_itself_completely_under_a_key_of_its_own()
    {
        using var host = Host();
        var registry = host.GetRequiredService<IInterfaceConnectorRegistry>();

        Assert.All(registry.All, connector => Assert.Empty(connector.Descriptor.Problems()));
        Assert.Equal(registry.All.Count, registry.All.Select(c => c.Descriptor.Key).Distinct(StringComparer.Ordinal).Count());
        Assert.Same(registry.Find(LoopbackConnector.ConnectorKey), host.GetRequiredService<LoopbackConnector>());
        Assert.Null(registry.Find("LOOPBACK"));
        Assert.Null(registry.Find(null));
    }

    [Fact]
    public void Registering_the_connectors_twice_offers_each_once()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInterfaceConnectors();
        services.AddInterfaceSimulators();
        services.AddInterfaceConnectors();
        services.AddInterfaceSimulators();
        using var host = services.BuildServiceProvider();

        var keys = host.GetRequiredService<IInterfaceConnectorRegistry>().All.Select(c => c.Descriptor.Key).ToList();
        Assert.Equal(ConnectorTypes.Length, keys.Count);
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void The_registry_refuses_an_incomplete_connector_or_a_key_used_twice()
    {
        var incomplete = new Declared(LoopbackConnector.Declared with { Key = "two-way", ReachesRealSystem = true, NeedsAgreement = false });
        var twice = new Declared(LoopbackConnector.Declared);

        var refusal = Assert.Throws<InvalidOperationException>(() => new InterfaceConnectorRegistry([incomplete]));
        Assert.Contains("needs the agreement", refusal.Message);
        refusal = Assert.Throws<InvalidOperationException>(() => new InterfaceConnectorRegistry([twice, new Declared(LoopbackConnector.Declared)]));
        Assert.Contains("loopback", refusal.Message);
    }

    /// <summary>D19: a maximum that does not fit what the connector sends, or a word about children's records that is not its to give.</summary>
    [Fact]
    public void A_connector_whose_maximum_does_not_fit_what_it_sends_is_incomplete()
    {
        var declared = LoopbackConnector.Declared;
        var most = declared.Maximum;
        Assert.Contains(ArrestForBookingMessage.LastName, most.Fields);

        Assert.Contains((declared with { Maximum = most with { RecordKinds = [] } }).Problems(), p => p.Contains("its maximum does not name"));
        Assert.Contains((declared with { Maximum = most with { Fields = most.Fields.Where(f => f != ArrestForBookingMessage.LastName).ToList() } }).Problems(),
            p => p.Contains($"its maximum leaves out {ArrestForBookingMessage.LastName}"));
        Assert.Contains((declared with { Maximum = most with { Fields = [.. most.Fields, "narrative"] } }).Problems(), p => p.Contains("(narrative) that none of its message types has"));
        Assert.Contains((declared with { DestinationKind = InterfaceDestinationKind.Jail, KeepsChildrensRecordsApart = true }).Problems(),
            p => p.Contains("keeps children's records apart"));
        Assert.Empty((declared with { DestinationKind = InterfaceDestinationKind.OwnSystem, KeepsChildrensRecordsApart = true }).Problems());
    }

    [Fact]
    public void A_message_type_goes_one_way_and_a_connector_declares_the_catalogs_own()
    {
        Assert.All(InterfaceMessageTypes.All,
            t => Assert.True(t.Direction is InterfaceDirection.Inbound or InterfaceDirection.Outbound or InterfaceDirection.Asks, $"{t.Key} goes {t.Direction}"));
        // Only a lookup asks (1G.0 D39; 1G.1), and it does nothing else.
        Assert.Equal(LookupMessageTypes.All.Select(t => t.Key).Order(), InterfaceMessageTypes.All.Where(t => t.Direction == InterfaceDirection.Asks).Select(t => t.Key).Order());

        // A copy that claims another direction is judged by the catalog's entry, and refused.
        var turned = LoopbackConnector.Declared with
        {
            Direction = InterfaceDirection.Inbound,
            DestinationKind = InterfaceDestinationKind.ReceivesNothing,
            MessageTypes = [InterfaceMessageTypes.LoopbackTest with { Direction = InterfaceDirection.Inbound }],
        };
        Assert.Contains(turned.Problems(), p => p.Contains("differs from the catalog"));
        Assert.Contains((LoopbackConnector.Declared with { ReachesRealSystem = true, NeedsAgreement = true }).Problems(),
            p => p.Contains("runs inside this server"));
        // Its key would be taken from anywhere with real traffic switched off, and without an agreement.
        Assert.Contains((CadHttpsConnector.Declared with { ReachesRealSystem = false }).Problems(), p => p.Contains("called over HTTPS from outside"));
    }

    [Fact]
    public void Every_message_types_fields_are_checked_as_its_connector_is_registered()
    {
        Assert.All(InterfaceMessageTypes.All, t => Assert.Empty(t.FieldProblems()));

        // A code field with no list would reach a mapping's crosswalk with nothing to translate into: refused.
        var noList = TestFileConnector.Declared with
        {
            MessageTypes = [InterfaceMessageTypes.TestItemIn with { Fields = [new("kind", "Kind", InterfaceFieldKind.Code, MaxLength: 40)] }],
        };
        Assert.Contains(noList.Problems(), p => p == "the code field kind of test-item needs its list of codes");
    }

    private sealed class Declared(InterfaceConnectorDescriptor descriptor) : IInterfaceConnector
    {
        public InterfaceConnectorDescriptor Descriptor => descriptor;
    }
}
