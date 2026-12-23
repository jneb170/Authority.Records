using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces;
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
    private static readonly InterfaceConnectorDescriptor OklahomaCad = RealCad with { Key = "test-oklahoma-cad", State = "OK", ReachesRealSystem = false };

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IInterfaceConnector>(new Declared(OklahomaCad));
    }

    private InterfaceCall Call(InterfaceConnection connection, InterfaceKeyMode mode, Guid? agency = null) =>
        new(JurisdictionId, agency ?? connection.AgencyId, connection.Id, Guid.NewGuid(), "0123456789abcdef", mode, Now.AddDays(1));

    private async Task<InterfaceMessageReceiptDto> HandInAsync(InterfaceCall call, string? sourceId = null, string type = "loopback-test-in", string content = "Hello")
    {
        using var scope = Provider.CreateScope();
        var sp = scope.ServiceProvider;
        return await new ReceiveInterfaceMessageHandler(
                sp.GetRequiredService<IApplicationDbContext>(), new Caller(call), sp.GetRequiredService<IInterfaceConnectorRegistry>(),
                sp.GetRequiredService<IFieldProtector>(), Time)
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
        Assert.Equal("key-invalid", await RefusalAsync(Call(await ConnectionAsync(status), mode)));

    [Theory]
    [InlineData(InterfaceConnectionStatus.Test, InterfaceKeyMode.Test, true)]
    [InlineData(InterfaceConnectionStatus.Live, InterfaceKeyMode.Live, false)]
    public async Task A_message_takes_its_mode_and_who_handed_it_in_from_the_key(InterfaceConnectionStatus status, InterfaceKeyMode mode, bool test)
    {
        var call = Call(await ConnectionAsync(status), mode);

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
        var call = Call(await ConnectionAsync(InterfaceConnectionStatus.Paused), InterfaceKeyMode.Live);
        Assert.Equal("connection-paused", await RefusalAsync(call));
        Assert.Equal("message-type-not-allowed", await RefusalAsync(call, "loopback-test")); // the loopback's own message out
        Assert.Equal("message-type-not-allowed", await RefusalAsync(call, "call-for-service"));
    }

    [Fact]
    public async Task A_connector_of_another_state_than_the_agencys_takes_nothing()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        var call = Call(await ConnectionAsync(InterfaceConnectionStatus.Test, connectorKey: OklahomaCad.Key), InterfaceKeyMode.Test);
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
        var theirs = await ConnectionAsync(agencyId: AgencyB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => HandInAsync(Call(theirs, InterfaceKeyMode.Test)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => HandInAsync(Call(theirs, InterfaceKeyMode.Test, AgencyA)));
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
