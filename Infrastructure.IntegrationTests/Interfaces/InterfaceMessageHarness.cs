using System.Text;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The interface engine's message store, inbound worker and content cleaner (roadmap 1G.0 PR 2) on SQLite with the real
/// pipeline: the loopback connector as the reader, the field key ring in an accounts database of its own, a fixed clock that
/// a test moves, and every log line the engine and the loopback write captured.
/// </summary>
public abstract class InterfaceMessageHarness : MasterIndexHarness
{
    /// <summary>A text no log line, outcome, reason or summary may ever hold: it stands for a person's details in the content.</summary>
    protected const string Secret = "Quillfeather, Marisol 1990-04-12 DL 41235678";

    protected readonly TestFieldKeys FieldKeys = new();
    protected readonly InterfaceConnectorContract.CapturingLogs Logs = new();
    protected readonly Clock Time = new(new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero));

    /// <summary>A reader that waits, mid-try, until the worker is stopped: what a host stopping during a try meets.</summary>
    protected readonly StallingReader Stalling = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton(Logs.Factory);
        services.AddInterfaceConnectors();
        services.AddSingleton<IInterfaceConnector>(Stalling);
        // Through the test's key ring as it is now, so a test can restart it or lose its Data Protection keys mid-test.
        services.AddSingleton<IFieldProtector>(new CurrentFieldProtector(FieldKeys));
        services.AddSingleton<IUserDirectory>(new EmptyUserDirectory());
    }

    protected LoopbackConnector Loopback => Provider.GetRequiredService<LoopbackConnector>();

    protected DateTime Now => Time.GetUtcNow().UtcDateTime;

    /// <summary>A loopback connection of <paramref name="agencyId"/> (agency A by default) in <paramref name="status"/>.</summary>
    protected async Task<InterfaceConnection> ConnectionAsync(
        InterfaceConnectionStatus status = InterfaceConnectionStatus.Test, Guid? agencyId = null, string connectorKey = LoopbackConnector.ConnectorKey)
    {
        var connection = InterfaceConnection.Create(JurisdictionId, agencyId ?? AgencyA, connectorKey, "Test bench", UserA, Now);
        if (status != InterfaceConnectionStatus.Setup)
            connection.StartTesting([], UserA, Now);
        if (status is InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Paused)
            connection.Activate(new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false, false, false, UserA,
                DateOnly.FromDateTime(Now), Now));
        if (status == InterfaceConnectionStatus.Paused)
            connection.Pause(UserA, Now);
        if (status == InterfaceConnectionStatus.Retired)
            connection.Retire(UserA, Now);

        await using var db = CreateDb();
        db.InterfaceConnections.Add(connection);
        await db.SaveChangesAsync();
        return connection;
    }

    /// <summary>Changes a stored connection's status as a person would.</summary>
    protected async Task<InterfaceConnection> ChangeAsync(InterfaceConnection connection, Action<InterfaceConnection> change)
    {
        await using var db = CreateDb();
        var stored = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == connection.Id);
        change(stored);
        await db.SaveChangesAsync();
        return stored;
    }

    /// <summary>Stores <paramref name="content"/> as received on <paramref name="connection"/>, as PR 5a's upload and PR 11's route will.</summary>
    protected async Task<InterfaceReceipt> ReceiveAsync(
        InterfaceConnection connection, string content = Secret, string? sourceId = null, InterfaceMessageType? type = null) =>
        await ReceiveBytesAsync(connection, Encoding.UTF8.GetBytes(content), sourceId, type);

    protected async Task<InterfaceReceipt> ReceiveBytesAsync(
        InterfaceConnection connection, byte[] content, string? sourceId = null, InterfaceMessageType? type = null)
    {
        using var scope = Provider.CreateScope();
        return await InterfaceMessageStore.ReceiveAsync(
            scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(),
            Provider.GetRequiredService<IFieldProtector>(),
            Provider.GetRequiredService<IInterfaceConnectorRegistry>(),
            connection,
            type ?? InterfaceMessageTypes.LoopbackTestIn,
            content,
            sourceId,
            InterfaceHandedInBy.Person(UserA),
            Now,
            CancellationToken.None);
    }

    /// <summary>The inbound worker as the host runs it, with no signed-in user.</summary>
    protected InboundMessageWorker Worker(InboundMessageWorkerOptions? options = null) => new(
        Provider, new StartedLifetime(), Options.Create(options ?? new InboundMessageWorkerOptions()), Time,
        Logs.Factory.CreateLogger<InboundMessageWorker>());

    /// <summary>One pass of the inbound worker, with no signed-in user, as the host runs it. Returns how many reached an outcome.</summary>
    protected Task<int> RunWorkerAsync(InboundMessageWorkerOptions? options = null) => AsTheHost(() => Worker(options).RunOnceAsync(CancellationToken.None));

    /// <summary>One pass of the content cleaner, with no signed-in user, as the host runs it.</summary>
    protected Task<(int Contents, int TestMessages)> RunCleanerAsync() => AsTheHost(() => new InterfaceContentCleaner(
            Provider, new StartedLifetime(), Options.Create(new InterfaceContentCleanerOptions()), Time,
            Logs.Factory.CreateLogger<InterfaceContentCleaner>())
        .RunOnceAsync(CancellationToken.None));

    protected async Task<T> AsTheHost<T>(Func<Task<T>> work)
    {
        var (userId, agencyId, _) = Acting;
        ActAs(Guid.Empty, Guid.Empty);
        try
        {
            return await work();
        }
        finally
        {
            ActAs(userId, agencyId);
        }
    }

    /// <summary>The message as stored, with its tries, whatever the filters.</summary>
    protected async Task<InterfaceMessage> MessageAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.InterfaceMessages.IgnoreQueryFilters().AsNoTracking().Include(m => m.AttemptHistory).SingleAsync(m => m.Id == id);
    }

    /// <summary>The message's stored content, as the database holds it, or null.</summary>
    protected async Task<byte[]?> StoredContentAsync(Guid id)
    {
        await using var db = CreateDb();
        return await db.InterfaceMessageContents.Where(c => c.MessageId == id).Select(c => c.Protected).SingleOrDefaultAsync();
    }

    /// <summary>Every log line written so far holds nothing of <see cref="Secret"/>.</summary>
    protected void AssertNoLogLineHoldsTheContent() => Assert.All(Logs.Lines, AssertHoldsNothingOfTheContent);

    /// <summary><paramref name="text"/> holds nothing of <see cref="Secret"/>: its name, or its digits once ids and times are blanked.</summary>
    protected static void AssertHoldsNothingOfTheContent(string? text)
    {
        Assert.DoesNotContain("Quillfeather", text ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        IdentifierLeakAssert.NotInText(text ?? string.Empty, "41235678", "1990-04-12");
    }

    public override void Dispose()
    {
        base.Dispose();
        FieldKeys.Dispose();
    }

    /// <summary>A host that has started, for a background worker run once by a test.</summary>
    protected sealed class StartedLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    /// <summary>
    /// A receiving connector for the tests only: it notes whether the worker read it inside the engine's scope and in system
    /// mode, says it has started, and waits until the try is cancelled.
    /// </summary>
    protected sealed class StallingReader : IInterfaceReceiver
    {
        public const string Key = "stalling-test-reader";

        public InterfaceConnectorDescriptor Descriptor { get; } = LoopbackConnector.Declared with { Key = Key, Name = "Stalling test reader" };

        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool ReadInEngineScope { get; private set; }

        public bool ReadInSystemMode { get; private set; }

        public async Task<InterfaceReading> ReadAsync(InterfaceReceived message, InterfaceReadContext context, CancellationToken cancellationToken)
        {
            ReadInEngineScope = InterfaceEngineWork.IsActive;
            ReadInSystemMode = SystemAccess.IsActive;
            Reading.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    /// <summary>The protector of the test's key ring as it is at each call.</summary>
    private sealed class CurrentFieldProtector(TestFieldKeys keys) : IFieldProtector
    {
        public Task<byte[]> ProtectAsync(ReadOnlyMemory<byte> value, string context, CancellationToken cancellationToken = default) =>
            keys.Protector.ProtectAsync(value, context, cancellationToken);

        public Task<byte[]> RevealAsync(ReadOnlyMemory<byte> protectedValue, string context, CancellationToken cancellationToken = default) =>
            keys.Protector.RevealAsync(protectedValue, context, cancellationToken);

        public Task<string> DigestAsync(ReadOnlyMemory<byte> value, string context, CancellationToken cancellationToken = default) =>
            keys.Protector.DigestAsync(value, context, cancellationToken);

        public Task<bool> NeedsNewKeyAsync(ReadOnlyMemory<byte> protectedValue, CancellationToken cancellationToken = default) =>
            keys.Protector.NeedsNewKeyAsync(protectedValue, cancellationToken);
    }

    /// <summary>A clock the test moves.</summary>
    protected sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
