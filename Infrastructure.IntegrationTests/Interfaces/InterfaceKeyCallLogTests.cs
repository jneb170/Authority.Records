using System.Net;
using System.Text.Json;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Systems;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Keys;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// What the systems routes' door writes in the audit trail (roadmap 1G.0 PR 3, D29; CJIS AU-2 c): one row a key, address and
/// hour for the calls let in, without which none is; and for refused calls a row at once and a count when the minute is over,
/// in the agency's trail when the call named one of its keys.
/// </summary>
public sealed class InterfaceKeyCallLogTests : InterfaceKeyHarness
{
    private static readonly IPAddress Elsewhere = IPAddress.Parse("198.51.100.4");

    private InterfaceCall Call(string identifier = "00000000000000aa") =>
        new(JurisdictionId, AgencyA, Guid.NewGuid(), Guid.NewGuid(), identifier, InterfaceKeyMode.Live, Now.AddDays(1));

    private static InterfaceKeyRefusal Refused(InterfaceKeyRefusalReason reason, InterfaceKeyNamed? key = null) => new(reason, key);

    private InterfaceKeyNamed Named(string identifier = "00000000000000bb") => new(JurisdictionId, AgencyA, Guid.NewGuid(), Guid.NewGuid(), identifier);

    [Fact]
    public async Task An_accepted_key_is_one_row_for_each_address_and_hour()
    {
        var call = Call();
        await Calls.AcceptedAsync(call, Dispatch);
        await Calls.AcceptedAsync(call, Dispatch.MapToIPv6());
        await Calls.AcceptedAsync(call, Elsewhere);
        Time.Advance(InterfaceKeyCallLog.AcceptedWindow - TimeSpan.FromSeconds(1));
        await Calls.AcceptedAsync(call, Dispatch);
        Assert.Equal([Dispatch.ToString(), "198.51.100.4"], Audit.Door.Select(r => r.ClientAddress));
        Time.Advance(TimeSpan.FromSeconds(1));
        await Calls.AcceptedAsync(call, Dispatch);

        Assert.Equal(3, Audit.Door.Count);
        Assert.All(Audit.Door, r =>
        {
            Assert.Equal((AuthenticationActions.KeyAccepted, AuditOutcomes.Succeeded, AuditSources.Interface), (r.ActionType, r.Outcome, r.Source));
            Assert.Equal((JurisdictionId, AgencyA, null, "00000000000000aa"), (r.JurisdictionId, r.AgencyId, r.UserId, r.SessionId));
            Assert.Contains("00000000000000aa", r.Message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task A_call_that_cannot_be_recorded_is_not_let_in_and_the_next_tries_again()
    {
        var call = Call();
        Audit.Failure = new IOException("no disk");
        await Assert.ThrowsAsync<AuditUnavailableException>(() => Calls.AcceptedAsync(call, Dispatch));

        Audit.Failure = null;
        await Calls.AcceptedAsync(call, Dispatch);
        await Calls.AcceptedAsync(call, Dispatch);
        Assert.Single(Audit.Door);
    }

    [Fact]
    public async Task A_key_used_from_very_many_addresses_is_a_bounded_number_of_rows()
    {
        var call = Call();
        for (var i = 1; i <= InterfaceKeyCallLog.MostAddressesPerKey + 50; i++)
            await Calls.AcceptedAsync(call, new IPAddress([10, 0, (byte)(i / 250), (byte)(i % 250 + 1)]));
        // Its first addresses are still told apart, and another key's are its own.
        await Calls.AcceptedAsync(call, new IPAddress([10, 0, 0, 2]));
        await Calls.AcceptedAsync(Call(), Dispatch);

        Assert.Equal(InterfaceKeyCallLog.MostAddressesPerKey + 2, Audit.Door.Count);
        Assert.Equal("An outside system called with key 00000000000000aa from more than 100 addresses within an hour. "
            + "Its calls from others in the next hour are not listed.", Audit.Door[InterfaceKeyCallLog.MostAddressesPerKey].Message);

        Time.Advance(InterfaceKeyCallLog.AcceptedWindow);
        await Calls.AcceptedAsync(call, new IPAddress([10, 0, 9, 9]));
        Assert.EndsWith("Its other calls from this address in the next hour are not listed.", Audit.Door[^1].Message);
    }

    [Fact]
    public async Task Calls_that_come_while_the_row_is_written_wait_for_it()
    {
        var call = Call();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Audit.Gate = gate.Task;

        var calls = Enumerable.Range(0, 5).Select(_ => Calls.AcceptedAsync(call, Dispatch)).ToList();
        Assert.DoesNotContain(calls, c => c.IsCompleted);
        Audit.Failure = new IOException("no disk");
        gate.SetResult();
        foreach (var waiting in calls)
            await Assert.ThrowsAsync<AuditUnavailableException>(() => waiting);
        Assert.Empty(Audit.Door);
    }

    [Fact]
    public async Task Refused_calls_are_a_row_at_once_and_a_count_when_their_minute_is_over()
    {
        await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.UnknownKey), Dispatch);
        await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.NoKey), Dispatch);
        await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.UnknownKey), Dispatch);
        var first = Assert.Single(Audit.Door);
        Assert.Equal((AuthenticationActions.KeyRefused, AuditOutcomes.Denied, "Warning", AuditSources.Interface, Dispatch.ToString()),
            (first.ActionType, first.Outcome, first.Severity, first.Source, first.ClientAddress));
        Assert.Equal((null, null, "An outside system's call was refused: there is no such key."), (first.JurisdictionId, first.AgencyId, first.Message));

        await Calls.WriteCountsAsync();
        Assert.Single(Audit.Door); // The minute is not over.
        Time.Advance(InterfaceRefusedCalls.Window);
        await Calls.WriteCountsAsync();
        await Calls.WriteCountsAsync();

        Assert.Equal(2, Audit.Door.Count);
        Assert.Equal("2 more calls refused from this address within a minute: it carried no key; there is no such key.", Audit.Door[1].Message);
        Assert.Equal(2, JsonDocument.Parse(Audit.Door[1].Payload).RootElement.GetProperty("Calls").GetInt32());
    }

    [Fact]
    public async Task A_refused_call_that_named_an_agencys_key_is_in_that_agencys_trail()
    {
        var key = Named();
        await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.Revoked, key), Dispatch);
        await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.UnknownKey), Dispatch);
        await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.WrongSecret, key), Dispatch);
        // The host stops before the minute is over: what was counted is not lost.
        await Calls.WriteCountsAsync(all: true);

        Assert.Equal([(AgencyA, "An outside system's call with key 00000000000000bb was refused: the key is revoked."),
                ((Guid?)null, "An outside system's call was refused: there is no such key."),
                (AgencyA, "1 more call with key 00000000000000bb refused from this address within a minute: the key named is ours, but its secret was wrong.")],
            Audit.Door.Select(r => (r.AgencyId, r.Message)));
    }

    [Fact]
    public async Task An_address_past_its_limit_is_told_to_wait_and_another_is_not()
    {
        for (var i = 0; i < Limits.RefusedPerMinute; i++)
            Assert.Null(await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.UnknownKey), Dispatch));
        Time.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(TimeSpan.FromSeconds(40), await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.UnknownKey), Dispatch));
        Assert.Null(await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.UnknownKey), Elsewhere));

        // The next minute begins with its next call, which also writes what the last one counted.
        Time.Advance(TimeSpan.FromSeconds(40));
        Assert.Null(await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.UnknownKey), Dispatch));
        Assert.Equal(1, Audit.Door.Count(r => r.Message.StartsWith($"{Limits.RefusedPerMinute} more calls", StringComparison.Ordinal)));
    }

    /// <summary>A dispatch system past a limit of its own does not have the calls beside it at its address told to wait.</summary>
    [Fact]
    public async Task A_good_key_past_a_limit_of_its_own_does_not_use_up_its_addresss_refusals()
    {
        foreach (var reason in new[] { InterfaceKeyRefusalReason.TooManyCalls, InterfaceKeyRefusalReason.TooManyAtOnce, InterfaceKeyRefusalReason.TooMuchSent })
            for (var i = 0; i <= Limits.RefusedPerMinute; i++)
                await Calls.LimitedAsync(Call(), Dispatch, reason);

        Assert.Null(await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.UnknownKey), Dispatch));
    }

    /// <summary>Neither somebody trying a stolen key nor a broken program beside a dispatch system keeps a key's use from its agency.</summary>
    [Fact]
    public async Task A_key_tried_behind_a_flood_of_other_calls_is_still_in_its_agencys_trail()
    {
        for (var i = 0; i < Limits.RefusedPerMinute + 5; i++)
            await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.NoKey), Dispatch);
        var key = Named();
        for (var i = 0; i < 40; i++)
            Assert.NotNull(await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.Revoked, key), Dispatch));
        await Calls.WriteCountsAsync(all: true);

        Assert.Equal(["An outside system's call with key 00000000000000bb was refused: the key is revoked.",
                "39 more calls with key 00000000000000bb refused from this address within a minute: the key is revoked."],
            Audit.Door.Where(r => r.AgencyId == AgencyA).Select(r => r.Message));
        // The flood itself is two rows.
        Assert.Equal(4, Audit.Door.Count);
    }

    [Fact]
    public async Task An_ipv6_system_is_named_by_its_address_and_its_network_is_one()
    {
        var call = Call();
        await Calls.AcceptedAsync(call, IPAddress.Parse("2001:db8:1:2::1"));
        await Calls.AcceptedAsync(call, IPAddress.Parse("2001:db8:1:2::2"));
        await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.NoKey), IPAddress.Parse("2001:db8:1:2::3"));
        await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.NoKey), IPAddress.Parse("2001:db8:1:2::4"));
        await Calls.WriteCountsAsync(all: true);

        Assert.Equal(["2001:db8:1:2::1", "2001:db8:1:2::3", "2001:db8:1:2::/64"], Audit.Door.Select(r => r.ClientAddress));
        Assert.EndsWith("Its other calls from the network 2001:db8:1:2::/64 in the next hour are not listed.", Audit.Door[0].Message);
    }

    [Fact]
    public async Task A_refusal_stands_when_its_row_cannot_be_written()
    {
        Audit.Failure = new IOException("no disk");
        Assert.Null(await Calls.RefusedAsync(Refused(InterfaceKeyRefusalReason.UnknownKey), Dispatch));
        Assert.Contains(Logs.Lines, l => l.Contains("refused interface call", StringComparison.Ordinal));
    }

    [Fact]
    public void One_ipv6_network_is_one_address_and_the_addresses_counted_apart_are_bounded()
    {
        var counted = new InterfaceRefusedCalls(1, Time);
        var refusal = Refused(InterfaceKeyRefusalReason.NoKey);
        Assert.Null(counted.Count(IPAddress.Parse("2001:db8:1:2::1"), refusal).RetryAfter);
        Assert.NotNull(counted.Count(IPAddress.Parse("2001:db8:1:2:ffff::9"), refusal).RetryAfter);
        Assert.Null(counted.Count(IPAddress.Parse("2001:db8:1:3::1"), refusal).RetryAfter);

        for (var i = 2; i < InterfaceRefusedCalls.MostAddresses; i++)
            Assert.Single(counted.Count(new IPAddress([10, 0, (byte)(i >> 8), (byte)i]), refusal).Rows);
        // Full: the rest are counted together, with one row and no address, until a minute is over.
        var rest = Enumerable.Range(0, 20).SelectMany(i => counted.Count(new IPAddress([172, 16, 0, (byte)i]), refusal).Rows).ToList();
        Assert.Null(Assert.Single(rest).Address);
        Time.Advance(InterfaceRefusedCalls.Window);
        var after = counted.Count(new IPAddress([172, 16, 0, 1]), refusal);
        Assert.Equal((null, "172.16.0.1"), (after.RetryAfter, after.Rows[^1].Address));
        Assert.Contains(after.Rows, r => r is { Address: null, First: false, Calls: 19 });
    }
}
