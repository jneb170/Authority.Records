using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// A system's message past the door (roadmap 1G.0 PR 11): what is decided from the connection as it stands now, since the key was
/// checked a moment before. The routes are at the real host, in <c>SystemsMessageTests</c>.
/// </summary>
public sealed class ReceiveInterfaceMessageTests : InterfaceKeyHarness
{
    /// <summary>A state's connector that receives (D6).</summary>
    private static readonly InterfaceConnectorDescriptor OklahomaCad = RealCad with { Key = "test-oklahoma-cad", State = "OK" };

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IInterfaceConnector>(new Declared(OklahomaCad));
    }

    /// <summary>A call let in with a key of <paramref name="mode"/>, whose connection has been in <paramref name="status"/> since.</summary>
    private async Task<InterfaceCall> CallAsync(
        InterfaceConnectionStatus status, InterfaceKeyMode mode, Guid? agency = null, string connectorKey = LoopbackConnector.ConnectorKey)
    {
        var connection = await ConnectionAsync(status == InterfaceConnectionStatus.Setup ? status : InterfaceConnectionStatus.Test, agency, connectorKey);
        var secret = InterfaceKeySecret.New(mode);
        InterfaceKey key;
        await using (var db = CreateDb())
        {
            var stored = await db.InterfaceConnections.IgnoreQueryFilters().SingleAsync(c => c.Id == connection.Id);
            key = stored.MakeKey([], mode, secret.Identifier, secret.SecretHash, secret.LastFour, null, 365, UserA, Now);
            db.InterfaceKeys.Add(key);
            await db.SaveChangesAsync();
        }
        if (status is InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Paused)
            await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false, false, false, UserA,
                DateOnly.FromDateTime(Now), Now)));
        if (status == InterfaceConnectionStatus.Paused)
            await ChangeAsync(connection, c => c.Pause(UserA, Now));
        if (status == InterfaceConnectionStatus.Retired)
            await ChangeAsync(connection, c => c.Retire(UserA, Now));
        return new InterfaceCall(JurisdictionId, connection.AgencyId, connection.Id, key.Id, key.Identifier, mode, key.ExpiresUtc);
    }

    private async Task<InterfaceMessageReceiptDto> HandInAsync(InterfaceCall call, string? sourceId = null, string type = "loopback-test-in", string content = "Hello")
    {
        using var scope = Provider.CreateScope();
        var sp = scope.ServiceProvider;
        return await new ReceiveInterfaceMessageHandler(
                sp.GetRequiredService<IApplicationDbContext>(), new Caller(call), sp.GetRequiredService<IInterfaceConnectorRegistry>(),
                sp.GetRequiredService<IFieldProtector>(), sp.GetRequiredService<IAgencyModules>(), sp.GetRequiredService<IAgencyDirectory>(), Time)
            .Handle(new ReceiveInterfaceMessageCommand(type, sourceId, Encoding.UTF8.GetBytes(content)), CancellationToken.None);
    }

    private async Task<string> RefusalAsync(InterfaceCall call, string type = "loopback-test-in")
    {
        var refused = await Assert.ThrowsAsync<InterfaceCallRefusedException>(() => HandInAsync(call, type: type));
        await using var db = CreateDb();
        Assert.False(await db.InterfaceMessages.IgnoreQueryFilters().AnyAsync());
        return refused.Code;
    }

    [Theory]
    [InlineData(InterfaceConnectionStatus.Test, InterfaceKeyMode.Live)]
    [InlineData(InterfaceConnectionStatus.Live, InterfaceKeyMode.Test)] // it went live as the test message came in
    [InlineData(InterfaceConnectionStatus.Paused, InterfaceKeyMode.Test)]
    [InlineData(InterfaceConnectionStatus.Setup, InterfaceKeyMode.Test)]
    [InlineData(InterfaceConnectionStatus.Retired, InterfaceKeyMode.Live)]
    public async Task A_key_whose_mode_is_no_longer_the_connections_is_refused_as_any_dead_key(InterfaceConnectionStatus status, InterfaceKeyMode mode) =>
        Assert.Equal("key-invalid", await RefusalAsync(await CallAsync(status, mode)));

    /// <summary>A message can take half a minute to arrive, and what the door asked is asked again once it has.</summary>
    [Fact]
    public async Task A_key_stopped_while_its_message_was_arriving_lets_nothing_in()
    {
        var call = await CallAsync(InterfaceConnectionStatus.Live, InterfaceKeyMode.Live);

        InterfacesOff.Add(AgencyA);
        Assert.Equal("key-invalid", await RefusalAsync(call));
        InterfacesOff.Clear();
        SetAgencyActive(AgencyA, false);
        Assert.Equal("key-invalid", await RefusalAsync(call));
        SetAgencyActive(AgencyA, true);
        Assert.Equal("key-invalid", await RefusalAsync(call with { KeyId = Guid.NewGuid() }));

        await Send(new RevokeInterfaceKeyCommand(call.ConnectionId, call.KeyId));
        Assert.Equal("key-invalid", await RefusalAsync(call));
    }

    [Theory]
    [InlineData(InterfaceConnectionStatus.Test, InterfaceKeyMode.Test, true)]
    [InlineData(InterfaceConnectionStatus.Live, InterfaceKeyMode.Live, false)]
    public async Task A_message_takes_its_mode_and_who_handed_it_in_from_the_key(InterfaceConnectionStatus status, InterfaceKeyMode mode, bool test)
    {
        var call = await CallAsync(status, mode);

        var receipt = await HandInAsync(call, "S-1");
        Time.Advance(TimeSpan.FromMinutes(5));
        var again = await HandInAsync(call, "S-1");

        var message = await MessageAsync(receipt.Id);
        Assert.Equal((test, call.KeyId, (Guid?)null, call.AgencyId), (message.TestMode, message.ReceivedByKeyId, message.ReceivedByUserId, message.AgencyId));
        Assert.Equal((mode, false), (receipt.Mode, receipt.AlreadyReceived));
        Assert.Equal(receipt with { AlreadyReceived = true }, again);
    }

    [Fact]
    public async Task A_paused_connection_says_so_and_a_type_it_never_takes_first()
    {
        var call = await CallAsync(InterfaceConnectionStatus.Paused, InterfaceKeyMode.Live);
        Assert.Equal("connection-paused", await RefusalAsync(call));
        Assert.Equal("message-type-not-allowed", await RefusalAsync(call, "loopback-test")); // the loopback's own message out
        Assert.Equal("message-type-not-allowed", await RefusalAsync(call, "call-for-service"));
    }

    [Fact]
    public async Task A_connector_of_another_state_than_the_agencys_takes_nothing()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var call = await CallAsync(InterfaceConnectionStatus.Test, InterfaceKeyMode.Test, connectorKey: OklahomaCad.Key);
        Assert.Equal(["loopback-test-in"], (await PingAsync(call)).MessageTypes.Select(t => t.Key));

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "TX"));

        Assert.Equal("message-type-not-allowed", await RefusalAsync(call));
        var ping = await PingAsync(call);
        Assert.Empty(ping.MessageTypes);
        Assert.False(ping.Receiving);
    }

    [Fact]
    public async Task Another_agencys_connection_is_never_found_whatever_the_call_names()
    {
        var theirs = await CallAsync(InterfaceConnectionStatus.Test, InterfaceKeyMode.Test, AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => HandInAsync(theirs));
        await Assert.ThrowsAsync<InvalidOperationException>(() => HandInAsync(theirs with { AgencyId = AgencyA }));
    }

    /// <summary>A new outcome or cause has words for the other side before it can be stored.</summary>
    [Fact]
    public void Every_outcome_and_cause_has_a_state_the_sender_can_read()
    {
        Assert.All(Enum.GetValues<InterfaceMessageOutcome>(), o => Assert.True(Enum.IsDefined(GetReceivedMessageStatusHandler.StatusOf(o))));
        Assert.Equal(InterfaceReceivedMessageStatus.Stored, GetReceivedMessageStatusHandler.StatusOf(InterfaceMessageOutcome.Suggested));
        Assert.All(new[] { InterfaceHeldCause.NoMapping, InterfaceHeldCause.ConnectorCannotRead, InterfaceHeldCause.ConnectionRetired, InterfaceHeldCause.ContentGone, InterfaceHeldCause.NotApplied },
            c => Assert.Equal(InterfaceReceivedMessageProblem.AgencySetup, GetReceivedMessageStatusHandler.ProblemOf(c)));
    }

    private async Task<InterfacePingDto> PingAsync(InterfaceCall call)
    {
        using var scope = Provider.CreateScope();
        var sp = scope.ServiceProvider;
        return await new PingInterfaceHandler(sp.GetRequiredService<IApplicationDbContext>(), new Caller(call),
            sp.GetRequiredService<IInterfaceConnectorRegistry>(), Time).Handle(new PingInterfaceQuery(), CancellationToken.None);
    }

    private sealed class Caller(InterfaceCall call) : IInterfaceCaller
    {
        public InterfaceCall? Call => call;
    }

    private sealed class Declared(InterfaceConnectorDescriptor descriptor) : IInterfaceConnector
    {
        public InterfaceConnectorDescriptor Descriptor => descriptor;
    }
}
