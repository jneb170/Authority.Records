using Infrastructure.IntegrationTests.MasterIndices;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The connection's requests through the real pipeline on SQLite (roadmap 1G.0 PR 1): made in set-up, to test, live only
/// by its own act and under the host's switch (D5), the agreement (D3) and the second-person rule (D35); a state's connector
/// only for that state (D6); another agency's connection never found; a stale version refused; and its history saved with it.
/// </summary>
public sealed class InterfaceConnectionFlowTests : MasterIndexHarness
{
    private readonly InterfaceHostOptions _host = new();
    private readonly TestFieldKeys _keys = new();
    private readonly MovableClock _clock = new(new DateTimeOffset(2026, 12, 21, 18, 0, 0, TimeSpan.Zero));

    /// <summary>A connector to another party's real system, as PR 6's jail connector will be: it needs the agreement.</summary>
    private static readonly InterfaceConnectorDescriptor RealJail = LoopbackConnector.Declared with
    {
        Key = "test-jail",
        Name = "Test jail",
        SystemKind = InterfaceSystemKind.Jail,
        Transport = InterfaceTransport.HttpsOut,
        DestinationKind = InterfaceDestinationKind.Jail,
        ReachesRealSystem = true,
        NeedsAgreement = true,
        SignsRequests = true,
    };

    /// <summary>A state's connector, for another state than the agency's (D6).</summary>
    private static readonly InterfaceConnectorDescriptor OklahomaOnly = LoopbackConnector.Declared with
    {
        Key = "test-oklahoma",
        Name = "Oklahoma only",
        State = "OK",
    };

    /// <summary>A state's connector to another party's real system (D6 and D3 together).</summary>
    private static readonly InterfaceConnectorDescriptor OklahomaJail = RealJail with { Key = "test-oklahoma-jail", Name = "Oklahoma jail", State = "OK" };

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TimeProvider>(_clock);
        services.AddSingleton<IOptions<InterfaceHostOptions>>(Options.Create(_host));
        services.AddInterfaceConnectors();
        services.AddSingleton<IFieldProtector>(_keys.Protector);
        services.AddSingleton<IInterfaceConnector>(new DeclaredOnly(RealJail));
        services.AddSingleton<IInterfaceConnector>(new DeclaredOnly(OklahomaOnly));
        services.AddSingleton<IInterfaceConnector>(new DeclaredOnly(OklahomaJail));
    }

    public InterfaceConnectionFlowTests()
    {
        UserNames[UserA] = "Avery Admin";
        UserNames[UserB] = "Blake Admin";
    }

    private async Task<InterfaceConnectionDto> CreateAsync(string connector = LoopbackConnector.ConnectorKey, string name = "Test bench")
    {
        var id = await Send(new CreateInterfaceConnectionCommand(connector, name));
        return await Send(new GetInterfaceConnectionQuery(id));
    }

    private async Task<InterfaceConnectionDto> InTestAsync(string connector = LoopbackConnector.ConnectorKey)
    {
        var connection = await CreateAsync(connector);
        await Send(new StartTestingInterfaceConnectionCommand(connection.Id, connection.Version));
        if (connector is "test-jail" or "test-oklahoma-jail")
            await MayCallAsync(connection.Id);
        return await Send(new GetInterfaceConnectionQuery(connection.Id));
    }

    /// <summary>The address and the secret that a connection which calls out needs before it goes live (PR 13).</summary>
    private async Task MayCallAsync(Guid connectionId)
    {
        _host.Approve(connectionId);
        await using var db = CreateDb();
        await SendingSetUp.StoreSecretAsync(db, _keys.Protector, connectionId, UserA, _clock.GetUtcNow().UtcDateTime);
    }

    private static InterfaceAgreementInput Agreement(DateOnly? signed = null, DateOnly? review = null) => new(
        "Example County Sheriff's Office", "TX2270000", InterfaceDestinationKind.Jail, "Pat Records",
        signed ?? new DateOnly(2026, 6, 1), review, VendorCloud: false, SecurityAddendumSigned: false, NoOtherUseOfData: false);

    [Fact]
    public async Task The_connectors_offered_are_those_of_any_state_and_the_agencys_own()
    {
        var connectors = await Send(new GetInterfaceConnectorsQuery());

        Assert.Equal([LoopbackConnector.ConnectorKey, TestFileConnector.ConnectorKey, CadFileImportConnector.ConnectorKey, CadHttpsConnector.ConnectorKey, JailHttpsConnector.ConnectorKey, "test-jail"],
            connectors.Select(c => c.Key));
        var loopback = connectors[0];
        Assert.True(loopback.CanGoLive);
        Assert.False(loopback.NeedsAgreement);
        Assert.Equal("The agency's own system", loopback.DestinationKindLabel);
        Assert.True(connectors[2].CanGoLive); // the agency uploads its own file: nothing reaches another system (D3)
        Assert.False(connectors[3].CanGoLive); // a real system, while the host allows no real traffic (D5)
        Assert.False(connectors[4].CanGoLive);
        Assert.Equal([true, false, false, true, true, true], connectors.Select(c => c.TakesKeys)); // whose set-up has a step for a key
        Assert.Equal([true, false, false, true, false, false], connectors.Select(c => c.NeedsKey)); // and whose cannot do without one (PR 13b)
        Assert.Equal([false, false, false, false, true, true], connectors.Select(c => c.SignsRequests)); // and whose has one for a signing secret

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        Assert.Contains("test-oklahoma", (await Send(new GetInterfaceConnectorsQuery())).Select(c => c.Key));
    }

    [Fact]
    public async Task A_state_connector_cannot_be_used_by_another_states_agency()
    {
        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new CreateInterfaceConnectionCommand("test-oklahoma", "Not ours")));
        Assert.Equal("interface.connector.unavailable", refusal.Code);
        await Assert.ThrowsAsync<DomainException>(() => Send(new CreateInterfaceConnectionCommand("no-such-connector", "Nothing")));

        await using var db = CreateDb();
        Assert.False(await db.InterfaceConnections.AnyAsync());
    }

    [Fact]
    public async Task A_connection_is_made_in_set_up_and_its_history_is_saved_with_it()
    {
        var connection = await CreateAsync(name: "  Test bench  ");

        Assert.Equal("Test bench", connection.Name);
        Assert.Equal(InterfaceConnectionStatus.Setup, connection.Status);
        Assert.Equal("Set-up", connection.StatusLabel);
        Assert.True(connection.ConnectorAvailable);
        Assert.Equal(["start testing it"], connection.BeforeLive);
        Assert.Empty(connection.AgreementMissing); // the loopback needs none (D3)

        await Send(new RenameInterfaceConnectionCommand(connection.Id, "Bench", connection.Version));
        ActAs(UserB, AgencyA);
        var renamed = await Send(new GetInterfaceConnectionQuery(connection.Id));
        await Send(new StartTestingInterfaceConnectionCommand(connection.Id, renamed.Version));

        var history = await Send(new GetInterfaceConnectionHistoryQuery(connection.Id));
        Assert.Equal(
            [
                (InterfaceConnectionChangeKinds.StatusChanged, "Blake Admin"),
                (InterfaceConnectionChangeKinds.Renamed, "Avery Admin"),
                (InterfaceConnectionChangeKinds.Created, "Avery Admin"),
            ],
            history.Select(h => (h.Kind, h.ChangedBy)));
        await using var db = CreateDb();
        Assert.Equal(3, await db.InterfaceConnectionChanges.CountAsync(c => c.ConnectionId == connection.Id && c.AgencyId == AgencyA));
    }

    [Fact]
    public async Task The_history_names_a_user_no_longer_known_as_a_former_user()
    {
        var connection = await CreateAsync();
        UserNames.Remove(UserA);

        var change = Assert.Single(await Send(new GetInterfaceConnectionHistoryQuery(connection.Id)));

        Assert.Equal("A former user", change.ChangedBy);
    }

    [Fact]
    public async Task Another_agencys_connection_is_never_found()
    {
        var connection = await CreateAsync();
        ActAs(UserB, AgencyB);

        foreach (var request in new Func<Task>[]
        {
            () => Send(new GetInterfaceConnectionQuery(connection.Id)),
            () => Send(new GetInterfaceConnectionHistoryQuery(connection.Id)),
            () => Send(new RenameInterfaceConnectionCommand(connection.Id, "Taken", connection.Version)),
            () => Send(new RetireInterfaceConnectionCommand(connection.Id, connection.Version)),
        })
        {
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(request);
            Assert.Equal("Connection not found.", refusal.Message);
        }
        Assert.Empty(await Send(new GetInterfaceConnectionsQuery(IncludeRetired: true)));
    }

    [Fact]
    public async Task A_change_from_a_stale_version_is_refused()
    {
        var connection = await CreateAsync();
        await Send(new RenameInterfaceConnectionCommand(connection.Id, "Bench", connection.Version));

        var refusal = await Assert.ThrowsAsync<RecordVersionConflictException>(
            () => Send(new StartTestingInterfaceConnectionCommand(connection.Id, connection.Version)));

        Assert.Equal(RecordVersionConflictException.ConflictCode, refusal.Code);
        Assert.Equal(InterfaceConnectionStatus.Setup, (await Send(new GetInterfaceConnectionQuery(connection.Id))).Status);
    }

    [Fact]
    public async Task Two_changes_to_one_connection_at_once_are_a_conflict_to_read_again_and_retry()
    {
        // Both passed the version check: the second's history row takes the version the first's took. The history index
        // answers before the row version does, and the context turns it into the same conflict (a 409, not a 500).
        var connection = await CreateAsync();
        var at = _clock.GetUtcNow().UtcDateTime;
        await using var first = CreateDb();
        await using var second = CreateDb();
        var a = await first.InterfaceConnections.SingleAsync(c => c.Id == connection.Id);
        var b = await second.InterfaceConnections.SingleAsync(c => c.Id == connection.Id);
        a.Rename("First", UserA, at);
        await first.SaveChangesAsync();

        b.Rename("Second", UserB, at);
        var conflict = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());

        Assert.IsType<DbUpdateException>(conflict.InnerException);
        Assert.Equal("First", (await Send(new GetInterfaceConnectionQuery(connection.Id))).Name);
        Assert.Equal(2, (await Send(new GetInterfaceConnectionHistoryQuery(connection.Id))).Count);
    }

    [Fact]
    public async Task The_loopback_goes_live_while_real_traffic_is_off()
    {
        var connection = await InTestAsync();

        await Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version));

        Assert.Equal(InterfaceConnectionStatus.Live, (await Send(new GetInterfaceConnectionQuery(connection.Id))).Status);
    }

    [Fact]
    public async Task A_connector_to_a_real_system_stays_in_test_until_the_host_allows_real_traffic()
    {
        var connection = await InTestAsync("test-jail");
        await Send(new RecordInterfaceAgreementCommand(connection.Id, Agreement(), connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));
        Assert.Equal(["this server must allow real traffic"], connection.BeforeLive);

        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version)));
        Assert.Equal("interface.live-traffic-off", refusal.Code);

        _host.LiveTraffic = true;
        Assert.Empty((await Send(new GetInterfaceConnectionQuery(connection.Id))).BeforeLive);
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version));
        Assert.Equal(InterfaceConnectionStatus.Live, (await Send(new GetInterfaceConnectionQuery(connection.Id))).Status);
    }

    [Fact]
    public async Task Going_live_to_another_party_needs_the_agreement_reviewed_every_three_years()
    {
        _host.LiveTraffic = true;
        var connection = await InTestAsync("test-jail");
        Assert.Contains("the other party's ORI", connection.AgreementMissing);
        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version)));
        Assert.Equal("interface.agreement-missing", refusal.Code);

        // Signed more than three years ago, with no review date given: the default review date has passed.
        await Send(new RecordInterfaceAgreementCommand(connection.Id, Agreement(signed: new DateOnly(2023, 12, 1)), connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));
        Assert.Equal(new DateOnly(2026, 12, 1), connection.Agreement.ReviewDue);
        Assert.True(connection.AgreementReviewIsDue);
        refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version)));
        Assert.Equal("interface.agreement-review-due", refusal.Code);

        await Send(new RecordInterfaceAgreementCommand(connection.Id, Agreement(signed: new DateOnly(2026, 12, 15)), connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));
        Assert.Equal(new DateOnly(2029, 12, 15), connection.Agreement.ReviewDue);
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version));
        Assert.Equal(InterfaceConnectionStatus.Live, (await Send(new GetInterfaceConnectionQuery(connection.Id))).Status);
    }

    [Fact]
    public async Task The_agreements_dates_are_judged_on_the_agencys_date_not_the_servers()
    {
        // 03:00 UTC on 22 December is 21:00 on 21 December in Chicago: the agency is still on the 21st.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.TimeZoneId, "America/Chicago"));
        _host.LiveTraffic = true;
        _clock.Now = new DateTimeOffset(2026, 12, 22, 3, 0, 0, TimeSpan.Zero);
        var connection = await InTestAsync("test-jail");

        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new RecordInterfaceAgreementCommand(
            connection.Id, Agreement(signed: new DateOnly(2026, 12, 22)), connection.Version)));
        Assert.Equal("interface.agreement.signed-on", refusal.Code);

        await Send(new RecordInterfaceAgreementCommand(
            connection.Id, Agreement(signed: new DateOnly(2023, 12, 21), review: new DateOnly(2026, 12, 21)), connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));
        Assert.False(connection.AgreementReviewIsDue);
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));
        Assert.Equal(InterfaceConnectionStatus.Live, connection.Status);
        await Send(new PauseInterfaceConnectionCommand(connection.Id, connection.Version));

        // 01:00 on the 22nd in Chicago: the review date has passed.
        _clock.Now = new DateTimeOffset(2026, 12, 22, 7, 0, 0, TimeSpan.Zero);
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));
        Assert.True(connection.AgreementReviewIsDue);
        refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version)));
        Assert.Equal("interface.agreement-review-due", refusal.Code);
    }

    [Fact]
    public async Task A_live_connections_agreement_stays_complete_but_one_whose_connector_left_the_release_is_not_held_to_it()
    {
        _host.LiveTraffic = true;
        var connection = await InTestAsync("test-jail");
        await Send(new RecordInterfaceAgreementCommand(connection.Id, Agreement(), connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));

        foreach (var incomplete in new[]
                 {
                     Agreement() with { OtherPartyOri = null },
                     Agreement() with { DestinationKind = InterfaceDestinationKind.Prosecutor },
                 })
        {
            var refusal = await Assert.ThrowsAsync<DomainException>(
                () => Send(new RecordInterfaceAgreementCommand(connection.Id, incomplete, connection.Version)));
            Assert.Equal("interface.agreement-missing", refusal.Code);
        }
        Assert.Equal("TX2270000", (await Send(new GetInterfaceConnectionQuery(connection.Id))).Agreement.OtherPartyOri);

        await using (var db = CreateDb())
        {
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"InterfaceConnections\" SET \"ConnectorKey\" = 'withdrawn' WHERE \"Id\" = {0}", connection.Id);
        }
        await Send(new RecordInterfaceAgreementCommand(connection.Id, Agreement() with { OtherPartyOri = null }, connection.Version));
        Assert.Null((await Send(new GetInterfaceConnectionQuery(connection.Id))).Agreement.OtherPartyOri);
    }

    [Fact]
    public async Task Changing_the_agencys_state_is_no_way_round_a_live_connections_complete_agreement()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        _host.LiveTraffic = true;
        var connection = await InTestAsync("test-oklahoma-jail");
        await Send(new RecordInterfaceAgreementCommand(connection.Id, Agreement(), connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(connection.Id));

        // Its connector is no longer offered to the agency (D6), but it is still in the release: the agreement stays complete.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "TX"));
        Assert.False((await Send(new GetInterfaceConnectionQuery(connection.Id))).ConnectorAvailable);
        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new RecordInterfaceAgreementCommand(
            connection.Id, Agreement() with { OtherPartyOri = null }, connection.Version)));
        Assert.Equal("interface.agreement-missing", refusal.Code);
    }

    [Fact]
    public async Task Switching_the_second_person_rule_needs_interface_activate_and_the_others_interface_configure()
    {
        // D35: who may switch the rule off decides who may put a change live alone, so admin.config is not enough.
        ActWith(new HashSet<string> { Permissions.AdminConfig, Permissions.InterfaceRead, Permissions.InterfaceConfigure });
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(
            () => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceSecondPersonActivates, "On")));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceSendTries, "5"));

        ActWith(new HashSet<string> { Permissions.AdminConfig, Permissions.InterfaceRead, Permissions.InterfaceActivate });
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(
            () => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceSendTries, "6")));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceSecondPersonActivates, "On"));
    }

    [Fact]
    public async Task With_the_second_person_rule_on_the_last_editor_cannot_put_a_change_live()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceSecondPersonActivates, "On"));
        var connection = await InTestAsync();
        Assert.True(connection.SecondPersonRequired);

        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version)));
        Assert.Equal("interface.second-person", refusal.Code);

        ActAs(UserB, AgencyA);
        await Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version));
        Assert.Equal(InterfaceConnectionStatus.Live, (await Send(new GetInterfaceConnectionQuery(connection.Id))).Status);
    }

    [Fact]
    public async Task Pausing_retiring_and_the_list()
    {
        var live = await InTestAsync();
        await Send(new ActivateInterfaceConnectionCommand(live.Id, live.Version));
        live = await Send(new GetInterfaceConnectionQuery(live.Id));
        await Send(new PauseInterfaceConnectionCommand(live.Id, live.Version));
        var retired = await CreateAsync(name: "Old bench");
        await Send(new RetireInterfaceConnectionCommand(retired.Id, retired.Version));

        var list = await Send(new GetInterfaceConnectionsQuery());
        Assert.Equal([(live.Id, InterfaceConnectionStatus.Paused)], list.Select(c => (c.Id, c.Status)));
        var all = await Send(new GetInterfaceConnectionsQuery(IncludeRetired: true));
        Assert.Equal([live.Id, retired.Id], all.Select(c => c.Id));

        retired = await Send(new GetInterfaceConnectionQuery(retired.Id));
        Assert.Equal(["it is retired"], retired.BeforeLive);
        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new RenameInterfaceConnectionCommand(retired.Id, "Again", retired.Version)));
        Assert.Equal("interface.connection.retired", refusal.Code);
    }

    [Theory]
    [InlineData(RoleNames.Officer)]
    [InlineData(RoleNames.Records)]
    [InlineData(RoleNames.Supervisor)]
    public async Task Only_the_roles_that_hold_interface_read_see_connections(string role)
    {
        await CreateAsync();
        ActInRole(role);

        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetInterfaceConnectionsQuery()));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new CreateInterfaceConnectionCommand(LoopbackConnector.ConnectorKey, "Mine")));
    }

    [Fact]
    public async Task An_auditor_reads_connections_but_changes_nothing()
    {
        var connection = await CreateAsync();
        ActInRole(RoleNames.Auditor);

        Assert.Single(await Send(new GetInterfaceConnectionsQuery()));
        Assert.Single(await Send(new GetInterfaceConnectionHistoryQuery(connection.Id)));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(
            () => Send(new RenameInterfaceConnectionCommand(connection.Id, "Audited", connection.Version)));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(
            () => Send(new ActivateInterfaceConnectionCommand(connection.Id, connection.Version)));
    }

    [Fact]
    public async Task A_connection_whose_connector_is_gone_cannot_start_testing_but_can_be_retired()
    {
        var connection = await CreateAsync("test-jail");
        await using (var db = CreateDb())
        {
            // As if a later release no longer shipped its connector.
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE \"InterfaceConnections\" SET \"ConnectorKey\" = 'withdrawn' WHERE \"Id\" = {0}", connection.Id);
        }

        var gone = await Send(new GetInterfaceConnectionQuery(connection.Id));
        Assert.False(gone.ConnectorAvailable);
        Assert.Null(gone.Connector);
        Assert.Equal(["its connector is not available to the agency"], gone.BeforeLive);
        var refusal = await Assert.ThrowsAsync<DomainException>(() => Send(new StartTestingInterfaceConnectionCommand(gone.Id, gone.Version)));
        Assert.Equal("interface.connector.unavailable", refusal.Code);

        await Send(new RetireInterfaceConnectionCommand(gone.Id, gone.Version));
        Assert.Equal(InterfaceConnectionStatus.Retired, (await Send(new GetInterfaceConnectionQuery(gone.Id))).Status);
    }

    private sealed class DeclaredOnly(InterfaceConnectorDescriptor descriptor) : IInterfaceConnector
    {
        public InterfaceConnectorDescriptor Descriptor => descriptor;
    }

    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
