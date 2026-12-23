using System.Net;
using Modules.Records.Application.Interfaces.Keys;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Keys;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// What lets an outside system's call in (roadmap 1G.0 PR 3, D25, D28; CJIS IA-3): the right key, working now, from where it
/// may be used, for a connection, module, agency and host that still take calls. Every other call is refused, with the
/// reason for the audit trail alone.
/// </summary>
public sealed class InterfaceKeyAuthenticatorTests : InterfaceKeyHarness
{
    private static string Swap(string key, int at) => key[..at] + (key[at] == '0' ? '1' : '0') + key[(at + 1)..];

    [Fact]
    public async Task A_working_key_stands_for_its_connection_and_its_agency()
    {
        var connection = await ConnectionAsync();
        var made = await MakeAsync(connection);
        ActAs(UserB, AgencyB); // Whoever is signed in elsewhere has no part in it.

        var check = await CallAsync(made.Secret);

        Assert.Null(check.Refusal);
        Assert.Equal((JurisdictionId, AgencyA, connection.Id, made.Key.Id, made.Key.Identifier, InterfaceKeyMode.Test, made.Key.ExpiresUtc),
            (check.Call!.JurisdictionId, check.Call.AgencyId, check.Call.ConnectionId, check.Call.KeyId, check.Call.KeyIdentifier, check.Call.Mode, check.Call.KeyStopsUtc));
    }

    [Theory]
    [InlineData(null, InterfaceKeyRefusalReason.NoKey)]
    [InlineData("", InterfaceKeyRefusalReason.NoKey)]
    [InlineData("a password", InterfaceKeyRefusalReason.NotAKey)]
    [InlineData("ar_test_0123456789abcdef_00", InterfaceKeyRefusalReason.NotAKey)]
    [InlineData("ar_live_0123456789abcdef_000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f", InterfaceKeyRefusalReason.UnknownKey)]
    [InlineData("ar_live_0123456789ABCDEF_000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f", InterfaceKeyRefusalReason.NotAKey)]
    [InlineData("ar_prod_0123456789abcdef_000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f", InterfaceKeyRefusalReason.NotAKey)]
    [InlineData("ar_live_0123456789abcdef-000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f", InterfaceKeyRefusalReason.NotAKey)]
    public async Task What_is_no_key_of_ours_names_none(string? presented, InterfaceKeyRefusalReason reason)
    {
        var refusal = (await CallAsync(presented)).Refusal!;
        Assert.Equal((reason, null), (refusal.Reason, refusal.Key));
    }

    [Fact]
    public async Task A_changed_key_is_refused_and_its_agency_told_which_was_tried()
    {
        var connection = await ConnectionAsync();
        var made = await MakeAsync(connection);

        foreach (var changed in new[] { Swap(made.Secret, 25), Swap(made.Secret, made.Secret.Length - 1), "ar_live_" + made.Secret[8..] })
        {
            var refusal = (await CallAsync(changed)).Refusal!;
            Assert.Equal((InterfaceKeyRefusalReason.WrongSecret, AgencyA, made.Key.Id), (refusal.Reason, refusal.Key!.AgencyId, refusal.Key.KeyId));
        }
        Assert.Equal(InterfaceKeyRefusalReason.UnknownKey, await RefusalAsync(Swap(made.Secret, 10)));
        Assert.Null(await RefusalAsync(made.Secret));
    }

    [Fact]
    public async Task A_test_key_never_reaches_live_traffic_and_a_live_one_waits_for_it()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Setup);
        var test = await MakeAsync(connection);
        Assert.Equal(InterfaceKeyRefusalReason.WaitingForConnection, await RefusalAsync(test.Secret));

        await ChangeAsync(connection, c => c.StartTesting([], UserA, Now));
        var live = await MakeAsync(connection, InterfaceKeyMode.Live);
        Assert.Null(await RefusalAsync(test.Secret));
        Assert.Equal(InterfaceKeyRefusalReason.WaitingForConnection, await RefusalAsync(live.Secret));

        await ChangeAsync(connection, c => c.Activate(new InterfaceActivation(false, InterfaceDestinationKind.OwnSystem, false, false, false, UserA,
            DateOnly.FromDateTime(Now), Now)));
        Assert.Equal(InterfaceKeyRefusalReason.TestingIsOver, await RefusalAsync(test.Secret));
        Assert.Null(await RefusalAsync(live.Secret));

        // Paused: the key is good, so the other side learns that from an answer (PR 11's route says the connection is paused).
        await ChangeAsync(connection, c => c.Pause(UserA, Now));
        Assert.Null(await RefusalAsync(live.Secret));
        await ChangeAsync(connection, c => c.Retire(UserA, Now));
        Assert.Equal(InterfaceKeyRefusalReason.ConnectionRetired, await RefusalAsync(live.Secret));
    }

    [Fact]
    public async Task A_key_stops_when_it_is_revoked_replaced_or_a_year_old()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var first = await MakeAsync(connection, InterfaceKeyMode.Live);
        var second = await Send(new ReplaceInterfaceKeyCommand(connection.Id, first.Key.Id));

        var old = (await CallAsync(first.Secret)).Call!;
        Assert.Equal(Now.AddHours(24), old.KeyStopsUtc);
        Time.Advance(TimeSpan.FromHours(24));
        Assert.Equal(InterfaceKeyRefusalReason.Replaced, await RefusalAsync(first.Secret));
        Assert.Null(await RefusalAsync(second.Secret));

        for (var day = 0; day < 364; day += 60)
        {
            await Door.NoteUseAsync((await CallAsync(second.Secret)).Call!, CancellationToken.None);
            Time.Advance(TimeSpan.FromDays(60));
        }
        Time.Advance(TimeSpan.FromDays(4));
        Assert.Null((await StoredKeyAsync(second.Key.Id)).StopsUtc);
        Assert.Equal(InterfaceKeyRefusalReason.Expired, await RefusalAsync(second.Secret));

        var third = await MakeAsync(connection, InterfaceKeyMode.Live);
        await Send(new RevokeInterfaceKeyCommand(connection.Id, third.Key.Id));
        Assert.Equal(InterfaceKeyRefusalReason.Revoked, await RefusalAsync(third.Secret));
    }

    [Fact]
    public async Task A_key_held_to_a_network_works_from_there_only()
    {
        Host.LiveTraffic = true;
        var made = await MakeAsync(await ConnectionAsync(connectorKey: RealCad.Key), InterfaceKeyMode.Test, "203.0.113.0/24", "2001:db8::/32");

        Assert.Null(await RefusalAsync(made.Secret, IPAddress.Parse("203.0.113.200")));
        Assert.Null(await RefusalAsync(made.Secret, IPAddress.Parse("::ffff:203.0.113.200")));
        Assert.Null(await RefusalAsync(made.Secret, IPAddress.Parse("2001:db8::9")));
        Assert.Equal(InterfaceKeyRefusalReason.WrongNetwork, await RefusalAsync(made.Secret, IPAddress.Parse("198.51.100.1")));
        var unknown = await AsTheHost(() => Door.CheckAsync(made.Secret, null, true, CancellationToken.None));
        Assert.Equal(InterfaceKeyRefusalReason.WrongNetwork, unknown.Refusal!.Reason);
    }

    /// <summary>In a real system's hands it would be a way around the agreement and the switch for real traffic (D3, D5).</summary>
    [Fact]
    public async Task A_practice_connections_key_works_from_this_server_only()
    {
        Host.LiveTraffic = true;
        var practice = await MakeAsync(await ConnectionAsync());

        foreach (var here in new[] { "127.0.0.1", "127.9.8.7", "::1", "::ffff:127.0.0.1" })
            Assert.Null(await RefusalAsync(practice.Secret, IPAddress.Parse(here)));
        foreach (var elsewhere in new[] { "203.0.113.7", "10.0.0.5", "172.18.0.3", "2001:db8::9", "::", "0.0.0.0" })
            Assert.Equal(InterfaceKeyRefusalReason.NotThisServer, await RefusalAsync(practice.Secret, IPAddress.Parse(elsewhere)));
        var unknown = await AsTheHost(() => Door.CheckAsync(practice.Secret, null, true, CancellationToken.None));
        Assert.Equal(InterfaceKeyRefusalReason.NotThisServer, unknown.Refusal!.Reason);
    }

    [Fact]
    public async Task A_key_is_refused_over_plain_http_once_its_connector_its_module_its_agency_or_real_traffic_is_off()
    {
        var made = await MakeAsync(await ConnectionAsync());
        Assert.Equal(InterfaceKeyRefusalReason.NotSecure, await RefusalAsync(made.Secret, secure: false));

        InterfacesOff.Add(AgencyA);
        Assert.Equal(InterfaceKeyRefusalReason.ModuleOff, await RefusalAsync(made.Secret));
        InterfacesOff.Clear();
        Assert.Null(await RefusalAsync(made.Secret));

        Host.LiveTraffic = true;
        var real = await MakeAsync(await ConnectionAsync(connectorKey: RealCad.Key));
        Assert.Null(await RefusalAsync(real.Secret));
        Host.LiveTraffic = false;
        Assert.Equal(InterfaceKeyRefusalReason.LiveTrafficOff, await RefusalAsync(real.Secret));

        SetAgencyActive(AgencyA, false);
        Assert.Equal(InterfaceKeyRefusalReason.AgencyInactive, await RefusalAsync(made.Secret));
        SetAgencyActive(AgencyA, true);
        Assert.Null(await RefusalAsync(made.Secret));
    }

    [Fact]
    public async Task A_keys_last_use_is_kept_to_the_minutes_the_ninety_days_need()
    {
        var made = await MakeAsync(await ConnectionAsync());
        var first = await CallAsync(made.Secret);
        Assert.True(first.UseIsStale);
        await Door.NoteUseAsync(first.Call!, CancellationToken.None);
        var used = Now;

        Time.Advance(InterfaceKeyAuthenticator.LastUsedEvery);
        Assert.False((await CallAsync(made.Secret)).UseIsStale);
        Assert.Equal(used, (await StoredKeyAsync(made.Key.Id)).LastUsedUtc);
        Time.Advance(TimeSpan.FromSeconds(1));
        var later = await CallAsync(made.Secret);
        Assert.True(later.UseIsStale);
        await Door.NoteUseAsync(later.Call!, CancellationToken.None);
        Assert.Equal(Now, (await StoredKeyAsync(made.Key.Id)).LastUsedUtc);
    }

    [Fact]
    public void Two_keys_are_never_alike_and_only_their_exact_shape_is_read()
    {
        var keys = Enumerable.Range(0, 50).Select(_ => InterfaceKeySecret.New(InterfaceKeyMode.Live)).ToList();
        Assert.Equal(50, keys.Select(k => k.Identifier).Distinct().Count());
        Assert.All(keys, k =>
        {
            Assert.Equal(InterfaceKeySecret.Length, k.Text.Length);
            Assert.True(InterfaceKeySecret.TryRead(k.Text, out var mode, out var identifier, out var hash));
            Assert.Equal((InterfaceKeyMode.Live, k.Identifier), (mode, identifier));
            Assert.True(InterfaceKeySecret.Matches(k.SecretHash, hash));
            Assert.False(InterfaceKeySecret.TryRead(k.Text + "0", out _, out _, out _));
            Assert.False(InterfaceKeySecret.TryRead(" " + k.Text[1..], out _, out _, out _));
            Assert.DoesNotContain(k.Text, k.ToString(), StringComparison.Ordinal);
        });
    }
}
