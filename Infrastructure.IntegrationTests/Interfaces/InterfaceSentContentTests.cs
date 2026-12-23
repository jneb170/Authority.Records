using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Shared.Infrastructure.Interfaces.Connectors;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// What a message to another system said (roadmap 1G.0 PR 12b, D32): kept encrypted from before it leaves until the agency's days are over, and opened only by
/// who may open content and see the record, and every person in it, now.
/// </summary>
public sealed class InterfaceSentContentTests : InterfaceDeliveryHarness
{
    private static readonly HashSet<string> All = [.. Permissions.Agency];

    private Task<InterfaceSentContentDto?> OpenAsync(InterfaceLedgerEntry line, Guid? record = null) =>
        Send(new GetInterfaceSentContentQuery(line.Id, RestrictableRecordTypes.Arrest, record ?? line.RecordId));

    private async Task<List<InterfaceSentContent>> KeptAsync()
    {
        await using var db = CreateDb();
        return await db.InterfaceSentContents.IgnoreQueryFilters().AsNoTracking().OrderBy(c => c.HandedOverUtc).ToListAsync();
    }

    private async Task<InterfaceLedgerEntry> SentLineAsync(string number)
    {
        await ArrestAsync(number);
        await DeliverAsync();
        return (await LedgerAsync()).Last();
    }

    [Fact]
    public async Task What_left_is_kept_encrypted_and_opens_as_its_fields_by_name()
    {
        var connection = await SendingAsync();
        var line = await SentLineAsync("AR-26-0801");

        var kept = Assert.Single(await KeptAsync());
        Assert.Equal((line.MessageId, line.RecordId, AgencyA, Now), (kept.MessageId, kept.RecordId, kept.AgencyId, kept.HandedOverUtc));
        Assert.DoesNotContain(Last, Encoding.UTF8.GetString(kept.Protected));
        Assert.Equal(ArrivedAt(connection).Single(), Encoding.UTF8.GetString(
            await FieldKeys.Protector.RevealAsync(kept.Protected, InterfaceSentContent.ProtectionContext(kept.MessageId))));
        // Moved to another message's row, it does not open.
        await Assert.ThrowsAnyAsync<FieldProtectionException>(() => FieldKeys.Protector.RevealAsync(kept.Protected, InterfaceSentContent.ProtectionContext(Guid.NewGuid())));

        ActWith(All);
        var opened = (await OpenAsync(line))!;
        Assert.Equal((line.Id, Booking.Name, "Test bench", line.AtUtc), (opened.EntryId, opened.MessageType, opened.Party, opened.AtUtc));
        Assert.Equal(Last, Assert.Single(opened.Fields, f => f.Name == Booking.Field(ArrestForBookingMessage.LastName)!.Name).Value);
        var charges = Assert.Single(opened.Lists);
        Assert.Equal("Charges", charges.Name);
        Assert.Contains(Assert.Single(charges.Items), f => f.Value == "2");
        // Every field that the ledger says left, and no other.
        Assert.Equal(line.Fields.Select(k => Booking.Field(k)!.Name).Distinct().Order(), opened.Fields.Concat(charges.Items[0]).Select(f => f.Name).Distinct().Order());

        var shown = Assert.Single((await Send(new GetInterfaceLedgerPageQuery())).Items);
        Assert.Equal(Now.AddDays(ConfigurationKeys.DefaultInterfaceContentDays), shown.ContentKeptUntilUtc);
        // That it is gone early can say that an order took it, so who may not open it is told nothing of it.
        ActWith(All.Except([Permissions.InterfaceContent]).ToHashSet());
        Assert.Null(Assert.Single((await Send(new GetInterfaceLedgerPageQuery())).Items).ContentKeptUntilUtc);
        AssertNoLogLineHoldsTheContent();
    }

    [Fact]
    public async Task A_message_handed_over_twice_is_kept_once_and_a_correction_beside_it()
    {
        var connection = await SendingAsync();
        var arrest = await ArrestAsync("AR-26-0802");
        Loopback.Script(connection.Id, new LoopbackStep(LoopbackAnswer.NoAnswer));
        await DeliverAsync();
        var first = Assert.Single(await KeptAsync());
        await DeliverAsync(TimeSpan.FromMinutes(1));
        var again = Assert.Single(await KeptAsync());
        Assert.Equal((first.Id, Now), (again.Id, again.HandedOverUtc));

        await CorrectAsync(arrest, 5);
        await DeliverAsync();
        Assert.Equal(2, (await KeptAsync()).Count);
    }

    [Fact]
    public async Task Who_may_open_content_still_opens_only_what_they_may_see_now()
    {
        await SendingAsync();
        var line = await SentLineAsync("AR-26-0803");

        ActWith(All.Except([Permissions.InterfaceContent]).ToHashSet());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => OpenAsync(line));

        ActWith(All);
        Assert.Null(await OpenAsync(line, Guid.NewGuid()));
        Assert.Null(await Send(new GetInterfaceSentContentQuery(Guid.NewGuid(), RestrictableRecordTypes.Arrest, line.RecordId)));
        Assert.Null(await Send(new GetInterfaceSentContentQuery(line.Id, RestrictableRecordTypes.Incident, line.RecordId)));

        // Marked since it left: as if it were not there.
        await SetMarksAsync(line.RecordId, RecordRestrictions.Internal);
        ActAs(UserB, AgencyA);
        ActWith(All.Except([Permissions.RestrictedInternal]).ToHashSet());
        Assert.Null(await OpenAsync(line));
        await SetMarksAsync(line.RecordId, RecordRestrictions.Sealed);
        ActWith(All.Except([Permissions.CourtOrderCarryOut]).ToHashSet());
        Assert.Null(await OpenAsync(line));

        // An order of nondisclosure leaves the message with its record, for who may see such records.
        await SetSettingAsync(ConfigurationKeys.NondisclosureAccess, NondisclosureAccesses.PermissionOnly);
        await SetMarksAsync(line.RecordId, RecordRestrictions.Nondisclosed);
        ActWith(All.Except([Permissions.RestrictedNondisclosure]).ToHashSet());
        Assert.Null(await OpenAsync(line));
        ActWith(All);
        Assert.NotNull(await OpenAsync(line));

        await SetMarksAsync(line.RecordId, RecordRestrictions.None);
        ActAs(UserB, AgencyB);
        Assert.Null(await OpenAsync(line));
    }

    /// <summary>The message shows the arrested person and the charges, so opening it opens the record (roadmap 1.3, D22).</summary>
    [Fact]
    public async Task Opening_the_message_of_a_restricted_record_writes_the_row_of_one_that_was_opened()
    {
        await SendingAsync();
        var line = await SentLineAsync("AR-26-0806");
        ActWith(All);
        Assert.NotNull(await OpenAsync(line));
        Assert.Empty(await AuditRowsAsync(IRestrictedRecordAccessLog.Opened));

        await SetMarksAsync(line.RecordId, RecordRestrictions.Sensitive);
        Assert.NotNull(await OpenAsync(line));
        var row = Assert.Single(await AuditRowsAsync(IRestrictedRecordAccessLog.Opened));
        Assert.Equal((line.RecordId, UserA), (row.AggregateId, row.UserId));
        Assert.All(await AuditRowsAsync(nameof(GetInterfaceSentContentQuery)), r => Assert.Equal(line.RecordId, r.AggregateId));
        Assert.NotEmpty(await AuditRowsAsync(nameof(GetInterfaceSentContentQuery)));
    }

    [Fact]
    public async Task A_message_that_names_a_person_the_reader_may_not_see_is_refused()
    {
        await SendingAsync();
        var line = await SentLineAsync("AR-26-0804");
        var person = Assert.Single(line.People).NameId;
        await using (var db = CreateDb())
        {
            db.Set<RestrictedRecord>().Add(RestrictedRecord.HeldForCourtOrder(person, JurisdictionId, AgencyA, MasterIndexTypes.Name, Now));
            await db.SaveChangesAsync();
        }

        foreach (var without in new[] { Permissions.CourtOrderCarryOut, Permissions.NameRead })
        {
            ActWith(All.Except([without]).ToHashSet());
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => OpenAsync(line));
        }
        ActWith(All);
        Assert.NotNull(await OpenAsync(line));
    }

    [Fact]
    public async Task A_record_that_was_held_back_has_no_message_to_open_and_one_that_cannot_be_read_says_so()
    {
        await SendingAsync();
        await ArrestAsync("AR-26-0805", new DateTime(2011, 6, 1), last: "Child");
        await DeliverAsync();
        var withheld = Assert.Single(await LedgerAsync());
        ActWith(All);
        Assert.Equal("interface.ledger.not-sent", (await Assert.ThrowsAsync<DomainException>(() => OpenAsync(withheld))).Code);
        Assert.Empty(await KeptAsync());

        var line = await SentLineAsync("AR-26-0806");
        await using (var db = CreateDb())
            await db.InterfaceSentContents.IgnoreQueryFilters().ExecuteUpdateAsync(set => set.SetProperty(c => c.Protected, new byte[] { 1, 2, 3 }));
        Assert.Equal("interface.message.unopened", (await Assert.ThrowsAsync<DomainException>(() => OpenAsync(line))).Code);
    }

    [Fact]
    public async Task What_left_is_deleted_after_the_agencys_days_and_the_ledger_keeps_that_it_did()
    {
        await SendingAsync();
        var line = await SentLineAsync("AR-26-0807");

        Time.Advance(TimeSpan.FromDays(ConfigurationKeys.DefaultInterfaceContentDays) - TimeSpan.FromMinutes(1));
        Assert.Equal((0, 0), await RunCleanerAsync());
        Assert.Single(await KeptAsync());
        Time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal((1, 0), await RunCleanerAsync());

        Assert.Empty(await KeptAsync());
        ActWith(All);
        Assert.Null(Assert.Single((await Send(new GetInterfaceLedgerPageQuery())).Items).ContentKeptUntilUtc);
        var gone = await Assert.ThrowsAsync<DomainException>(() => OpenAsync(line));
        Assert.Equal(("interface.message.content-gone", "What the message said is no longer kept."), (gone.Code, gone.Message));
        AssertNoLogLineHoldsTheContent();
    }
}
