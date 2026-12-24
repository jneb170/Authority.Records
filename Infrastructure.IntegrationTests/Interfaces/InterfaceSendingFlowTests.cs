using System.Net;
using System.Text;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Interfaces.Sending;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Interfaces.Https;
using Shared.Infrastructure.Interfaces.Simulators;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// Setting up a connection that calls out, and sending on it to the simulated jail (roadmap 1G.0 PR 13, D27, D30): the secret is written and never read back, nothing is looked at that could not
/// leave, and "check the connection" can end a problem and start none.
/// </summary>
public sealed class InterfaceSendingFlowTests : InterfaceDeliveryHarness
{
    private const string Agreed = SendingSetUp.AgreedSecret;
    private const string County = CountyJailConnector.ConnectorKey;

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddInterfaceSimulators();
    }

    private Shared.Infrastructure.Interfaces.Simulators.CountyJail Jail => Provider.GetRequiredService<CountyJailConnector>().Jail;

    private static async Task<string> CodeAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    private Task<InterfaceSendingDto> SetUpOfAsync(InterfaceConnection connection) => Send(new GetInterfaceSendingQuery(connection.Id));

    private Task<InterfaceSendingDto> StoreAsync(InterfaceConnection connection, string secret = Agreed) => Send(new StoreInterfaceSigningSecretCommand(connection.Id, secret));

    private Task<InterfaceCheckDto> CheckAsync(InterfaceConnection connection) => Send(new CheckInterfaceConnectionCommand(connection.Id));

    private async Task<InterfaceSigningSecret?> StoredAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        return await db.InterfaceSigningSecrets.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(s => s.ConnectionId == connection.Id);
    }

    /// <summary>A live connection to the simulated jail with a live rule.</summary>
    private async Task<InterfaceConnection> CountyAsync(bool secret = true)
    {
        var connection = await SendingAsync(County);
        if (secret)
            await StoreSecretAsync(connection);
        return connection;
    }

    [Fact]
    public async Task A_secret_is_stored_encrypted_and_no_answer_history_event_or_audit_row_holds_it()
    {
        var connection = await ConnectionAsync(connectorKey: County);
        Assert.Equal((false, true, null, false, null, null), Parts(await SetUpOfAsync(connection)));
        Assert.Equal([InterfaceSending.SecretNeeded], (await SetUpOfAsync(connection)).Needs);
        Assert.Contains(InterfaceSending.SecretNeeded, (await SetUpOfAsync(connection)).CheckRefusal);

        var answered = await StoreAsync(connection, $"  {Agreed}\n");

        Assert.Equal((false, true, null, true, Now, Now.AddDays(365)), Parts(answered));
        Assert.Empty(answered.Needs);
        Assert.Null(answered.CheckRefusal);
        var stored = (await StoredAsync(connection))!;
        Assert.DoesNotContain(Agreed, Encoding.Latin1.GetString(stored.Protected));
        Assert.Equal(Agreed, Encoding.ASCII.GetString(await FieldKeys.Protector.RevealAsync(stored.Protected, InterfaceSigningSecret.ProtectionContext(connection.Id))));
        // One copied to another connection's row does not open there.
        await Assert.ThrowsAsync<FieldProtectionException>(() => FieldKeys.Protector.RevealAsync(stored.Protected, InterfaceSigningSecret.ProtectionContext(Guid.NewGuid())));

        await using var db = CreateDb();
        var history = await db.InterfaceConnectionChanges.IgnoreQueryFilters().AsNoTracking().Where(c => c.ConnectionId == connection.Id).ToListAsync();
        Assert.Contains(history, h => h.Kind == InterfaceConnectionChangeKinds.SecretStored);
        var texts = history.Select(h => h.Summary)
            .Concat((await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().ToListAsync()).SelectMany(r => new[] { r.Message, r.Payload }))
            .Concat((await db.OutboxMessages.IgnoreQueryFilters().AsNoTracking().ToListAsync()).Select(m => m.Content))
            .Append(new StoreInterfaceSigningSecretCommand(connection.Id, Agreed).ToString()).Append(answered.ToString());
        Assert.All(texts, t => Assert.DoesNotContain(Agreed, t ?? string.Empty));
        Assert.All(Logs.Lines, l => Assert.DoesNotContain(Agreed, l));
        Assert.Contains(await AuditedAsync(connection), m => m.EndsWith(": signing secret stored.", StringComparison.Ordinal));
    }

    /// <summary>What the audit log's rows say of the connection.</summary>
    private async Task<List<string>> AuditedAsync(InterfaceConnection connection)
    {
        await using var db = CreateDb();
        return await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking().Where(r => r.AggregateId == connection.Id).OrderBy(r => r.OccurredOnUtc).Select(r => r.Message).ToListAsync();
    }

    private static (bool, bool, string?, bool, DateTime?, DateTime?) Parts(InterfaceSendingDto s) => (s.CallsOut, s.Signs, s.Address, s.HasSecret, s.SecretStoredUtc, s.SecretEndsUtc);

    [Fact]
    public async Task A_new_secret_takes_the_old_ones_place_for_the_agencys_days_and_changes_the_connections_version()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceKeyLifetimeDays, "30"));
        var connection = await ConnectionAsync(connectorKey: County);
        await StoreAsync(connection);
        var first = (await StoredAsync(connection))!;
        Time.Advance(TimeSpan.FromDays(1));

        await StoreAsync(connection, "Zq8Lr3Vn6Tx1Wc9Kf4Hs7Pb2Md5Jg0Ye");

        var second = (await StoredAsync(connection))!;
        Assert.Equal((1, 2, Now, Now.AddDays(30)), (first.Revision, second.Revision, second.StoredUtc, second.EndsUtc));
        await using var db = CreateDb();
        Assert.Equal(connection.Version + 2, (await db.InterfaceConnections.AsNoTracking().SingleAsync(c => c.Id == connection.Id)).Version);
    }

    [Theory]
    [InlineData("tooshort", "interface.secret.length")]
    [InlineData("kT7wQ2mZ9xR4vB6n L8pJ3hF5dS1gY0cA", "interface.secret.characters")]
    [InlineData("kT7wQ2mZ9xR4vB6nL8pJ3hF5dS1gY0cé", "interface.secret.characters")]
    [InlineData("abababababababababababababababababab", "interface.secret.weak")]
    public async Task A_text_that_could_be_guessed_or_read_two_ways_is_refused_and_not_repeated(string text, string code)
    {
        var connection = await ConnectionAsync(connectorKey: County);

        var refusal = await Assert.ThrowsAsync<DomainException>(() => StoreAsync(connection, text));

        Assert.Equal(code, refusal.Code);
        Assert.DoesNotContain(text, refusal.Message);
        Assert.Null(await StoredAsync(connection));
    }

    [Fact]
    public async Task Only_a_connection_that_signs_takes_a_secret_and_a_real_one_only_where_real_traffic_is_allowed()
    {
        Assert.Equal("interface.secret.connector", await CodeAsync(async () => await StoreAsync(await ConnectionAsync())));
        var real = await ConnectionAsync(connectorKey: JailHttpsConnector.ConnectorKey);
        Assert.Equal("interface.live-traffic-off", await CodeAsync(() => StoreAsync(real)));

        Host.LiveTraffic = true;
        await StoreAsync(real);
        await ChangeAsync(real, c => c.Retire(UserA, Now));
        await Assert.ThrowsAsync<DomainException>(() => StoreAsync(real, "Zq8Lr3Vn6Tx1Wc9Kf4Hs7Pb2Md5Jg0Ye"));
    }

    [Fact]
    public async Task Another_agency_neither_sees_the_set_up_nor_stores_nor_checks_and_each_act_has_its_own_permission()
    {
        var connection = await ConnectionAsync(connectorKey: County);
        ActAs(UserB, AgencyB);
        Assert.Equal("Connection not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => SetUpOfAsync(connection))).Message);
        Assert.Equal("Connection not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => StoreAsync(connection))).Message);
        Assert.Equal("Connection not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => CheckAsync(connection))).Message);

        ActAs(UserA, AgencyA);
        ActWith(Permissions.Agency.Except([Permissions.InterfaceKeys, Permissions.InterfaceConfigure]).ToHashSet());
        await SetUpOfAsync(connection);
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => StoreAsync(connection));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => CheckAsync(connection));
    }

    [Fact]
    public async Task The_address_is_the_platform_operators_and_going_live_waits_for_it_and_for_the_secret()
    {
        Host.LiveTraffic = true;
        var id = await Send(new CreateInterfaceConnectionCommand(JailHttpsConnector.ConnectorKey, "County jail"));
        var connection = await Send(new GetInterfaceConnectionQuery(id));
        await Send(new StartTestingInterfaceConnectionCommand(id, connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(id));
        await Send(new RecordInterfaceAgreementCommand(id, new InterfaceAgreementInput(
            "Example County Sheriff's Office", "TX2270000", InterfaceDestinationKind.Jail, "Pat Records", new DateOnly(2026, 6, 1), null, false, false, false), connection.Version));
        connection = await Send(new GetInterfaceConnectionQuery(id));
        Assert.Equal([InterfaceSending.AddressNeeded, InterfaceSending.SecretNeeded], connection.BeforeLive);
        Assert.Equal("interface.sending.not-ready", await CodeAsync(() => Send(new ActivateInterfaceConnectionCommand(id, connection.Version))));

        Host.Approve(id, "http://jail.example.test/arrests");
        Assert.Contains("it is not an https address", Assert.Single((await Send(new GetInterfaceSendingQuery(id))).Needs, n => n != InterfaceSending.SecretNeeded));
        Host.Approve(id);
        await Send(new StoreInterfaceSigningSecretCommand(id, Agreed));
        var sending = await Send(new GetInterfaceSendingQuery(id));
        Assert.Equal((true, "https://jail.example.test/arrests"), (sending.CallsOut, sending.Address));
        Assert.Empty(sending.Needs);

        connection = await Send(new GetInterfaceConnectionQuery(id));
        Assert.Empty(connection.BeforeLive);
        await Send(new ActivateInterfaceConnectionCommand(id, connection.Version));
        Assert.Equal(InterfaceConnectionStatus.Live, (await Send(new GetInterfaceConnectionQuery(id))).Status);
    }

    [Fact]
    public async Task An_arrest_and_its_correction_reach_the_simulated_jail_signed_while_real_traffic_is_off()
    {
        var connection = await CountyAsync();
        var arrest = await ArrestAsync("AR-26-0701");

        Assert.Equal(1, await DeliverAsync());

        var held = Assert.Single(Jail.Arrests(connection.Id));
        Assert.Contains("AR-26-0701", Encoding.UTF8.GetString(held.Content));
        var line = Assert.Single(await LedgerAsync());
        Assert.Equal((InterfaceLedgerOutcome.Sent, held.MessageId), (line.Outcome, line.MessageId));

        await CorrectAsync(arrest, counts: 3);
        Assert.Equal(1, await DeliverAsync());
        var corrected = Assert.Single(Jail.Arrests(connection.Id));
        Assert.True(corrected.Sequence > held.Sequence);
        Assert.Contains("\"counts\":3", Encoding.UTF8.GetString(corrected.Content));
    }

    [Theory]
    [InlineData(RecordRestrictions.Sealed)]
    [InlineData(RecordRestrictions.HeldForCourtOrder)]
    public async Task A_sealed_or_held_arrest_does_not_reach_the_simulated_jail(RecordRestrictions mark)
    {
        var connection = await CountyAsync();
        await MarkAsync(await ArrestAsync("AR-26-0702"), mark);

        await DeliverAsync();

        Assert.Empty(Jail.Taken(connection.Id));
    }

    /// <summary>The ledger's line is written before a message is handed over, so one that could not leave must never get so far.</summary>
    [Fact]
    public async Task With_no_secret_or_one_that_is_over_or_unreadable_nothing_is_looked_at_and_storing_one_sends_what_waited()
    {
        var connection = await CountyAsync(secret: false);
        var arrest = await ArrestAsync("AR-26-0703");
        Assert.Equal(0, await DeliverAsync());
        Assert.Equal([InterfaceSending.SecretNeeded], (await DeliveriesAsync(connection)).Needs);

        await StoreSecretAsync(connection);
        Time.Advance(TimeSpan.FromDays(365));
        Assert.Equal(0, await DeliverAsync());
        Assert.Equal([InterfaceSending.SecretIsOver], (await DeliveriesAsync(connection)).Needs);
        Assert.Contains(InterfaceSending.SecretIsOver, (await CheckRefusalAsync(connection)));

        await StoreAsync(connection);
        FieldKeys.LoseDataProtectionKeys();
        Assert.Equal(0, await DeliverAsync());
        Assert.Equal([InterfaceSending.SecretNotReadable], (await DeliveriesAsync(connection)).Needs);
        Assert.Empty(await LedgerAsync());
        Assert.Equal(0, (await StateAsync(connection, arrest))!.Tries);

        await StoreAsync(connection);
        Assert.Equal(1, await DeliverAsync());
        Assert.Single(Jail.Arrests(connection.Id));
        Assert.Empty((await DeliveriesAsync(connection)).Needs);
    }

    /// <summary>
    /// What a stopped connection holds up is nobody's to count (rulings/1G.0.md, 23 December 2026): the count would fall as the connection starts again, and a reader who may
    /// not know of court orders would see it fall for a record that then is not in the ledger.
    /// </summary>
    [Fact]
    public async Task What_waits_for_a_new_secret_is_not_counted_and_the_alert_says_what_is_lacking_whether_or_not_anything_waits()
    {
        var connection = await CountyAsync();
        var ended = Now.AddDays(365);
        Time.Advance(TimeSpan.FromDays(366));
        var before = await ToldAsync();
        var problem = Assert.Single(before.Alert);
        Assert.Equal((connection.Id, 0, ended, ended), (problem.ConnectionId, problem.SendLate, problem.SinceUtc, problem.LatestUtc));
        Assert.Equal([InterfaceSending.SecretIsOver], problem.SendNeeds);
        // Nor is anything made due behind it, where it would wait unseen.
        Assert.Contains(InterfaceSending.SecretIsOver, before.Deliveries.SendAgainRefusal);
        Assert.Equal("interface.send-again.connection", await CodeAsync(() => Send(new SendInterfaceFailuresAgainCommand(connection.Id, InterfaceFailureCause.RecordRefused, "any"))));

        await MarkAsync(await ArrestAsync("AR-26-0708"), RecordRestrictions.HeldForCourtOrder);
        Time.Advance(TimeSpan.FromHours(5));
        Assert.Equivalent(before, await ToldAsync(), strict: true);

        // Stored again: until the alert's minutes have gone by it is not late, whether the worker has been or not.
        await StoreAsync(connection);
        var after = await ToldAsync();
        Assert.Empty(after.Alert);
        Assert.Equal((0, 0), (after.Deliveries.Late, after.Deliveries.Needs.Count));
        await DeliverAsync();
        Assert.Equivalent(after, await ToldAsync(), strict: true);
        Assert.Empty(Jail.Taken(connection.Id));

        // What a reader is told who carries no orders out and does not read the register.
        async Task<(InterfaceDeliveryDto Deliveries, IReadOnlyList<InterfaceProblemDto> Alert)> ToldAsync()
        {
            ActWith(new HashSet<string> { Permissions.InterfaceRead });
            var told = (await DeliveriesAsync(connection), (await Send(new GetInterfaceAlertQuery())).Problems);
            ActWith(null);
            return told;
        }
    }

    [Fact]
    public async Task Real_traffic_turned_off_under_a_live_connection_stops_it_and_is_told_as_what_it_lacks()
    {
        Host.LiveTraffic = true;
        var connection = await SendingAsync(RealJail);
        await ArrestAsync("AR-26-0709");
        Host.LiveTraffic = false;

        Assert.Equal(0, await DeliverAsync(TimeSpan.FromHours(5)));

        var told = await DeliveriesAsync(connection);
        Assert.Equal((0, InterfaceSending.TrafficNeeded), (told.Late, Assert.Single(told.Needs)));
        var problem = Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems);
        Assert.Equal((0, InterfaceSending.TrafficNeeded), (problem.SendLate, Assert.Single(problem.SendNeeds)));
        Assert.Equal([InterfaceSending.TrafficNeeded], (await SetUpOfAsync(connection)).Needs); // and on the connection's own page
        Assert.Empty(await LedgerAsync());
    }

    /// <summary>
    /// An approved address, and real traffic, are the host's configuration, so the server starts anew with them. What waited goes in its first moments: told as late until then, the
    /// count would say how many were looked at, and the ledger how many went.
    /// </summary>
    [Fact]
    public async Task What_waited_through_a_stop_of_the_server_is_not_told_as_late_before_the_worker_has_had_its_time()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "15"));
        Host.LiveTraffic = true;
        var connection = await SendingAsync(RealJail);
        Host.ApprovedAddresses.Clear();
        await ArrestAsync("AR-26-0710");
        await MarkAsync(await ArrestAsync("AR-26-0711", last: "Held"), RecordRestrictions.HeldForCourtOrder);
        Time.Advance(TimeSpan.FromHours(5));

        Host.Approve(connection.Id);
        await StartAndStopAsync();

        Time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal((0, 0), await LateAsync(connection));
        // One that still nobody looks at by then is a worker that does not work: that is told.
        Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((2, 2), await LateAsync(connection));
    }

    /// <summary>What a standing reason held up goes in the first moments after it: told as late before that, the count would tell of the one that is held back.</summary>
    [Theory]
    [InlineData("the module off")]
    [InlineData("the agency inactive")]
    [InlineData("the check after a restore")]
    public async Task What_a_standing_reason_held_up_is_not_told_as_late_before_the_worker_has_had_its_time(string reason)
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceNoAnswerAlertMinutes, "15"));
        var connection = await CountyAsync();
        Allow(false);
        await ArrestAsync("AR-26-0712");
        await MarkAsync(await ArrestAsync("AR-26-0713", last: "Held"), RecordRestrictions.HeldForCourtOrder);
        Assert.Equal(0, await DeliverAsync(TimeSpan.FromHours(5))); // the worker comes by and passes it over

        Allow(true);
        Time.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal((0, 0), await LateAsync(connection));
        Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((2, 2), await LateAsync(connection)); // nobody came since

        await DeliverAsync();
        Assert.Equal((0, 0), await LateAsync(connection));
        Assert.Single(Jail.Arrests(connection.Id));

        void Allow(bool on)
        {
            switch (reason)
            {
                case "the module off":
                    SwitchInterfaces(on);
                    break;
                case "the agency inactive":
                    SetAgencyActive(on);
                    break;
                default:
                    Restored.Set(NothingCameBack with { Damaged = on ? 0 : 1 });
                    break;
            }
        }
    }

    /// <summary>What the server lacks came with its start, so an alert dismissed before that is news again.</summary>
    [Fact]
    public async Task What_the_server_lacks_is_told_since_it_started_or_the_connection_last_changed()
    {
        Host.LiveTraffic = true;
        var connection = await SendingAsync(RealJail);
        var changed = Now;
        Host.ApprovedAddresses.Clear();
        Assert.Equal((changed, changed), await SinceAsync());

        Time.Advance(TimeSpan.FromDays(2));
        var started = Now;
        await StartAndStopAsync();
        Assert.Equal((started, started), await SinceAsync());

        Time.Advance(TimeSpan.FromDays(1));
        await ElsewhereAsync(() => ChangeAsync(connection, c => c.Rename("Another name", UserA, Now)));
        Assert.Equal((Now, Now), await SinceAsync());

        async Task<(DateTime, DateTime)> SinceAsync()
        {
            var problem = Assert.Single((await Send(new GetInterfaceAlertQuery())).Problems);
            Assert.NotEmpty(problem.SendNeeds);
            return (problem.SinceUtc, problem.LatestUtc);
        }
    }

    /// <summary>A worker that starts as with its server and sends nothing.</summary>
    private async Task StartAndStopAsync()
    {
        using var worker = Deliverer(new OutboundDeliveryWorkerOptions { PollInterval = TimeSpan.FromDays(1), Quiet = TimeSpan.FromDays(1), LongestQuietWait = TimeSpan.FromDays(1) });
        await worker.StartAsync(CancellationToken.None);
        await worker.StopAsync(CancellationToken.None);
    }

    /// <summary>How many are late by the Messages page, and by the alert.</summary>
    private async Task<(int, int)> LateAsync(InterfaceConnection connection) =>
        ((await DeliveriesAsync(connection)).Late, (await Send(new GetInterfaceAlertQuery())).Problems.SingleOrDefault(p => p.ConnectionId == connection.Id)?.SendLate ?? 0);

    private async Task<InterfaceDeliveryDto> DeliveriesAsync(InterfaceConnection connection) =>
        Assert.Single((await Send(new GetInterfaceDeliveriesQuery())).Connections, c => c.ConnectionId == connection.Id);

    private async Task<string> CheckRefusalAsync(InterfaceConnection connection)
    {
        var refusal = await Assert.ThrowsAsync<DomainException>(() => CheckAsync(connection));
        Assert.Equal("interface.check", refusal.Code);
        return refusal.Message;
    }

    [Fact]
    public async Task With_the_approved_address_taken_away_nothing_is_looked_at()
    {
        Host.LiveTraffic = true;
        var connection = await SendingAsync(RealJail);
        Host.ApprovedAddresses.Clear();
        await ArrestAsync("AR-26-0704");

        Assert.Equal(0, await DeliverAsync());

        Assert.Empty(await LedgerAsync());
        Assert.Equal([InterfaceSending.AddressNeeded], (await DeliveriesAsync(connection)).Needs);
    }

    [Fact]
    public async Task The_connector_is_given_the_address_and_the_secret_of_its_own_connection()
    {
        Host.LiveTraffic = true;
        var (one, two) = (await SendingAsync(RealJail), await SendingAsync(RealJail));
        Host.Approve(two.Id, "https://other.example.test/in");
        await ArrestAsync("AR-26-0705");

        await DeliverAsync();

        Assert.Equal(["https://jail.example.test/arrests", "https://other.example.test/in"], ((InterfaceConnection[])[one, two]).Select(c => GivenTo(c.Id)!.Address!.Url.AbsoluteUri));
        Assert.All((InterfaceConnection[])[one, two], c => Assert.Equal(Agreed, Encoding.ASCII.GetString(GivenTo(c.Id)!.Secret!.Bytes)));
    }

    [Fact]
    public async Task A_check_that_is_answered_ends_a_problem_and_what_waited_goes()
    {
        var connection = await CountyAsync();
        Jail.Answers(connection.Id, false);
        await ArrestAsync("AR-26-0706");
        for (var i = 0; i < 3; i++)
            await DeliverAsync(TimeSpan.FromHours(2));
        Assert.Equal(InterfaceFailureCause.NoAnswer, (await DeliveriesAsync(connection)).Problem!.Cause);

        var silent = await CheckAsync(connection);
        Assert.Equal((false, InterfaceFailureCause.NoAnswer), (silent.Answered, silent.Cause));
        Assert.NotNull((await DeliveriesAsync(connection)).Problem);

        Jail.Answers(connection.Id, true);
        Assert.Equal(new InterfaceCheckDto(true, null, null), await CheckAsync(connection));
        Assert.Null((await DeliveriesAsync(connection)).Problem);
        Assert.Empty(Jail.Arrests(connection.Id)); // the check itself carries no record
        Assert.Equal(1, await DeliverAsync(TimeSpan.Zero));
        Assert.Single(Jail.Arrests(connection.Id));
    }

    [Fact]
    public async Task A_check_that_is_refused_starts_no_problem_and_writes_no_line()
    {
        var connection = await CountyAsync();
        for (var i = 0; i < 4; i++)
        {
            Jail.AnswerNext(connection.Id, () => new HttpResponseMessage(HttpStatusCode.Forbidden));
            var refused = await CheckAsync(connection);
            Assert.Equal((false, InterfaceFailureCause.CredentialRefused), (refused.Answered, refused.Cause));
            Assert.Contains("refused our signature", refused.Reason);
        }

        Assert.Null((await DeliveriesAsync(connection)).Problem);
        Assert.Empty(await LedgerAsync());
    }

    /// <summary>CJIS AU-3: a call out of this server says in the audit log which connection made it and what came of it, also when somebody saved the connection while it ran.</summary>
    [Fact]
    public async Task Each_check_is_in_the_audit_log_with_its_connection_and_what_came_of_it()
    {
        var connection = await CountyAsync();
        Jail.AnswerNext(connection.Id, () =>
        {
            ElsewhereAsync(() => ChangeAsync(connection, c => c.Pause(UserA, Now))).GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        });
        Assert.False((await CheckAsync(connection)).Answered);
        Time.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await CheckAsync(connection)).Answered);

        Assert.Equal([$"Interface connection \"{connection.Name}\" checked: the other system refused our credential.",
                $"Interface connection \"{connection.Name}\" checked: the other system answered and took our signature."],
            (await AuditedAsync(connection)).Where(m => m.Contains(" checked: ", StringComparison.Ordinal)));
    }

    /// <summary>The call was made, so the audit log tells of it whatever became of the person who asked or of the call.</summary>
    [Fact]
    public async Task A_check_that_ends_before_an_answer_is_in_the_audit_log_too()
    {
        var connection = await CountyAsync();
        using var left = new CancellationTokenSource();
        Jail.AnswerNext(connection.Id, () =>
        {
            left.Cancel();
            throw new TaskCanceledException();
        });
        using (var scope = Provider.CreateScope())
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                scope.ServiceProvider.GetRequiredService<ISender>().Send(new CheckInterfaceConnectionCommand(connection.Id), left.Token));
        Jail.AnswerNext(connection.Id, () => throw new InvalidOperationException("An error on our side."));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CheckAsync(connection));

        Assert.Equal(Enumerable.Repeat($"Interface connection \"{connection.Name}\" checked: the check ended before an answer was known.", 2),
            (await AuditedAsync(connection)).Where(m => m.Contains(" checked: ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task What_cannot_be_checked_says_why()
    {
        Assert.Contains("does not call another system", await CheckRefusalAsync(await ConnectionAsync()));
        var real = await ConnectionAsync(connectorKey: JailHttpsConnector.ConnectorKey);
        Assert.Contains("does not allow real traffic", await CheckRefusalAsync(real));
        Host.LiveTraffic = true;
        Assert.Contains(InterfaceSending.AddressNeeded, await CheckRefusalAsync(real));
        await ChangeAsync(real, c => c.Retire(UserA, Now));
        Assert.Contains("retired", await CheckRefusalAsync(real));
    }

    [Theory]
    [InlineData(20, 1201)] // as long as it asked for
    [InlineData(600, 3601)] // but never past the engine's own longest wait
    public async Task The_other_systems_word_on_how_long_to_wait_is_heeded(int minutes, int seconds)
    {
        var connection = await CountyAsync();
        await ArrestAsync("AR-26-0707");
        Jail.AnswerNext(connection.Id, () =>
        {
            var busy = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(minutes));
            return busy;
        });
        await DeliverAsync();
        Assert.Empty(Jail.Arrests(connection.Id));

        await DeliverAsync(TimeSpan.FromSeconds(seconds - 10));
        Assert.Empty(Jail.Arrests(connection.Id));
        await DeliverAsync(TimeSpan.FromSeconds(10));
        Assert.Single(Jail.Arrests(connection.Id));
    }

    [Fact]
    public async Task Retiring_a_connection_deletes_its_secret()
    {
        var connection = await ConnectionAsync(connectorKey: County);
        await StoreAsync(connection);
        var now = await Send(new GetInterfaceConnectionQuery(connection.Id));

        await Send(new RetireInterfaceConnectionCommand(connection.Id, now.Version));

        Assert.Null(await StoredAsync(connection));
        var sending = await SetUpOfAsync(connection);
        Assert.False(sending.HasSecret);
        Assert.Empty(sending.Needs);
        Assert.Equal("The connection is retired.", sending.CheckRefusal);
    }

    [Fact]
    public async Task A_secret_that_ends_soon_is_told_of_on_the_connections_list()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceKeyLifetimeDays, "60"));
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: County);
        await StoreAsync(connection);
        var ends = Now.AddDays(60);
        async Task<DateTime?> ToldAsync() => Assert.Single(await Send(new GetInterfaceActivityQuery()), a => a.ConnectionId == connection.Id).SecretEndsUtc;

        Assert.Null(await ToldAsync());
        Time.Advance(TimeSpan.FromDays(30));
        Assert.Equal(ends, await ToldAsync());
        Time.Advance(TimeSpan.FromDays(40));
        Assert.Equal(ends, await ToldAsync()); // over, and still told of
        await ChangeAsync(connection, c => c.Retire(UserA, Now));
        Assert.Null(await ToldAsync());
    }
}
