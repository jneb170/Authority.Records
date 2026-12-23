using System.Text;
using System.Text.Json;
using Authority.Records.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Arrests.Commands.SoftDeleteArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Interfaces;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// Roadmap 1G.0 PR 12a: an arrest read from the database, decided on and built into an <c>arrest-for-booking</c> message, by the
/// host with no signed-in user; and the ledger's line when it is held back. Which answer each fact gets is
/// <c>InterfaceReleaseTests</c>'; here is that each fact is seen, in the real records.
/// </summary>
public sealed class InterfaceReleaseReadingTests : InterfaceReleaseHarness
{
    private Task<InterfaceConnection> JailConnectionAsync(InterfaceConnectionStatus status = InterfaceConnectionStatus.Live) =>
        ConnectionAsync(status, connectorKey: JailKey);

    [Fact]
    public async Task An_arrest_on_the_way_to_the_jail_becomes_a_message_that_says_who_what_and_nothing_else()
    {
        var connection = await JailConnectionAsync();
        await SetSettingAsync(ConfigurationKeys.AgencyOri, "TX0570100");
        var arrestId = await ArrestAsync("AR-26-0007");

        var prepared = (await PrepareAsync(connection, arrestId))!;

        Assert.True(prepared.Release.Sends);
        Assert.Equal("TX-1", prepared.Release.Table);
        var message = prepared.Message!;
        Assert.Equal((arrestId, prepared.RecordVersion), (message.RecordId, message.RecordVersion));
        using var read = JsonDocument.Parse(message.Content);
        var root = read.RootElement;
        Assert.Equal("AR-26-0007", root.GetProperty("arrest-number").GetString());
        Assert.Equal("TX0570100", root.GetProperty("agency-ori").GetString());
        Assert.Equal("2026-12-20", root.GetProperty("arrested-on").GetString());
        // With the offset of the place, so no jail has to guess whose clock it is.
        Assert.Equal("2026-12-20T09:30:00-06:00", root.GetProperty("arrested-at").GetString());
        Assert.Equal(CountyJail, root.GetProperty("facility").GetString());
        Assert.Equal((Last, "Marlowe", Born), (root.GetProperty("last-name").GetString(), root.GetProperty("first-name").GetString(), root.GetProperty("date-of-birth").GetString()));
        Assert.Equal(License, root.GetProperty("driver-license-number").GetString());
        var charge = Assert.Single(root.GetProperty("charges").EnumerateArray());
        Assert.Equal(("BURGLARY OF BUILDING", "22990004", 2, "2026-12-20"),
            (charge.GetProperty("offense").GetString(), charge.GetProperty("state-offense-code").GetString(), charge.GetProperty("counts").GetInt32(),
                charge.GetProperty("offense-date").GetString()));

        // The people of the name index in it, for the ledger; and the same arrest again is the same bytes.
        await using var db = CreateDb();
        var nameId = await db.Arrests.Where(a => a.Id == arrestId).Select(a => a.NameId!.Value).SingleAsync();
        Assert.Contains(nameId, message.PeopleNameIds);
        Assert.Equal(message.Content.ToArray(), (await PrepareAsync(connection, arrestId))!.Message!.Content.ToArray());
    }

    /// <summary>D19: whatever is on the record, the booking message carries no Social Security number, phone, incident or family violence.</summary>
    [Fact]
    public async Task What_the_message_type_has_no_field_for_never_goes()
    {
        var connection = await JailConnectionAsync();
        var nameId = await CreateNameAsync(Last, "Marlowe", new DateTime(1990, 4, 12), fbi: "998877DD4", ssn: "612-55-4321", phone: "512-555-0188");
        // Of family violence, as the harness's charge line says.
        var marked = await ArrestAsync("AR-26-0009", nameId: nameId, locationId: await CreateLocationAsync(Narrated), incident: "26-NARRATED");

        var text = Encoding.UTF8.GetString((await PrepareAsync(connection, marked))!.Message!.Content.Span);

        Assert.Contains(Last, text);
        foreach (var absent in new[] { Narrated, "26-NARRATED", "998877DD4", "612-55-4321", "512-555-0188", "amily", "Master index test incident" })
            Assert.DoesNotContain(absent, text, StringComparison.OrdinalIgnoreCase);
        IdentifierLeakAssert.NotInText(text, "612554321", "5125550188");
    }

    [Fact]
    public async Task Each_mark_and_each_order_on_the_real_record_holds_it_back_with_its_reason()
    {
        var connection = await JailConnectionAsync();
        async Task HeldAsync(InterfaceWithheldReason reason, Guid arrestId)
        {
            var prepared = (await PrepareAsync(connection, arrestId))!;
            Assert.Null(prepared.Message);
            Assert.Equal([reason], prepared.Release.Withheld);
        }

        // By the agency's own rule at the save, not by a mark this test sets: 15 on the day.
        await HeldAsync(InterfaceWithheldReason.AboutAChild, await ArrestAsync("AR-26-0010", new DateTime(2011, 6, 1), last: "Child"));
        await HeldAsync(InterfaceWithheldReason.AgeNotKnown, await ArrestAsync("AR-26-0011", bornKnown: false, last: "Unknown"));

        var secret = await ArrestAsync("AR-26-0012", last: "Informant");
        await MarkAsync(secret, RecordRestrictions.Sensitive);
        await HeldAsync(InterfaceWithheldReason.RestrictedByAgency, secret);

        var internally = await ArrestAsync("AR-26-0013", last: "Officer");
        await MarkAsync(internally, RecordRestrictions.Internal);
        await HeldAsync(InterfaceWithheldReason.RestrictedByAgency, internally);

        var sealedOne = await ArrestAsync("AR-26-0014", last: "Sealed");
        await MarkAsync(sealedOne, RecordRestrictions.Sealed);
        await HeldAsync(InterfaceWithheldReason.SealedByOrder, sealedOne);

        var restored = await ArrestAsync("AR-26-0015", last: "Restored");
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, restored);
        await HeldAsync(InterfaceWithheldReason.HeldForCourtOrder, restored);

        // From the day the order names it, not the day it is carried out: nothing more leaves of what a court is taking away.
        var expunged = await ArrestAsync("AR-26-0016", last: "Expunged");
        await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, expunged);
        await HeldAsync(InterfaceWithheldReason.HeldForCourtOrder, expunged);

        // One the order lets the agency keep is closed (3.3, D16) unless the line says that it stays in ordinary use.
        var retained = await ArrestAsync("AR-26-0024", last: "Retained");
        await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Retain, retained, retainClosed: true);
        await HeldAsync(InterfaceWithheldReason.HeldForCourtOrder, retained);
        var inUse = await ArrestAsync("AR-26-0025", last: "Inuse");
        await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Retain, inUse, retainClosed: false);
        Assert.True((await PrepareAsync(connection, inUse))!.Release.Sends);

        var undisclosed = await ArrestAsync("AR-26-0017", last: "Undisclosed");
        await LogOrderAsync(CourtOrderKinds.TexasNondisclosure, CourtOrders.Restrict, undisclosed);
        await HeldAsync(InterfaceWithheldReason.UnderNondisclosure, undisclosed);

        // By the mark alone, which a restored backup can hold without the order: its own reason, not an agency's restriction.
        var marked = await ArrestAsync("AR-26-0026", last: "Marked");
        await MarkAsync(marked, RecordRestrictions.Nondisclosed);
        await HeldAsync(InterfaceWithheldReason.UnderNondisclosure, marked);
    }

    /// <summary>Every mark there is, and one there is not yet: none but a child's own rules lets a marked arrest go to another party.</summary>
    [Fact]
    public async Task Every_mark_on_an_arrest_holds_it_back_one_that_nobody_has_a_rule_for_too()
    {
        var connection = await JailConnectionAsync();
        var number = 60;
        foreach (var mark in Enum.GetValues<RecordRestrictions>().Append((RecordRestrictions)(1 << 20)))
        {
            var arrestId = await ArrestAsync($"AR-26-00{number++}", last: $"Mark{number}");
            if (mark != RecordRestrictions.None)
                await MarkAsync(arrestId, mark);
            Assert.Equal(mark == RecordRestrictions.None, (await PrepareAsync(connection, arrestId))!.Release.Sends);
        }
    }

    [Fact]
    public async Task An_order_that_no_longer_names_the_arrest_or_names_another_holds_nothing_back()
    {
        var connection = await JailConnectionAsync();
        var arrestId = await ArrestAsync("AR-26-0018");
        var other = await ArrestAsync("AR-26-0019", last: "Other");
        var orderId = await LogOrderAsync(CourtOrderKinds.TexasExpunction, CourtOrders.Remove, arrestId);
        Assert.True((await PrepareAsync(connection, other))!.Release.Sends);
        Assert.False((await PrepareAsync(connection, arrestId))!.Release.Sends);

        var line = Assert.Single((await Send(new GetCourtOrderQuery(orderId)))!.ScopeLines);
        await Send(new RemoveCourtOrderScopeLineCommand(orderId, null, line.Id));
        Assert.True((await PrepareAsync(connection, arrestId))!.Release.Sends);
    }

    [Fact]
    public async Task An_arrest_the_message_is_not_for_is_neither_sent_nor_held_back()
    {
        var connection = await JailConnectionAsync();

        Assert.Null(await PrepareAsync(connection, await ArrestAsync("AR-26-0020", charged: false)));
        Assert.Null(await PrepareAsync(connection, await ArrestAsync("AR-26-0021", answer: ArrestCustodyAnswers.CitedAndReleased, last: "Cited")));
        Assert.Null(await PrepareAsync(connection, await ArrestAsync("AR-26-0022", answer: null, last: "Unsaid")));
        Assert.Null(await PrepareAsync(connection, Guid.NewGuid()));

        // Bound for another jail than the one this connection is for.
        var city = await ArrestAsync("AR-26-0023", facility: await JailAsync("Example City Jail"), last: "City");
        Assert.NotNull(await PrepareAsync(connection, city));
        Assert.Null(await PrepareAsync(connection, city, new ArrestForBookingConditions(FacilityId: await JailAsync())));
    }

    [Fact]
    public async Task An_agency_that_sends_on_approval_sends_no_draft()
    {
        var connection = await JailConnectionAsync();
        var arrestId = await ArrestAsync("AR-26-0024");
        var approved = new ArrestForBookingConditions(ArrestForBookingTrigger.Approved);

        Assert.True((await PrepareAsync(connection, arrestId))!.Release.Sends);
        Assert.Null(await PrepareAsync(connection, arrestId, approved));

        await Send(new OpenArrestCommand(arrestId));
        Assert.True((await PrepareAsync(connection, arrestId, approved))!.Release.Sends);

        // Every other review status, and one there is not yet, is not approved.
        foreach (var status in ReviewStatuses.All.Append("Escalated"))
        {
            await using (var db = CreateDb())
                await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ReviewStatus, status));
            Assert.Equal(status is ReviewStatuses.Approved or ReviewStatuses.NotRequired, await PrepareAsync(connection, arrestId, approved) is not null);
        }
    }

    [Fact]
    public async Task Another_agencys_arrest_is_not_found()
    {
        var arrestId = await ArrestAsync("AR-26-0025");
        var theirs = await ConnectionAsync(InterfaceConnectionStatus.Live, AgencyB, JailKey);

        Assert.Null(await PrepareAsync(theirs, arrestId));
    }

    [Fact]
    public async Task A_deleted_arrest_is_held_back_and_says_so()
    {
        var connection = await JailConnectionAsync();
        var arrestId = await ArrestAsync("AR-26-0026");
        await Send(new SoftDeleteArrestCommand(arrestId));

        Assert.Equal([InterfaceWithheldReason.Deleted], (await PrepareAsync(connection, arrestId))!.Release.Withheld);
    }

    /// <summary>D20: outside Texas nobody has written a table, so a child's or a sealed record is held back and an adult's goes.</summary>
    [Fact]
    public async Task In_a_state_with_no_table_a_childs_arrest_is_held_back_and_no_Texas_code_goes()
    {
        var connection = await JailConnectionAsync();
        var adult = await ArrestAsync("AR-26-0027");
        var child = await ArrestAsync("AR-26-0028", new DateTime(2011, 6, 1), last: "Child");
        await SetSettingAsync(ConfigurationKeys.AgencyState, "OK");

        var sent = (await PrepareAsync(connection, adult))!;
        Assert.True(sent.Release.Sends);
        Assert.Null(sent.Release.Table);
        Assert.DoesNotContain("22990004", Encoding.UTF8.GetString(sent.Message!.Content.Span));
        Assert.Equal([InterfaceWithheldReason.AboutAChild], (await PrepareAsync(connection, child))!.Release.Withheld);
    }

    [Fact]
    public async Task A_record_held_back_from_a_live_connection_is_one_line_however_often_it_is_saved()
    {
        var connection = await JailConnectionAsync();
        var arrestId = await ArrestAsync("AR-26-0030", new DateTime(2011, 6, 1));

        Assert.True(await HoldBackAsync(connection, arrestId));
        Time.Advance(TimeSpan.FromMinutes(5));
        Assert.False(await HoldBackAsync(connection, arrestId));

        var line = Assert.Single(await LedgerAsync());
        Assert.Equal((InterfaceLedgerOutcome.Withheld, arrestId, connection.Id, "TX-1"), (line.Outcome, line.RecordId, line.ConnectionId, line.ReleaseTable));
        Assert.Equal([InterfaceWithheldReason.AboutAChild], line.Reasons);
        Assert.Equal(("Test bench", InterfaceDestinationKind.Jail), (line.Party, line.DestinationKind));
        Assert.Null(line.MessageId);
        Assert.Empty(line.People);
        // Nothing of the arrest but its id: no name, number or date of birth.
        var stored = JsonSerializer.Serialize(line);
        Assert.DoesNotContain(Last, stored);
        Assert.DoesNotContain("AR-26-0030", stored);

        // Another reason is another line: the ledger says when it changed.
        await MarkAsync(arrestId, RecordRestrictions.Sealed);
        Time.Advance(TimeSpan.FromMinutes(5));
        Assert.True(await HoldBackAsync(connection, arrestId));
        Assert.Equal([InterfaceWithheldReason.SealedByOrder, InterfaceWithheldReason.AboutAChild], (await LedgerAsync())[^1].Reasons);
    }

    [Theory]
    [InlineData(InterfaceConnectionStatus.Setup)]
    [InlineData(InterfaceConnectionStatus.Test)]
    [InlineData(InterfaceConnectionStatus.Paused)]
    [InlineData(InterfaceConnectionStatus.Retired)]
    public async Task A_connection_that_is_not_live_held_nothing_back(InterfaceConnectionStatus status)
    {
        var connection = await JailConnectionAsync(status);

        Assert.False(await HoldBackAsync(connection, await ArrestAsync("AR-26-0031", new DateTime(2011, 6, 1))));
        Assert.Empty(await LedgerAsync());
    }

    [Fact]
    public async Task What_went_is_not_a_line_of_what_was_held_back()
    {
        var connection = await JailConnectionAsync();

        Assert.False(await HoldBackAsync(connection, await ArrestAsync("AR-26-0032")));
        Assert.Empty(await LedgerAsync());
    }

    /// <summary>The loopback is a system of the agency's own that says nothing of children's records, so it is told of none.</summary>
    [Fact]
    public async Task The_test_bench_is_sent_an_adults_arrest_and_no_childs()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);

        Assert.True((await PrepareAsync(connection, await ArrestAsync("AR-26-0033")))!.Release.Sends);
        Assert.Equal([InterfaceWithheldReason.AboutAChild],
            (await PrepareAsync(connection, await ArrestAsync("AR-26-0034", new DateTime(2011, 6, 1), last: "Child")))!.Release.Withheld);
    }

    /// <summary>
    /// Family Code 58.008(b)(2): a system of the agency's own may hold a child's record under controls of their own. It is sent the
    /// date of birth it tells the child by, and nothing about a person whose age nobody knows.
    /// </summary>
    [Fact]
    public async Task A_system_that_keeps_childrens_records_apart_is_sent_a_childs_arrest_with_the_date_of_birth()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: ApartKey);

        var sent = (await PrepareAsync(connection, await ArrestAsync("AR-26-0041", new DateTime(2011, 6, 1), last: "Child")))!;
        Assert.True(sent.Release.Sends);
        Assert.Contains("\"date-of-birth\":\"2011-06-01\"", Encoding.UTF8.GetString(sent.Message!.Content.Span));
        Assert.Equal([InterfaceWithheldReason.AgeNotKnown],
            (await PrepareAsync(connection, await ArrestAsync("AR-26-0042", bornKnown: false, last: "Unknown")))!.Release.Withheld);
    }

    /// <summary>
    /// The mark can come from the name record while the arrest's own copy, which is what goes, has no date of birth or an adult's: the
    /// system could not tell that the record is a child's, so it is sent none.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("1990-04-12")]
    [InlineData("2009-12-19")] // 17 the day before the arrest: an adult by the date that would go, whatever they did before.
    public async Task A_childs_arrest_whose_own_copy_does_not_show_a_child_is_held_back_from_a_system_that_keeps_them_apart(string? copied)
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live, connectorKey: ApartKey);
        var arrestId = await ArrestAsync("AR-26-0043", new DateTime(2011, 6, 1), last: "Child");
        Assert.True((await PrepareAsync(connection, arrestId))!.Release.Sends);
        DateTime? born = copied is null ? null : DateTime.Parse(copied, System.Globalization.CultureInfo.InvariantCulture);
        await using (var db = CreateDb())
            await db.ArrestNameSnapshots.IgnoreQueryFilters().Where(s => s.ArrestId == arrestId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.DateOfBirth, born));

        Assert.Equal([InterfaceWithheldReason.AboutAChild], (await PrepareAsync(connection, arrestId))!.Release.Withheld);
    }

    /// <summary>A date of birth that shows a child is enough, whatever the mark says.</summary>
    [Fact]
    public async Task An_arrest_whose_copy_shows_a_child_is_a_childs_without_the_mark()
    {
        var arrestId = await ArrestAsync("AR-26-0044", new DateTime(2011, 6, 1), last: "Child");
        await using (var db = CreateDb())
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().Where(r => r.RecordId == arrestId).ExecuteDeleteAsync();

        Assert.Equal([InterfaceWithheldReason.AboutAChild], (await PrepareAsync(await JailConnectionAsync(), arrestId))!.Release.Withheld);
    }

    /// <summary>What changes while the content is being read is seen by the decision, which is made after it.</summary>
    [Fact]
    public async Task What_comes_between_the_reading_and_the_decision_holds_the_message_back()
    {
        var connection = await JailConnectionAsync();
        var arrestId = await ArrestAsync("AR-26-0045");
        async Task<InterfacePrepared?> WhileReadAsync(Func<Task> change) => await AsTheHost(async () =>
        {
            using var scope = Provider.CreateScope();
            return await InterfaceOutbound.PrepareAsync(scope.ServiceProvider.GetRequiredService<IApplicationDbContext>(), new Meanwhile(change),
                connection, ConnectorOf(connection), Booking, Any, arrestId, CancellationToken.None);
        });

        Assert.NotNull((await WhileReadAsync(() => Task.CompletedTask))!.Message);

        // The arrest itself changed: what was read is no longer what the decision is about, and the next look has it whole.
        Assert.Null(await WhileReadAsync(async () =>
        {
            await using var db = CreateDb();
            await db.Arrests.IgnoreQueryFilters().Where(a => a.Id == arrestId).ExecuteUpdateAsync(s => s.SetProperty(a => a.Version, a => a.Version + 1));
        }));
        var held = (await WhileReadAsync(() => MarkAsync(arrestId, RecordRestrictions.Sealed)))!;
        Assert.Null(held.Message);
        Assert.Equal([InterfaceWithheldReason.SealedByOrder], held.Release.Withheld);
    }

    /// <summary>The agency's name is asked for after the arrest was read and before the facts are: where something can come between.</summary>
    private sealed class Meanwhile(Func<Task> change) : ICaseAssigneeDirectory
    {
        public Task<IReadOnlyList<CaseAssigneeDto>> GetAssigneesAsync(Guid agencyId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> CanHoldCasesAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task<string?> GetAgencyNameAsync(Guid agencyId, CancellationToken cancellationToken = default)
        {
            await change();
            return "Example Police Department";
        }
    }

    [Fact]
    public async Task A_message_type_the_connector_does_not_send_is_refused()
    {
        var connection = await ConnectionAsync(InterfaceConnectionStatus.Live);
        var arrestId = await ArrestAsync("AR-26-0035");
        using var scope = Provider.CreateScope();
        var services = scope.ServiceProvider;

        await Assert.ThrowsAsync<ArgumentException>(() => InterfaceOutbound.PrepareAsync(
            services.GetRequiredService<IApplicationDbContext>(), services.GetRequiredService<ICaseAssigneeDirectory>(),
            connection, ConnectorOf(connection), InterfaceMessageTypes.LoopbackTest, Any, arrestId, CancellationToken.None));
    }
}
