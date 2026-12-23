using System.Net;
using Infrastructure.IntegrationTests.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Interfaces.Keys;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// Outside systems' keys (roadmap 1G.0 PR 3) on SQLite with the real pipeline: the interface harness's clock and loopback,
/// connectors to a real system and to one that never calls in, the agencies and their modules as a test sets them, and every
/// audit row the door writes captured.
/// </summary>
public abstract class InterfaceKeyHarness : InterfaceMessageHarness
{
    /// <summary>A connector whose real system calls in, as the CAD push of PR 11 will.</summary>
    protected static readonly InterfaceConnectorDescriptor RealCad = LoopbackConnector.Declared with
    {
        Key = "test-real-cad", Name = "Test CAD", Direction = InterfaceDirection.Inbound, Transport = InterfaceTransport.HttpsIn,
        DestinationKind = InterfaceDestinationKind.ReceivesNothing, ReachesRealSystem = true, NeedsAgreement = true,
        MessageTypes = [.. LoopbackConnector.Declared.MessageTypes.Where(t => t.Direction == InterfaceDirection.Inbound)],
    };

    /// <summary>A connector we send to: its system never calls in.</summary>
    protected static readonly InterfaceConnectorDescriptor SendsOnly = LoopbackConnector.Declared with
    {
        Key = "test-sends-only", Name = "Test jail", Direction = InterfaceDirection.Outbound, Transport = InterfaceTransport.HttpsOut,
        DestinationKind = InterfaceDestinationKind.Jail, ReachesRealSystem = true, NeedsAgreement = true, SignsRequests = true,
        MessageTypes = [.. LoopbackConnector.Declared.MessageTypes.Where(t => t.Direction == InterfaceDirection.Outbound)],
    };

    /// <summary>Where a call comes from unless a test says: this server, the only place a practice connection's key works from.</summary>
    protected static readonly IPAddress Dispatch = IPAddress.Parse("127.0.113.7");

    protected readonly InterfaceHostOptions Host = new();
    protected readonly CapturedAudit Audit = new();
    protected readonly HashSet<Guid> InterfacesOff = [];
    protected readonly InterfaceSystemsOptions Limits = new() { RefusedPerMinute = 5 };

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IOptions<InterfaceHostOptions>>(Options.Create(Host));
        services.AddSingleton<IInterfaceConnector>(new DeclaredConnector(RealCad));
        services.AddSingleton<IInterfaceConnector>(new DeclaredConnector(SendsOnly));
        services.AddSingleton<IAuditWriter>(Audit);
        services.AddSingleton<IAgencyModules>(new Modules(InterfacesOff));
    }

    protected InterfaceKeyHarness()
    {
        UserNames[UserA] = "Avery Admin";
        UserNames[UserB] = "Blake Admin";
    }

    /// <summary>The door as the host has it. One instance a test: it remembers what it has counted.</summary>
    protected InterfaceKeyAuthenticator Door => field ??= new InterfaceKeyAuthenticator(
        Provider.GetRequiredService<IServiceScopeFactory>(), Provider.GetRequiredService<IInterfaceConnectorRegistry>(),
        Options.Create(Host), Time);

    protected InterfaceKeyCallLog Calls => field ??= new InterfaceKeyCallLog(
        Provider.GetRequiredService<IServiceScopeFactory>(), Options.Create(Limits), Time, Logs.Factory.CreateLogger<InterfaceKeyCallLog>());

    /// <summary>A pass of the watch for unused keys, with no signed-in user, as the host runs it.</summary>
    protected Task<int> DisableUnusedAsync() => AsTheHost(() => new InterfaceKeyWatch(
            Provider, Calls, new StartedLifetime(), Options.Create(new InterfaceKeyWatchOptions()), Time, Logs.Factory.CreateLogger<InterfaceKeyWatch>())
        .DisableUnusedAsync(CancellationToken.None));

    /// <summary>Checks a key as a call with it would, with no signed-in user.</summary>
    protected Task<InterfaceKeyCheck> CallAsync(string? key, IPAddress? from = null, bool secure = true) =>
        AsTheHost(() => Door.CheckAsync(key, from ?? Dispatch, secure, CancellationToken.None));

    protected async Task<InterfaceKeyRefusalReason?> RefusalAsync(string? key, IPAddress? from = null, bool secure = true) =>
        (await CallAsync(key, from, secure)).Refusal?.Reason;

    protected Task<InterfaceKeyMadeDto> MakeAsync(InterfaceConnection connection, InterfaceKeyMode mode = InterfaceKeyMode.Test, params string[] networks) =>
        Send(new MakeInterfaceKeyCommand(connection.Id, mode, networks));

    /// <summary>Closes the agency, or opens it again, as its jurisdiction's administrator would.</summary>
    protected void SetAgencyActive(Guid agencyId, bool active)
    {
        var agencies = ((FixedAgencies)Provider.GetRequiredService<IAgencyDirectory>()).Agencies;
        var at = agencies.FindIndex(a => a.Id == agencyId);
        agencies[at] = agencies[at] with { IsActive = active };
    }

    protected async Task<InterfaceKey> StoredKeyAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.InterfaceKeys.IgnoreQueryFilters().AsNoTracking().SingleAsync(k => k.Id == id);
    }

    protected sealed class CapturedAudit : IAuditWriter
    {
        private readonly List<AuditAccessEntry> _rows = [];

        /// <summary>When set, a write fails with it.</summary>
        public Exception? Failure { get; set; }

        /// <summary>When set, a write waits for it.</summary>
        public Task Gate { get; set; } = Task.CompletedTask;

        public IReadOnlyList<AuditAccessEntry> Door
        {
            get
            {
                lock (_rows)
                    return [.. _rows.Where(r => r.Category == AuditCategories.Authentication)];
            }
        }

        public async Task WriteAsync(AuditAccessEntry entry, CancellationToken cancellationToken)
        {
            await Gate;
            if (Failure is { } failure)
                throw failure;
            lock (_rows)
                _rows.Add(entry);
        }
    }

    /// <summary>A connector the tests only declare.</summary>
    private sealed class DeclaredConnector(InterfaceConnectorDescriptor descriptor) : IInterfaceConnector
    {
        public InterfaceConnectorDescriptor Descriptor => descriptor;
    }

    /// <summary>Every module is on but the interfaces of the agencies a test switched off.</summary>
    private sealed class Modules(HashSet<Guid> interfacesOff) : IAgencyModules
    {
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => moduleKey != ModuleCatalog.Interfaces || !interfacesOff.Contains(agencyId);
        public bool IsEnabled(Guid agencyId, string moduleKey) => IsSwitchedOn(agencyId, moduleKey);
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }
}
