using System.Collections.Concurrent;
using System.Text;
using Infrastructure.IntegrationTests.Configurations;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// Rules, and the delivery worker as the host runs it (roadmap 1G.0 PR 12b), with connectors that hand every message to the loopback inside
/// the test, whatever they declare. The clock is the test's: a record is quiet once a test says that time has passed.
/// </summary>
public abstract class InterfaceDeliveryHarness : InterfaceReleaseHarness
{
    /// <summary>A jail, a jail beyond this server, a jail's connector for another state, a system of the agency's own that keeps children's records apart, and a connector that does what a
    /// test tells it.</summary>
    protected const string SendingJail = "sending-jail", RealJail = "sending-real-jail", OtherStatesJail = "sending-other-state",
        SendingApart = "sending-apart", Told = "sending-as-told";

    protected readonly InterfaceHostOptions Host = new();
    protected readonly ToldSender Teller = new();

    /// <summary>What the check after a restore found: nothing, unless a test says otherwise.</summary>
    protected readonly CourtOrderRestoreStatus Restored = new();

    protected static readonly CourtOrderRestoreReport NothingCameBack = new(0, 0, 0, 0, 0);

    private readonly SwitchedModules _modules = new();
    private readonly ConcurrentDictionary<Guid, InterfaceSendContext> _given = new();

    /// <summary>What a test has happen once in the middle of a look: after the record was read and before it is decided on, and after the decision.</summary>
    protected Func<Task>? AfterReading, AfterDeciding;

    /// <summary>One at a time, as SQLite's one connection needs. The PostgreSQL tests run it as the host does.</summary>
    protected virtual OutboundDeliveryWorkerOptions WorkerOptions { get; } = new() { ConnectionsAtOnce = 1, RecordsAtOnce = 1 };

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        Restored.Set(NothingCameBack);
        services.AddSingleton<IOptions<InterfaceHostOptions>>(Options.Create(Host));
        services.AddSingleton<IAgencyModules>(_modules);
        services.AddSingleton<ICaseAssigneeDirectory>(new Meanwhile(() => OnceAsync(ref AfterReading)));
        services.AddSingleton<IFieldProtector>(new DigestsAfter(() => OnceAsync(ref AfterDeciding), () => FieldKeys.Protector));
        services.AddSingleton<IInterfaceConnector>(Teller);
        var jail = LoopbackConnector.Declared with { Key = SendingJail, Name = "A jail that is sent to", DestinationKind = InterfaceDestinationKind.Jail };
        Add(jail);
        Add(jail with { Key = RealJail, Name = "A jail beyond this server", Transport = InterfaceTransport.HttpsOut, ReachesRealSystem = true, NeedsAgreement = true, SignsRequests = true });
        Add(LoopbackConnector.Declared with { Key = SendingApart, Name = "A system that is sent children's records", KeepsChildrensRecordsApart = true });
        Add(jail with { Key = OtherStatesJail, Name = "Another state's jail", State = "OK" });

        void Add(InterfaceConnectorDescriptor descriptor) =>
            services.AddSingleton<IInterfaceConnector>(sp => new ThroughTheLoopback(descriptor, sp.GetRequiredService<LoopbackConnector>(), _given));
    }

    /// <summary>Done by a person, elsewhere: inside the engine's own work a save would be refused (D24).</summary>
    protected async Task ElsewhereAsync(Func<Task> work)
    {
        var (userId, agencyId, _) = Acting;
        ActAs(UserA, AgencyA);
        try
        {
            Task done;
            using (ExecutionContext.SuppressFlow())
                done = Task.Run(work);
            await done;
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    private Task OnceAsync(ref Func<Task>? change)
    {
        var now = change;
        change = null;
        return now is null ? Task.CompletedTask : ElsewhereAsync(now);
    }

    protected void SwitchInterfaces(bool on, Guid? agencyId = null)
    {
        if (on)
            _modules.Off.Remove(agencyId ?? AgencyA);
        else
            _modules.Off.Add(agencyId ?? AgencyA);
    }

    protected void SetAgencyActive(bool active)
    {
        var agencies = ((FixedAgencies)Provider.GetRequiredService<IAgencyDirectory>()).Agencies;
        var at = agencies.FindIndex(a => a.Id == AgencyA);
        agencies[at] = agencies[at] with { IsActive = active };
    }

    /// <summary>A live connection with a live rule for arrests.</summary>
    protected async Task<InterfaceConnection> SendingAsync(
        string connectorKey = SendingJail, ArrestForBookingTrigger trigger = ArrestForBookingTrigger.Recorded, Guid? facility = null, params string[] heldBack)
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: connectorKey);
        if (connectorKey == RealJail)
            await MayCallAsync(connection);
        await RuleAsync(connection, trigger, facility, heldBack);
        return connection;
    }

    /// <summary>Gives the connection the address and the secret that calling out takes (PR 13).</summary>
    protected async Task MayCallAsync(InterfaceConnection connection)
    {
        Host.Approve(connection.Id);
        await StoreSecretAsync(connection);
    }

    protected async Task StoreSecretAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        await SendingSetUp.StoreSecretAsync(db, FieldKeys.Protector, connection.Id, UserA, Now);
    }

    protected async Task<InterfaceRule> RuleAsync(
        InterfaceConnection connection, ArrestForBookingTrigger trigger = ArrestForBookingTrigger.Recorded, Guid? facility = null, params string[] heldBack)
    {
        await using var db = CreateDb();
        var number = 1 + await db.InterfaceRules.IgnoreQueryFilters().CountAsync(r => r.ConnectionId == connection.Id);
        var rule = InterfaceRule.Draft(connection, Booking.Key, Booking.Version, number, new InterfaceRuleTerms(trigger.ToString(), facility, heldBack), UserA, Now);
        rule.PutLive(false, UserA, Now);
        db.InterfaceRules.Add(rule);
        await db.SaveChangesAsync();
        return rule;
    }

    protected OutboundDeliveryWorker Deliverer(OutboundDeliveryWorkerOptions? options = null) => new(
        Provider, new StartedLifetime(), Options.Create(options ?? WorkerOptions), new FixedMonitor(Host), Restored, Time, Logs.Factory.CreateLogger<OutboundDeliveryWorker>());

    /// <summary>One pass of the delivery worker, <paramref name="after"/> the last thing that happened (a record's 30 quiet seconds, unless said).</summary>
    protected Task<int> DeliverAsync(TimeSpan? after = null, OutboundDeliveryWorkerOptions? options = null)
    {
        Time.Advance(after ?? TimeSpan.FromSeconds(31));
        return AsTheHost(() => Deliverer(options).RunOnceAsync(CancellationToken.None));
    }

    /// <summary>What the engine last told the connector of the connection, with a message on it.</summary>
    protected InterfaceSendContext? GivenTo(Guid connectionId) => _given.GetValueOrDefault(connectionId);

    /// <summary>What the other side of <paramref name="connection"/> holds, as text, in the order it came.</summary>
    protected IReadOnlyList<string> ArrivedAt(InterfaceConnection connection) =>
        Loopback.Received(connection.Id).Select(r => Encoding.UTF8.GetString(r.Content)).ToList();

    /// <summary>Corrects the arrest's charge, as saving its page does.</summary>
    protected async Task CorrectAsync(Guid arrestId, int counts)
    {
        await using var db = CreateDb();
        var line = await db.ArrestChargeLinks.SingleAsync(l => l.ArrestId == arrestId);
        Assert.True(line.Change(counts, line.OffenseDate, line.FamilyViolence, UserA));
        await db.SaveChangesAsync();
    }

    /// <summary>Delivers the notice that the arrest changed, as a save, the outbox or a replay does.</summary>
    protected async Task SayItChangedAsync(Guid arrestId)
    {
        using var scope = Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IPublisher>().Publish(new RecordContentChangedDomainEvent<Arrest>(arrestId));
    }

    /// <summary>Leaves the arrest with just these marks, as a mark set or lifted does.</summary>
    protected async Task SetMarksAsync(Guid arrestId, RecordRestrictions marks)
    {
        await MarkAsync(arrestId, marks);
        await using var db = CreateDb();
        (await db.Set<RestrictedRecord>().IgnoreQueryFilters().SingleAsync(r => r.RecordId == arrestId)).Set(marks, Now);
        await db.SaveChangesAsync();
    }

    protected async Task<InterfaceSendState?> StateAsync(InterfaceConnection connection, Guid recordId)
    {
        await using var db = CreateDb();
        return await db.InterfaceSendStates.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(s => s.ConnectionId == connection.Id && s.RecordId == recordId);
    }

    protected async Task ChangeStateAsync(InterfaceConnection connection, Guid recordId, Action<InterfaceSendState> change)
    {
        await using var db = CreateDb();
        change(await db.InterfaceSendStates.IgnoreQueryFilters().SingleAsync(s => s.ConnectionId == connection.Id && s.RecordId == recordId));
        await db.SaveChangesAsync();
    }

    protected async Task<List<AuditLogReadModel>> AuditRowsAsync(string eventType)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.EventType == eventType).ToListAsync();
    }

    /// <summary>Declares what it is told and hands each message to the loopback: nothing leaves the test.</summary>
    private sealed class ThroughTheLoopback(InterfaceConnectorDescriptor descriptor, LoopbackConnector loopback, ConcurrentDictionary<Guid, InterfaceSendContext> given) : IInterfaceSender
    {
        public InterfaceConnectorDescriptor Descriptor => descriptor;

        public Task<InterfaceDeliveryOutcome> SendAsync(InterfaceDelivery delivery, InterfaceSendContext context, CancellationToken cancellationToken)
        {
            given[context.ConnectionId] = context;
            return loopback.SendAsync(delivery, context, cancellationToken);
        }
    }

    /// <summary>Does what a test says with each message, and keeps their ids.</summary>
    protected sealed class ToldSender : IInterfaceSender
    {
        public InterfaceConnectorDescriptor Descriptor { get; } =
            LoopbackConnector.Declared with { Key = Told, Name = "A jail that does as told", DestinationKind = InterfaceDestinationKind.Jail };

        public Func<InterfaceDelivery, CancellationToken, Task<InterfaceDeliveryOutcome>> Does { get; set; } =
            (_, _) => Task.FromResult(InterfaceDeliveryOutcome.Delivered("TOLD"));

        public List<InterfaceDelivery> Handed { get; } = [];

        public Task<InterfaceDeliveryOutcome> SendAsync(InterfaceDelivery delivery, InterfaceSendContext context, CancellationToken cancellationToken)
        {
            lock (Handed)
                Handed.Add(delivery);
            return Does(delivery, cancellationToken);
        }
    }

    /// <summary>Every module is on but the interfaces of the agencies a test switched off.</summary>
    private sealed class SwitchedModules : IAgencyModules
    {
        public HashSet<Guid> Off { get; } = [];
        public bool IsSwitchedOn(Guid agencyId, string moduleKey) => moduleKey != ModuleCatalog.Interfaces || !Off.Contains(agencyId);
        public bool IsEnabled(Guid agencyId, string moduleKey) => IsSwitchedOn(agencyId, moduleKey);
        public bool Allows(Guid agencyId, string permission) => true;
        public bool Allows(Guid agencyId, Guid userId, string permission) => true;
        public IReadOnlySet<Guid>? LimitedTo(Guid agencyId, string moduleKey) => null;
        public void Invalidate(Guid agencyId) { }
    }

    /// <summary>The digest of a message is made between the decision and the last question before the hand-over.</summary>
    private sealed class DigestsAfter(Func<Task> change, Func<IFieldProtector> keys) : IFieldProtector
    {
        public Task<byte[]> ProtectAsync(ReadOnlyMemory<byte> value, string context, CancellationToken cancellationToken = default) =>
            keys().ProtectAsync(value, context, cancellationToken);

        public Task<byte[]> RevealAsync(ReadOnlyMemory<byte> protectedValue, string context, CancellationToken cancellationToken = default) =>
            keys().RevealAsync(protectedValue, context, cancellationToken);

        public async Task<string> DigestAsync(ReadOnlyMemory<byte> value, string context, CancellationToken cancellationToken = default)
        {
            await change();
            return await keys().DigestAsync(value, context, cancellationToken);
        }

        public Task<bool> NeedsNewKeyAsync(ReadOnlyMemory<byte> protectedValue, CancellationToken cancellationToken = default) =>
            keys().NeedsNewKeyAsync(protectedValue, cancellationToken);
    }

    private sealed class FixedMonitor(InterfaceHostOptions value) : IOptionsMonitor<InterfaceHostOptions>
    {
        public InterfaceHostOptions CurrentValue => value;
        public InterfaceHostOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<InterfaceHostOptions, string?> listener) => null;
    }
}
