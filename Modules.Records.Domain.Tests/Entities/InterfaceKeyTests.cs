using System.Net;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities.Interfaces;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A connection's keys (roadmap 1G.0 PR 3, D28, D29): what one is good for at each moment of its connection's life, the two
/// that may work at once while one is changed, the year and the ninety days no setting lengthens, and the networks one may be
/// held to.
/// </summary>
public sealed class InterfaceKeyTests
{
    private static readonly Guid Admin = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 21, 15, 0, 0, DateTimeKind.Utc);
    private static readonly byte[] Hash = [.. Enumerable.Range(0, InterfaceKey.HashLength).Select(i => (byte)i)];

    private int _made;

    private static InterfaceConnection Connection(InterfaceConnectionStatus status = InterfaceConnectionStatus.Test)
    {
        var connection = InterfaceConnection.Create(Guid.NewGuid(), Guid.NewGuid(), "loopback", "Dispatch push", Admin, Now);
        if (status != InterfaceConnectionStatus.Setup)
            connection.StartTesting([], Admin, Now);
        if (status is InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Paused)
            GoLive(connection);
        if (status == InterfaceConnectionStatus.Paused)
            connection.Pause(Admin, Now);
        if (status == InterfaceConnectionStatus.Retired)
            connection.Retire(Admin, Now);
        return connection;
    }

    private static void GoLive(InterfaceConnection connection) => connection.Activate(new InterfaceActivation(
        false, InterfaceDestinationKind.OwnSystem, false, false, false, Admin, DateOnly.FromDateTime(Now), Now));

    private string NextIdentifier() => (++_made).ToString("x16", System.Globalization.CultureInfo.InvariantCulture);

    private InterfaceKey Make(
        InterfaceConnection connection, InterfaceKeyMode mode, IReadOnlyCollection<InterfaceKey>? held = null, string? networks = null,
        int days = 365, DateTime? at = null) =>
        connection.MakeKey(held ?? [], mode, NextIdentifier(), Hash, "beef", networks, days, Admin, at ?? Now);

    private InterfaceKey Replace(
        InterfaceConnection connection, IReadOnlyCollection<InterfaceKey> held, InterfaceKey key, int graceHours = 24, DateTime? at = null) =>
        connection.ReplaceKey(held, key, NextIdentifier(), Hash, "f00d", null, 365, graceHours, Admin, at ?? Now);

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    private static void Used(InterfaceKey key, DateTime at) => typeof(InterfaceKey).GetProperty(nameof(InterfaceKey.LastUsedUtc))!.SetValue(key, at);

    [Fact]
    public void A_key_made_is_kept_as_its_identifier_its_hash_and_its_dates_with_the_connections_history()
    {
        var connection = Connection();
        connection.ClearDomainEvents();
        var before = connection.Version;

        var key = Make(connection, InterfaceKeyMode.Test, networks: "203.0.113.0/24 2001:db8::/32");

        Assert.Equal((connection.Id, connection.AgencyId, connection.JurisdictionId), (key.ConnectionId, key.AgencyId, key.JurisdictionId));
        Assert.Equal((InterfaceKeyMode.Test, "beef", Admin, Now, Now.AddDays(365)), (key.Mode, key.LastFour, key.MadeByUserId, key.MadeUtc, key.ExpiresUtc));
        Assert.Equal(Hash, key.SecretHash);
        Assert.Equal((null, null, InterfaceKeyStop.None), (key.LastUsedUtc, key.StopsUtc, key.StopReason));
        Assert.True(connection.Version > before);
        var made = Assert.IsType<InterfaceKeyMadeDomainEvent>(Assert.Single(connection.DomainEvents));
        Assert.Equal((key.Id, key.Identifier, 2, null), (made.KeyId, made.KeyIdentifier, made.NetworkRanges, made.Replaces));
        var change = connection.Changes.OrderByDescending(c => c.ConnectionVersion).First();
        Assert.Equal((InterfaceConnectionChangeKinds.KeyMade, Admin), (change.Kind, change.ChangedByUserId));
        Assert.Equal($"Test key {key.Identifier} made, for at most 365 days, to call from 2 network ranges only.", change.Summary);
    }

    [Theory]
    [InlineData(InterfaceConnectionStatus.Setup, InterfaceKeyState.WaitingForConnection, InterfaceKeyState.WaitingForConnection)]
    [InlineData(InterfaceConnectionStatus.Test, InterfaceKeyState.Working, InterfaceKeyState.WaitingForConnection)]
    [InlineData(InterfaceConnectionStatus.Live, InterfaceKeyState.TestingIsOver, InterfaceKeyState.Working)]
    [InlineData(InterfaceConnectionStatus.Paused, InterfaceKeyState.TestingIsOver, InterfaceKeyState.Working)]
    [InlineData(InterfaceConnectionStatus.Retired, InterfaceKeyState.ConnectionRetired, InterfaceKeyState.ConnectionRetired)]
    public void A_test_key_works_only_in_test_and_a_live_one_only_once_live(
        InterfaceConnectionStatus status, InterfaceKeyState test, InterfaceKeyState live)
    {
        var connection = Connection();
        var testKey = Make(connection, InterfaceKeyMode.Test);
        var liveKey = Make(connection, InterfaceKeyMode.Live);

        Assert.Equal((test, live), (testKey.StateAt(Now, status), liveKey.StateAt(Now, status)));
        Assert.Equal((status == InterfaceConnectionStatus.Test, status is InterfaceConnectionStatus.Live or InterfaceConnectionStatus.Paused),
            (InterfaceKey.Works(test), InterfaceKey.Works(live)));
        // One that waits, or works, can be revoked; one whose time is over has nothing left to stop.
        Assert.Equal(test is InterfaceKeyState.Working or InterfaceKeyState.WaitingForConnection, testKey.CanBeStoppedAt(Now, status));
    }

    [Fact]
    public void A_key_is_made_only_for_a_mode_that_fits_and_one_at_a_time()
    {
        Assert.Equal("interface.key.mode", Code(() => Make(Connection(InterfaceConnectionStatus.Setup), InterfaceKeyMode.Live)));
        Assert.Equal("interface.key.mode", Code(() => Make(Connection(InterfaceConnectionStatus.Live), InterfaceKeyMode.Test)));
        Assert.Equal("interface.connection.retired", Code(() => Make(Connection(InterfaceConnectionStatus.Retired), InterfaceKeyMode.Live)));

        var connection = Connection();
        var key = Make(connection, InterfaceKeyMode.Test);
        Assert.Equal("interface.key.exists", Code(() => Make(connection, InterfaceKeyMode.Test, [key])));
        // The other mode's key is another matter, and a revoked, expired or unused one leaves room for the next.
        Make(connection, InterfaceKeyMode.Live, [key]);
        Make(connection, InterfaceKeyMode.Test, [key], at: Now.AddDays(InterfaceKey.UnusedDays));
        connection.RevokeKey(key, Admin, Now);
        Make(connection, InterfaceKeyMode.Test, [key]);
    }

    [Fact]
    public void A_replaced_key_works_until_its_grace_period_ends_and_a_third_never_works()
    {
        var connection = Connection();
        var first = Make(connection, InterfaceKeyMode.Test);
        Used(first, Now);

        var second = Replace(connection, [first], first, graceHours: 24);

        Assert.Equal(InterfaceKeyState.WorkingUntilReplaced, first.StateAt(Now.AddHours(24).AddTicks(-1), connection.Status));
        Assert.Equal(InterfaceKeyState.Replaced, first.StateAt(Now.AddHours(24), connection.Status));
        Assert.Equal(InterfaceKeyState.Working, second.StateAt(Now, connection.Status));
        Assert.Equal(["Test key 0000000000000001 replaced: it can be used for 24 more hours.", "Test key 0000000000000002 made in place of 0000000000000001, for at most 365 days."],
            connection.Changes.OrderByDescending(c => c.ConnectionVersion).Take(2).Select(c => c.Summary));
        // Only the current one can be replaced.
        Assert.Equal("interface.key.stopped", Code(() => Replace(connection, [first, second], first)));

        Used(second, Now);
        var third = Replace(connection, [first, second], second);

        var working = new[] { first, second, third }.Where(k => InterfaceKey.Works(k.StateAt(Now, connection.Status))).ToList();
        Assert.Equal([second, third], working);
        Assert.Equal(InterfaceKeyState.Replaced, first.StateAt(Now, connection.Status));
    }

    [Fact]
    public void Replacing_a_key_nobody_ever_used_leaves_the_one_the_other_system_still_holds_its_time()
    {
        var connection = Connection();
        var held = Make(connection, InterfaceKeyMode.Test);
        Used(held, Now);
        var lost = Replace(connection, [held], held, graceHours: 24); // Its text never reached the vendor.

        var next = Replace(connection, [held, lost], lost, graceHours: 24, at: Now.AddHours(1));

        Assert.Equal(InterfaceKeyState.WorkingUntilReplaced, held.StateAt(Now.AddHours(1), connection.Status));
        Assert.Equal(InterfaceKeyState.Replaced, held.StateAt(Now.AddHours(24), connection.Status));
        Assert.Equal(InterfaceKeyState.Replaced, lost.StateAt(Now.AddHours(1), connection.Status));
        Assert.Equal(InterfaceKeyState.Working, next.StateAt(Now.AddHours(1), connection.Status));
    }

    [Fact]
    public void A_live_key_replaced_before_its_connection_is_live_says_so_and_can_still_be_revoked()
    {
        var connection = Connection();
        var first = Make(connection, InterfaceKeyMode.Live);
        var second = Replace(connection, [first], first);

        Assert.Equal((InterfaceKeyState.ReplacedWaiting, InterfaceKeyState.WaitingForConnection),
            (first.StateAt(Now, connection.Status), second.StateAt(Now, connection.Status)));
        Assert.Equal((false, true), (first.IsCurrentAt(Now, connection.Status), first.CanBeStoppedAt(Now, connection.Status)));
        Assert.False(InterfaceKey.Works(InterfaceKeyState.ReplacedWaiting));
        Assert.Equal(InterfaceKeyState.WorkingUntilReplaced, first.StateAt(Now, InterfaceConnectionStatus.Live));
        Assert.Equal(InterfaceKeyState.Replaced, first.StateAt(Now.AddHours(24), connection.Status));
    }

    [Fact]
    public void With_no_grace_period_the_old_key_stops_at_once()
    {
        var connection = Connection();
        var key = Make(connection, InterfaceKeyMode.Test);

        Replace(connection, [key], key, graceHours: 0);

        Assert.Equal(InterfaceKeyState.Replaced, key.StateAt(Now, connection.Status));
        Assert.Equal((InterfaceKeyStop.Replaced, 0), (connection.DomainEvents.OfType<InterfaceKeyStoppedDomainEvent>().Single().Why,
            connection.DomainEvents.OfType<InterfaceKeyStoppedDomainEvent>().Single().WorksForHours));
    }

    [Fact]
    public void Revoking_stops_a_key_at_once_in_its_grace_period_too_and_only_once()
    {
        var connection = Connection();
        var first = Make(connection, InterfaceKeyMode.Test);
        var second = Replace(connection, [first], first);

        connection.RevokeKey(first, Admin, Now);
        connection.RevokeKey(second, Admin, Now);

        Assert.All([first, second], k => Assert.Equal(InterfaceKeyState.Revoked, k.StateAt(Now, connection.Status)));
        Assert.Equal("interface.key.stopped", Code(() => connection.RevokeKey(first, Admin, Now)));
        Assert.Equal($"Test key {second.Identifier} revoked: it stopped at once.",
            connection.Changes.OrderByDescending(c => c.ConnectionVersion).First().Summary);
        Assert.Throws<ArgumentException>(() => Connection().RevokeKey(first, Admin, Now));
    }

    [Fact]
    public void No_key_lives_past_a_year_and_a_shorter_life_is_the_agencys_choice()
    {
        var connection = Connection();
        var year = Make(connection, InterfaceKeyMode.Test, days: 5000);
        var month = Make(connection, InterfaceKeyMode.Live, days: 30);

        Assert.Equal((Now.AddDays(365), Now.AddDays(30)), (year.ExpiresUtc, month.ExpiresUtc));
        Used(year, Now.AddDays(364));
        Assert.Equal(InterfaceKeyState.Working, year.StateAt(Now.AddDays(365).AddTicks(-1), connection.Status));
        Assert.Equal(InterfaceKeyState.Expired, year.StateAt(Now.AddDays(365), connection.Status));
        // A grace period never outlives the key.
        var late = Now.AddDays(365).AddHours(-1);
        Replace(connection, [year], year, graceHours: 24, at: late);
        Assert.Equal(year.ExpiresUtc, year.StopsUtc);
    }

    [Fact]
    public void A_key_not_used_for_ninety_days_stops_whether_or_not_anything_has_marked_it()
    {
        var connection = Connection();
        var never = Make(connection, InterfaceKeyMode.Test);
        var once = Make(connection, InterfaceKeyMode.Live);
        GoLive(connection);
        Used(once, Now.AddDays(10));

        Assert.Equal(InterfaceKeyState.WaitingForConnection, once.StateAt(Now.AddDays(100).AddTicks(-1), InterfaceConnectionStatus.Test));
        Assert.Equal(InterfaceKeyState.Unused, once.StateAt(Now.AddDays(100), InterfaceConnectionStatus.Test));
        // A test key was done for good when the connection went live: nothing disables it later, and it goes on saying so.
        Assert.Equal(InterfaceKeyState.TestingIsOver, never.StateAt(Now.AddDays(90), connection.Status));
        Assert.False(connection.DisableUnusedKey(never, Now.AddDays(90)));
        Assert.Equal(InterfaceKeyState.Working, once.StateAt(Now.AddDays(100).AddTicks(-1), connection.Status));
        Assert.Equal(InterfaceKeyState.Unused, once.StateAt(Now.AddDays(100), connection.Status));

        Assert.False(connection.DisableUnusedKey(once, Now.AddDays(99)));
        connection.ClearDomainEvents();
        Assert.True(connection.DisableUnusedKey(once, Now.AddDays(101)));
        Assert.False(connection.DisableUnusedKey(once, Now.AddDays(102)));
        Assert.Equal(InterfaceKeyStop.Unused, Assert.IsType<InterfaceKeyStoppedDomainEvent>(Assert.Single(connection.DomainEvents)).Why);
        var change = connection.Changes.OrderByDescending(c => c.ConnectionVersion).First();
        Assert.Equal((InterfaceConnectionChange.TheSystem, $"Live key {once.Identifier} disabled: it was not used for 90 days."),
            (change.ChangedByUserId, change.Summary));
    }

    [Theory]
    [InlineData("203.0.113.0/24", "203.0.113.0/24")]
    [InlineData(" 203.0.113.7 ", "203.0.113.7/32")]
    [InlineData("2001:DB8::/32", "2001:db8::/32")]
    [InlineData("2001:db8::7", "2001:db8::7/128")]
    public void A_network_is_a_range_or_one_address(string given, string kept) => Assert.Equal(kept, InterfaceKeyNetworks.Checked([given]));

    [Theory]
    [InlineData("the county's office")]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("203.0.113.9/24")] // Bits past the prefix: it is not the range meant.
    [InlineData("2001:db8::1/32")]
    [InlineData("2001:db8::5/12")] // Meant as /128: what is left of it is a far wider range.
    [InlineData("::ffff:203.0.113.9/32")]
    [InlineData("203.0.113.0/33")]
    [InlineData("10.1/16")] // A short form, read as another address than its writer means.
    [InlineData("10.1")]
    [InlineData("0.0.0.0/0")]
    [InlineData("::/0")]
    [InlineData("::ffff:203.0.113.0/120")]
    [InlineData("fe80::1%3")]
    [InlineData("203.0.113.0/24 198.51.100.0/24")]
    public void Anything_else_is_refused(string given) =>
        Assert.Equal("interface.key.networks", Code(() => InterfaceKeyNetworks.Checked([given])));

    [Fact]
    public void Networks_are_kept_once_each_and_at_most_twenty()
    {
        Assert.Null(InterfaceKeyNetworks.Checked(null));
        Assert.Null(InterfaceKeyNetworks.Checked([]));
        Assert.Equal("203.0.113.7/32", InterfaceKeyNetworks.Checked(["203.0.113.7", "203.0.113.7/32"]));
        Assert.Equal("interface.key.networks", Code(() => InterfaceKeyNetworks.Checked([.. Enumerable.Range(1, 21).Select(i => $"203.0.113.{i}")])));
        // The longest twenty fit the column.
        var longest = InterfaceKeyNetworks.Checked([.. Enumerable.Range(0x1000, 20).Select(i => $"2001:db8:1111:2222:3333:4444:5555:{i:x}/128")]);
        Assert.True(longest!.Length <= InterfaceKeyNetworks.StoredMaxLength);
    }

    [Theory]
    [InlineData(null, "198.51.100.1", true)]
    [InlineData(null, null, true)]
    [InlineData("203.0.113.0/24", "203.0.113.200", true)]
    [InlineData("203.0.113.0/24", "::ffff:203.0.113.200", true)]
    [InlineData("203.0.113.0/24", "203.0.114.1", false)]
    [InlineData("203.0.113.0/24", "2001:db8::1", false)]
    [InlineData("203.0.113.0/24", null, false)]
    [InlineData("203.0.113.0/24 2001:db8::/32", "2001:db8:1::1", true)]
    public void A_call_from_outside_a_keys_networks_is_not_allowed(string? kept, string? from, bool allowed) =>
        Assert.Equal(allowed, InterfaceKeyNetworks.Allows(kept, from is null ? null : IPAddress.Parse(from)));
}
