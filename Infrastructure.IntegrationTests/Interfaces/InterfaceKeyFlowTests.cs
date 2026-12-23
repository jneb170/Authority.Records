using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Interfaces.Connections;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;
using Shared.Infrastructure.Interfaces.Keys;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// Making, replacing and revoking a connection's keys through the real pipeline (roadmap 1G.0 PR 3, D28, D29): the key in the
/// one answer that made it and nowhere in the database, who may, whose, for which connections, the agency's own lifetime and
/// grace period under the year no setting passes, and the unused key the system disables.
/// </summary>
public sealed class InterfaceKeyFlowTests : InterfaceKeyHarness
{
    private Task<InterfaceKeysDto> KeysAsync(InterfaceConnection connection) => Send(new GetInterfaceKeysQuery(connection.Id));

    private static async Task<string> CodeAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    [Fact]
    public async Task A_key_is_in_the_answer_that_made_it_and_only_its_hash_is_kept()
    {
        var connection = await ConnectionAsync();
        Assert.Equal([InterfaceKeyMode.Test, InterfaceKeyMode.Live], (await KeysAsync(connection)).CanMake);

        var made = await MakeAsync(connection, InterfaceKeyMode.Test, "203.0.113.0/24");

        Assert.Matches("^ar_test_[0-9a-f]{16}_[0-9a-f]{64}$", made.Secret);
        Assert.Equal((made.Secret[8..24], made.Secret[^4..]), (made.Key.Identifier, made.Key.LastFour));
        Assert.Equal((InterfaceKeyState.Working, "Works", "Avery Admin", Now.AddDays(365)), (made.Key.State, made.Key.StateLabel, made.Key.MadeBy, made.Key.ExpiresUtc));
        Assert.DoesNotContain(made.Secret[25..], made.ToString(), StringComparison.Ordinal);

        var keys = await KeysAsync(connection);
        Assert.True(keys.TakesKeys);
        Assert.Equal([InterfaceKeyMode.Live], keys.CanMake);
        Assert.Equivalent(made.Key, Assert.Single(keys.Keys));

        // Nothing in the database holds it: not the key's row, the connection's history, the outbox or the audit trail.
        await using var db = CreateDb();
        var secret = made.Secret[25..];
        var stored = await StoredKeyAsync(made.Key.Id);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(Convert.FromHexString(secret)), stored.SecretHash);
        Assert.DoesNotContain(await db.InterfaceConnectionChanges.IgnoreQueryFilters().Select(c => c.Summary).ToListAsync(), s => s.Contains(secret, StringComparison.Ordinal));
        Assert.DoesNotContain(await db.OutboxMessages.IgnoreQueryFilters().Select(m => m.Content).ToListAsync(), s => s.Contains(secret, StringComparison.Ordinal));
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == connection.Id && a.ActionType == "KeyMade").ToListAsync();
        var row = Assert.Single(audit);
        Assert.Contains(made.Key.Identifier, row.Message, StringComparison.Ordinal);
        Assert.Equal((AgencyA, "Warning"), (row.AgencyId, row.Severity));
        Assert.DoesNotContain(secret, row.Message + row.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(stored.SecretHash), row.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(Logs.Lines, l => l.Contains(secret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Replacing_keeps_the_old_key_for_the_agencys_grace_period_and_its_networks_unless_told()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceKeyGraceHours, "48"));
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.InterfaceKeyLifetimeDays, "30"));
        var connection = await ConnectionAsync();
        var first = await MakeAsync(connection, InterfaceKeyMode.Test, "127.0.113.0/24");
        Assert.Equal(Now.AddDays(30), first.Key.ExpiresUtc);
        await UseAsync(first);

        var second = await Send(new ReplaceInterfaceKeyCommand(connection.Id, first.Key.Id));

        Assert.NotEqual(first.Secret, second.Secret);
        Assert.Equal(["127.0.113.0/24"], second.Key.Networks);
        var keys = (await KeysAsync(connection)).Keys;
        var old = Assert.Single(keys, k => k.Id == first.Key.Id);
        Assert.Equal((InterfaceKeyState.WorkingUntilReplaced, Now.AddHours(48), true, false, true), (old.State, old.StopsUtc, old.Works, old.CanReplace, old.CanRevoke));
        await UseAsync(second);

        var third = await Send(new ReplaceInterfaceKeyCommand(connection.Id, second.Key.Id, []));
        Assert.Empty(third.Key.Networks);
        Assert.Equal([third.Key.Id, second.Key.Id], (await KeysAsync(connection)).Keys.Where(k => k.Works).OrderBy(k => k.StopsUtc is not null).Select(k => k.Id));
        Assert.Equal("interface.key.stopped", await CodeAsync(() => Send(new ReplaceInterfaceKeyCommand(connection.Id, first.Key.Id))));
    }

    private async Task UseAsync(InterfaceKeyMadeDto key)
    {
        var check = await CallAsync(key.Secret);
        await Door.NoteUseAsync(check.Call!, CancellationToken.None);
    }

    [Fact]
    public async Task Revoking_stops_a_key_and_leaves_room_for_the_next()
    {
        var connection = await ConnectionAsync();
        var made = await MakeAsync(connection);

        var revoked = await Send(new RevokeInterfaceKeyCommand(connection.Id, made.Key.Id));

        Assert.Equal((InterfaceKeyState.Revoked, false, Now), (revoked.State, revoked.CanRevoke, revoked.StopsUtc));
        Assert.Equal(InterfaceKeyRefusalReasonOf(revoked), await RefusalAsync(made.Secret));
        Assert.Equal("interface.key.stopped", await CodeAsync(() => Send(new RevokeInterfaceKeyCommand(connection.Id, made.Key.Id))));
        Assert.Equal([InterfaceKeyMode.Test, InterfaceKeyMode.Live], (await KeysAsync(connection)).CanMake);
        await MakeAsync(connection);
    }

    private static InterfaceKeyRefusalReason InterfaceKeyRefusalReasonOf(InterfaceKeyDto key) =>
        Enum.Parse<InterfaceKeyRefusalReason>(key.State.ToString());

    [Fact]
    public async Task A_key_is_made_only_for_a_connection_whose_system_calls_in_and_not_for_a_real_one_while_real_traffic_is_off()
    {
        var sends = await ConnectionAsync(connectorKey: SendsOnly.Key);
        Assert.Equal((false, 0), ((await KeysAsync(sends)).TakesKeys, (await KeysAsync(sends)).CanMake.Count));
        Assert.Equal("interface.key.connector", await CodeAsync(() => MakeAsync(sends)));
        // A file is handed in by a person, whose own permission it takes.
        Assert.Equal("interface.key.connector", await CodeAsync(async () => await MakeAsync(await ConnectionAsync(connectorKey: TestFileConnector.ConnectorKey))));

        var real = await ConnectionAsync(connectorKey: RealCad.Key);
        Assert.Equal((true, 0), ((await KeysAsync(real)).TakesKeys, (await KeysAsync(real)).CanMake.Count));
        Assert.Equal("interface.live-traffic-off", await CodeAsync(() => MakeAsync(real)));

        Host.LiveTraffic = true;
        Assert.Equal(2, (await KeysAsync(real)).CanMake.Count);
        var made = await MakeAsync(real);
        // Switched off again, no new one takes its place, and the one there can still be stopped.
        Assert.Equal((true, "Works", true), Shown(Assert.Single((await KeysAsync(real)).Keys)));
        Host.LiveTraffic = false;
        Assert.Equal((false, "Refused: this server allows no real traffic", false), Shown(Assert.Single((await KeysAsync(real)).Keys)));
        Assert.Equal("interface.live-traffic-off", await CodeAsync(() => Send(new ReplaceInterfaceKeyCommand(real.Id, made.Key.Id))));
        await Send(new RevokeInterfaceKeyCommand(real.Id, made.Key.Id));

        static (bool, string, bool) Shown(InterfaceKeyDto key) => (key.Works, key.StateLabel, key.CanReplace);
    }

    [Fact]
    public async Task The_agency_is_told_a_month_before_its_live_key_ends_and_after_it_has()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        async Task<DateTime?> EndsAsync() =>
            Assert.Single(await Send(new GetInterfaceActivityQuery()), a => a.ConnectionId == connection.Id).KeyEndsUtc;

        Assert.Null(await EndsAsync()); // no key was ever made
        var made = await MakeAsync(connection, InterfaceKeyMode.Live);
        Assert.Null(await EndsAsync());

        // Never used: it ends after ninety days, long before its year is over.
        Time.Advance(TimeSpan.FromDays(60));
        Assert.Equal(made.Key.MadeUtc.AddDays(InterfaceKey.UnusedDays), await EndsAsync());
        await Door.NoteUseAsync((await CallAsync(made.Secret)).Call!, CancellationToken.None);
        Assert.Null(await EndsAsync());
        Time.Advance(TimeSpan.FromDays(InterfaceKey.UnusedDays + 1));
        await DisableUnusedAsync();
        Assert.True(await EndsAsync() <= Now);

        // A new key has its own year, and one a person stopped is not news to them.
        var next = await MakeAsync(connection, InterfaceKeyMode.Live);
        Assert.Null(await EndsAsync());
        Time.Advance(TimeSpan.FromDays(70));
        Assert.NotNull(await EndsAsync());
        await Send(new RevokeInterfaceKeyCommand(connection.Id, next.Key.Id));
        Assert.Null(await EndsAsync());

        // Revoked while the one it replaced still works: that one's end is what they are told, before it and after.
        var old = await MakeAsync(connection, InterfaceKeyMode.Live);
        var other = await Send(new ReplaceInterfaceKeyCommand(connection.Id, old.Key.Id));
        Assert.Null(await EndsAsync());
        await Send(new RevokeInterfaceKeyCommand(connection.Id, other.Key.Id));
        var ends = await EndsAsync();
        Assert.InRange(ends!.Value, Now.AddMinutes(1), Now.AddDays(4));
        Assert.NotNull((await CallAsync(old.Secret)).Call);
        Time.Advance(TimeSpan.FromDays(5));
        Assert.Equal(ends, await EndsAsync());
        Assert.Null((await CallAsync(old.Secret)).Call);
    }

    [Fact]
    public async Task Another_agencys_connection_and_keys_are_not_found()
    {
        var connection = await ConnectionAsync();
        var made = await MakeAsync(connection);
        var own = await ConnectionAsync();
        await using (var db = CreateDb())
            Assert.Equal([made.Key.Id], await db.InterfaceKeys.Select(k => k.Id).ToListAsync());
        ActAs(UserB, AgencyB);
        // By the set's own filters, whatever a query asks.
        await using (var db = CreateDb())
            Assert.Empty(await db.InterfaceKeys.ToListAsync());

        Assert.Equal("Connection not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => KeysAsync(connection))).Message);
        Assert.Equal("Connection not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() => MakeAsync(connection))).Message);
        Assert.Equal("Connection not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RevokeInterfaceKeyCommand(connection.Id, made.Key.Id)))).Message);

        // A key of another of the agency's connections is not this one's.
        ActAs(UserA, AgencyA);
        Assert.Equal("Key not found.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RevokeInterfaceKeyCommand(own.Id, made.Key.Id)))).Message);
        Assert.Equal(InterfaceKeyStop.None, (await StoredKeyAsync(made.Key.Id)).StopReason);
    }

    [Fact]
    public async Task Reading_keys_and_changing_them_are_two_permissions()
    {
        var connection = await ConnectionAsync();
        var made = await MakeAsync(connection);

        ActWith(new HashSet<string> { Permissions.InterfaceRead, Permissions.InterfaceConfigure, Permissions.InterfaceActivate });
        Assert.Single((await KeysAsync(connection)).Keys);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => MakeAsync(connection, InterfaceKeyMode.Live));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReplaceInterfaceKeyCommand(connection.Id, made.Key.Id)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RevokeInterfaceKeyCommand(connection.Id, made.Key.Id)));
    }

    [Fact]
    public async Task Two_people_making_a_key_at_once_make_one()
    {
        var connection = await ConnectionAsync();
        await using var mine = CreateDb();
        await using var theirs = CreateDb();
        var first = await mine.InterfaceConnections.SingleAsync(c => c.Id == connection.Id);
        var second = await theirs.InterfaceConnections.SingleAsync(c => c.Id == connection.Id);

        foreach (var (db, held) in new[] { (mine, first), (theirs, second) })
        {
            var key = InterfaceKeySecret.New(InterfaceKeyMode.Test);
            db.InterfaceKeys.Add(held.MakeKey([], InterfaceKeyMode.Test, key.Identifier, key.SecretHash, key.LastFour, null, 365, UserA, Now));
        }
        await mine.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => theirs.SaveChangesAsync());

        Assert.Single((await KeysAsync(connection)).Keys);
    }

    [Fact]
    public async Task The_system_disables_a_key_not_used_for_ninety_days_once_and_says_so_in_the_history()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var other = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var unused = await MakeAsync(connection, InterfaceKeyMode.Live);
        var used = await MakeAsync(other, InterfaceKeyMode.Live);
        // Done for good when its connection went live: no pass marks it, then or later.
        var wentLive = await ConnectionAsync();
        var test = await MakeAsync(wentLive);
        await using (var live = CreateDb())
            await live.InterfaceConnections.Where(c => c.Id == wentLive.Id).ExecuteUpdateAsync(c => c.SetProperty(x => x.Status, InterfaceConnectionStatus.Live));
        Time.Advance(TimeSpan.FromDays(60));
        await UseAsync(used);

        Time.Advance(TimeSpan.FromDays(30) - TimeSpan.FromMinutes(1));
        Assert.Equal(0, await DisableUnusedAsync());
        Time.Advance(TimeSpan.FromMinutes(1));
        // It has stopped before any pass marks it.
        Assert.Equal(InterfaceKeyRefusalReason.Unused, await RefusalAsync(unused.Secret));
        Assert.Equal(1, await DisableUnusedAsync());
        Assert.Equal(0, await DisableUnusedAsync());

        Assert.Equal(InterfaceKeyStop.Unused, (await StoredKeyAsync(unused.Key.Id)).StopReason);
        Assert.Equal(InterfaceKeyStop.None, (await StoredKeyAsync(used.Key.Id)).StopReason);
        Assert.Equal((InterfaceKeyStop.None, InterfaceKeyRefusalReason.TestingIsOver),
            ((await StoredKeyAsync(test.Key.Id)).StopReason, await RefusalAsync(test.Secret)));
        var history = await Send(new GetInterfaceConnectionHistoryQuery(connection.Id));
        Assert.Equal(("The system", "KeyStopped", $"Live key {unused.Key.Identifier} disabled: it was not used for 90 days."),
            (history[0].ChangedBy, history[0].Kind, history[0].Summary));
        await using var db = CreateDb();
        var row = await db.AuditLogReadModels.IgnoreQueryFilters().SingleAsync(a => a.AggregateId == connection.Id && a.ActionType == "KeyStopped");
        Assert.Equal((AgencyA, (Guid?)null), (row.AgencyId!.Value, row.UserId));
    }
}
