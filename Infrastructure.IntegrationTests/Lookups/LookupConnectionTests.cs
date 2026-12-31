using Infrastructure.IntegrationTests.Configurations;
using Infrastructure.IntegrationTests.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Lookups;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Lookups;

namespace Infrastructure.IntegrationTests.Lookups;

/// <summary>The connection must be fit to send, at the ask and again after the lookup is logged (roadmap 1G.1, D33): each thing it takes, taken away, stops the ask both times.</summary>
public sealed class LookupConnectionTests : LookupHarness
{
    private const string Active = "the agency is active", LookupsOn = "the lookups module", InterfacesOn = "the interfaces module", InState = "the connector serves the agency's state",
        Traffic = "the host allows real traffic", Address = "the address is approved", Secret = "the secret", Device = "the device name", Live = "the connection is live";

    public static TheoryData<string> Needs() => [Active, LookupsOn, InterfacesOn, InState, Traffic, Address, Secret, Device, Live];

    [Theory]
    [MemberData(nameof(Needs))]
    public async Task What_a_real_switch_takes_is_looked_at_before_the_ask_is_logged_and_again_before_it_is_handed_over(string what)
    {
        var connection = await SetUpRealAsync();
        await RunAsync();
        Assert.Equal(DeviceName, Assert.Single(RealSwitch.Asked).DeviceName);

        // It goes as the row is saved: the row stands, says that nothing was sent, and nothing was.
        BeforeTheRowIsSaved(() => TakeAwayAsync(what, connection));
        var between = Ask();
        var refused = await Assert.ThrowsAsync<LookupRefusedException>(() => Send(between));
        Assert.Equal((LookupRefusedException.SwitchDownCode, LookupRefusal.NotConnected), (refused.Code, refused.Refusal));
        var row = await RowAsync(between.Id);
        Assert.Equal((LookupOutcome.NotConnected, LookupRefusal.NotConnected, (DateTime?)null), (row.Outcome, row.Refusal, row.HandedOverAtUtc));
        Assert.Null(Hold.Find(between.Id));

        // And with it gone, the next one is refused before it is logged as asked. (A module that is off takes the permission with it as well; the harness gives permissions by hand.)
        var after = Ask();
        Assert.Equal(LookupRefusal.NotConnected, (await Assert.ThrowsAsync<LookupRefusedException>(() => Send(after))).Refusal);
        Assert.True(await RowAsync(after.Id) is { ConnectionId: null, Asked: null, Refusal: LookupRefusal.NotConnected });
        Assert.Single(RealSwitch.Asked);
        Assert.Empty(Switch.Asked);
    }

    [Fact]
    public async Task An_ask_goes_by_the_device_name_its_row_has_or_not_at_all()
    {
        var connection = await SetUpAsync();
        BeforeTheRowIsSaved(() => NameDeviceAsync(connection, "AR.TEST-02"));

        Assert.Equal(LookupRefusal.NotConnected, (await Assert.ThrowsAsync<LookupRefusedException>(() => Send(Ask()))).Refusal);

        Assert.Empty(Switch.Asked);
        await RunAsync();
        Assert.Equal("AR.TEST-02", Assert.Single(Switch.Asked).DeviceName);
    }

    /// <summary>Agency A connected to the switch that is declared as a real one, with all that takes.</summary>
    private async Task<InterfaceConnection> SetUpRealAsync()
    {
        await SetAsync(ConfigurationKeys.AgencyOri, Ori);
        await OperatorAsync(UserA, "TX-A100");
        var connection = await ConnectAsync(connectorKey: RealSwitch.Descriptor.Key);
        Host.LiveTraffic = true;
        Host.Approve(connection.Id);
        await using var db = CreateDb();
        await SendingSetUp.StoreSecretAsync(db, Provider.GetRequiredService<IFieldProtector>(), connection.Id, UserB, Now);
        return connection;
    }

    private async Task TakeAwayAsync(string what, InterfaceConnection connection)
    {
        await using var db = CreateDb();
        switch (what)
        {
            case Active:
                var agencies = ((FixedAgencies)Provider.GetRequiredService<IAgencyDirectory>()).Agencies;
                var at = agencies.FindIndex(a => a.Id == AgencyA);
                agencies[at] = agencies[at] with { IsActive = false };
                break;
            case LookupsOn or InterfacesOn:
                var module = AgencyModule.Create(JurisdictionId, AgencyA, what == LookupsOn ? ModuleCatalog.Lookups : ModuleCatalog.Interfaces);
                module.SetEnabled(false);
                db.AgencyModules.Add(module);
                await db.SaveChangesAsync();
                using (var scope = Provider.CreateScope())
                    scope.ServiceProvider.GetRequiredService<IAgencyModules>().Invalidate(AgencyA);
                break;
            case InState:
                await SetAsync(ConfigurationKeys.AgencyState, "OK");
                break;
            case Traffic:
                Host.LiveTraffic = false;
                break;
            case Address:
                Host.ApprovedAddresses.Clear();
                break;
            case Secret:
                await db.InterfaceSigningSecrets.Where(s => s.ConnectionId == connection.Id).ExecuteDeleteAsync();
                break;
            case Device:
                await NameDeviceAsync(connection, null);
                break;
            case Live:
                (await db.InterfaceConnections.SingleAsync(c => c.Id == connection.Id)).Pause(UserB, Now);
                await db.SaveChangesAsync();
                break;
        }
    }

    private async Task NameDeviceAsync(InterfaceConnection connection, string? name)
    {
        await using var db = CreateDb();
        (await db.InterfaceConnections.SingleAsync(c => c.Id == connection.Id)).NameDevice(name, UserB, Now);
        await db.SaveChangesAsync();
    }

    private void BeforeTheRowIsSaved(Func<Task> elsewhere) => Saves.Meanwhile = async db =>
    {
        if (!db.ChangeTracker.Entries<Lookup>().Any(e => e.State == EntityState.Added))
            return;
        Saves.Meanwhile = null;
        await elsewhere();
    };
}
