using Authority.Records.Testing;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Commands.RebuildReadModels;
using Modules.Records.Application.Arrests.Queries.GetArrestById;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Names.Commands.RecordNameDescriptors;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The check after a restore, of orders that seal (roadmap 1.20 PR 7b-2; decision D29 and amendment B6 of
/// <c>Documents/specs/3.3-sealing-and-expunction.md</c>): the seal is put on again from the journal, with what it emptied of a name; the order is carried
/// out again, or written again; and a lift that the backup lost is never done again by the system, only told and left to a custodian of records.
/// </summary>
public sealed class CourtOrderSealRestoreTests : CourtOrderSealHarness
{
    public CourtOrderSealRestoreTests() => AsCustodian();

    private async Task<AuditLogReadModel> SaidAsync(Guid orderId) =>
        Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredSealsSet && a.AggregateId == orderId);

    [Fact]
    public async Task After_a_backup_from_before_the_seal_the_check_seals_again_empties_the_names_fields_again_and_carries_the_order_out_again()
    {
        var r = await ArrestAsync();
        var contact = await ContactAsync(r.NameId);
        await SetNameFieldsAsync(r.NameId, Fbi, local: "L-4471");
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(orderId);
        var ofContact = await SealingAsync((CourtOrders.FieldContactRecord, contact));
        BackUp();
        await CarryOutAsync(orderId);
        await CarryOutAsync(ofContact);
        var journal = await JournalAsync();

        await RestoreAsync();
        Assert.Equal((None, None, Fbi), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contact), (await NameAsync(r.NameId)).FbiNumber));
        var report = await CheckAsync();

        Assert.Equal((0, 0, 2, false), (report.Unresolved, report.Held, report.MarksSet, report.NeedsAttention));
        Assert.Equal((Sealed, Sealed), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contact)));
        // What the seal had emptied is emptied again, and the order's line keeps it for a lift (B7).
        var name = await NameAsync(r.NameId);
        Assert.Equal((null, null), (name.FbiNumber, name.LocalNumber));
        var order = await OrderInDbAsync(orderId);
        Assert.True(order is { Status: CourtOrders.CarriedOut, CarriedOutAtUtc: not null, IsLifted: false, IsLiftToRepeat: false });
        var line = Assert.Single(order.ScopeLines);
        Assert.Equal((CourtOrders.Seal, true, journal.Single(e => e.OrderId == orderId).Id), (line.Disposition, line.WasSealed, line.JournalEntryId));
        Assert.Equal(new[] { Fbi, "L-4471" }, line.NameFields.Select(f => f.Kept).Order());

        // Each order is told of once, by a row that names the order alone and says nothing of a record or a person.
        var said = await SaidAsync(orderId);
        Assert.Contains("sealed again", said.Message, StringComparison.Ordinal);
        Assert.Contains("carried out again", said.Message, StringComparison.Ordinal);
        IdentifierLeakAssert.NotInText(said.Message + said.Payload, Fbi, "L-4471");
        Assert.Contains("sealed again", (await SaidAsync(ofContact)).Message, StringComparison.Ordinal);
        Assert.Equal(2, (await RowsOfTheCheckAsync()).Count);
        Assert.DoesNotContain(await AlertsAsync(), a => a.Detail!.Contains("removed", StringComparison.Ordinal));

        // Closed to everybody but a custodian again, whoever carries court orders out included.
        AsClerk();
        Assert.Null(await Send(new GetArrestByIdQuery(r.ArrestId)));
        Assert.Null(await Send(new GetCourtOrderQuery(orderId)));
        AsCustodian();
        Assert.NotNull(await Send(new GetArrestByIdQuery(r.ArrestId)));

        // The next check finds everything as it should be, and says nothing more.
        Assert.Equal((0, 0, false), ((await CheckAsync()).MarksSet, (await CheckAsync()).Unresolved, (await CheckAsync()).NeedsAttention));
        Assert.Equal(2, (await RowsOfTheCheckAsync()).Count);

        // And the orders can be lifted as any other: the name gets its numbers back with the last record of the person that was sealed.
        await LiftSealAsync(orderId);
        Assert.Equal((None, null), (await MarksOfAsync(r.ArrestId), (await NameAsync(r.NameId)).FbiNumber));
        AsCustodian();
        await LiftSealAsync(ofContact);
        Assert.Equal((None, Fbi, "L-4471"), (await MarksOfAsync(contact), (await NameAsync(r.NameId)).FbiNumber, (await NameAsync(r.NameId)).LocalNumber));
    }

    [Fact]
    public async Task A_name_shows_no_description_of_a_record_that_the_check_sealed_again()
    {
        var r = await ArrestAsync();
        await Send(new LinkNameInvolvementCommand(InvolvementOwnerTypes.Incident, r.IncidentId, r.NameId, await RoleAsync(PicklistTypes.NameInvolvementRole, "Suspect")));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-400), 70, 160, null, null, null));
        await Send(new RecordNameDescriptorsCommand(r.NameId, DateTime.UtcNow.Date.AddDays(-30), 71, 185, null, null, null, InvolvementOwnerTypes.Arrest, r.ArrestId));
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId);

        await RestoreAsync();
        Assert.Equal((71, 185), ((await NameAsync(r.NameId)).HeightInches, (await NameAsync(r.NameId)).WeightLbs));
        Assert.False((await CheckAsync()).NeedsAttention);

        Assert.Equal((70, 160), ((await NameAsync(r.NameId)).HeightInches, (await NameAsync(r.NameId)).WeightLbs));
    }

    [Fact]
    public async Task An_order_that_the_backup_does_not_have_is_written_again_with_the_records_it_sealed_for_a_custodian_alone()
    {
        var r = await ArrestAsync();
        BackUp();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Seal), (CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Exempt));
        await CarryOutAsync(orderId);
        var number = (await OrderInDbAsync(orderId)).Number;

        await RestoreAsync();
        var report = await CheckAsync();

        Assert.Equal((0, 1, false), (report.Unresolved, report.MarksSet, report.NeedsAttention));
        Assert.Equal((Sealed, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        var order = await OrderInDbAsync(orderId);
        Assert.Equal((CourtOrders.Seal, CourtOrderKinds.TexasJuvenileSealing, number, CourtOrders.CarriedOut), (order.Effect, order.KindCode, order.Number, order.Status));
        // The journal has no entry of a line that exempted its record: that one is on the paper alone, and the row says so.
        var line = Assert.Single(order.ScopeLines);
        Assert.Equal((CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Seal, true), (line.RecordType, line.RecordId, line.Disposition, line.WasSealed));
        var said = await SaidAsync(orderId);
        Assert.Contains("written again", said.Message, StringComparison.Ordinal);
        Assert.Contains("exempted", said.Message, StringComparison.Ordinal);

        // An order that sealed is a custodian's alone (D21), written again or not.
        AsClerk();
        Assert.Null(await Send(new GetCourtOrderQuery(orderId)));
        AsCustodian();
        Assert.NotNull(await Send(new GetCourtOrderQuery(orderId)));
        await LiftSealAsync(orderId);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
    }

    /// <summary>
    /// The journal says that the order was lifted, and the backup is from before that. Nothing is lifted on the journal's word (B6): the records stay
    /// sealed, somebody is told once, the check goes on saying that something is left, and the order waits among the open ones for a custodian.
    /// </summary>
    [Fact]
    public async Task A_lift_that_the_backup_lost_is_never_done_again_by_the_check_and_waits_for_a_custodian()
    {
        var r = await ArrestAsync();
        var orderId = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await LiftSealAsync(orderId);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
        var lifted = (await JournalAsync()).Single(e => e.Disposition == CourtOrderJournalEntry.Lifted).Id;

        await RestoreAsync();
        var report = await CheckAsync();

        Assert.Equal((1, 0, true), (report.Unresolved, report.Held, report.NeedsAttention));
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        var order = await OrderInDbAsync(orderId);
        Assert.True(order is { IsLifted: false, IsLiftToRepeat: true });
        Assert.Equal((lifted, null, null), (order.Lift!.JournalEntryId, order.Lift.AskedAtUtc, order.Lift.Authority));
        var said = await SaidAsync(orderId);
        Assert.Contains("a custodian of records lifts the order again", said.Message, StringComparison.Ordinal);
        Assert.Single(await AlertsAsync());

        // Told once, and left to do at every check until it is done.
        Assert.True((await CheckAsync()).NeedsAttention);
        Assert.Single(await RowsOfTheCheckAsync());

        // The custodian finds it among the open orders; nobody else is shown an order that sealed.
        var listed = Assert.Single((await Send(new GetCourtOrdersQuery())).Items, o => o.Id == orderId);
        Assert.True(listed.LiftToRepeat);
        var shown = (await GetAsync(orderId)).Lift!;
        Assert.Equal((true, null, null, false), (shown.ToRepeat, shown.Asked, shown.LiftedAtUtc, shown.CanBeConfirmedByCaller));
        AsClerk();
        Assert.DoesNotContain((await Send(new GetCourtOrdersQuery())).Items, o => o.Id == orderId);
        AsCustodian();

        // Nothing waits to be confirmed until a custodian has asked again, by the paper. Taking the request back leaves what the journal says.
        var version = Guid.Parse((await GetAsync(orderId)).Version);
        ActAs(Supervisor, AgencyA);
        Assert.Equal("court-order.status", (await Assert.ThrowsAsync<DomainException>(() => Send(new ConfirmCourtOrderLiftCommand(orderId, version)))).Code);
        AsCustodian();
        await Send(new LiftCourtOrderCommand(orderId, null, VacatedSeal));
        await Send(new CancelCourtOrderLiftCommand(orderId, null));
        Assert.True((await OrderInDbAsync(orderId)).IsLiftToRepeat);

        await LiftSealAsync(orderId);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
        Assert.True((await OrderInDbAsync(orderId)) is { IsLifted: true, IsLiftToRepeat: false });
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.False(Assert.Single((await Send(new GetCourtOrdersQuery())).Items, o => o.Id == orderId).LiftToRepeat);
    }

    [Fact]
    public async Task From_before_it_was_carried_out_an_order_that_was_lifted_since_is_sealed_again_and_its_lift_left_to_a_custodian()
    {
        var r = await ArrestAsync();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId);
        await LiftSealAsync(orderId);

        await RestoreAsync();
        var report = await CheckAsync();

        Assert.Equal((1, 1, true), (report.Unresolved, report.MarksSet, report.NeedsAttention));
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        Assert.True((await OrderInDbAsync(orderId)) is { Status: CourtOrders.CarriedOut, IsLifted: false, IsLiftToRepeat: true });
        var said = (await SaidAsync(orderId)).Message!;
        Assert.Contains("sealed again", said, StringComparison.Ordinal);
        Assert.Contains("a custodian of records lifts the order again", said, StringComparison.Ordinal);

        await LiftSealAsync(orderId);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
        Assert.False((await CheckAsync()).NeedsAttention);
    }

    /// <summary>The longest that is said of one order: all of it fits the row, and the checks after it find that it was said.</summary>
    [Fact]
    public async Task An_order_written_again_that_was_lifted_since_is_told_of_once_and_in_full()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        BackUp();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(orderId);
        await CarryOutAsync(orderId);
        await LiftSealAsync(orderId);

        await RestoreAsync();
        // Its number is another order's now.
        var another = await SealingAsync((CourtOrders.ArrestRecord, (await ArrestAsync("AR-26-CO9", "Greer", "Hollis")).ArrestId));
        Assert.Equal(2, (await JournalAsync()).Count);
        for (var i = 0; i < 3; i++)
            Assert.True((await CheckAsync()).NeedsAttention);

        var said = Assert.Single(await RowsOfTheCheckAsync());
        Assert.Equal((IntegrityActions.RestoredSealsSet, orderId), (said.ActionType, said.AggregateId));
        foreach (var part in new[] { "sealed again", "emptied again", "written again with the records it sealed alone", "a custodian of records lifts the order again", "it has a new one." })
            Assert.Contains(part, said.Message, StringComparison.Ordinal);
        Assert.Single(await AlertsAsync());
        Assert.NotEqual((await OrderInDbAsync(another)).Number, (await OrderInDbAsync(orderId)).Number);
    }

    /// <summary>
    /// A rebuild of the read models would write back what it read of the record before its seal (B15 h). While one runs the check seals nothing: it hides the
    /// record from everybody but those who carry court orders out, and the next check seals it and takes that off.
    /// </summary>
    [Fact]
    public async Task While_the_read_models_are_rebuilt_the_record_is_hidden_and_the_next_check_seals_it()
    {
        var r = await ArrestAsync();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();

        CourtOrderRestoreReport report;
        using (RebuildReadModelsHandler.Begin(JurisdictionId))
            report = await CheckAsync();

        Assert.Equal((1, 1, true), (report.Unresolved, report.Held, report.NeedsAttention));
        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(r.ArrestId));
        Assert.Null((await OrderInDbAsync(orderId)).CarriedOutAtUtc);

        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        Assert.NotNull((await OrderInDbAsync(orderId)).CarriedOutAtUtc);
    }

    [Fact]
    public async Task A_seal_that_an_order_of_the_backup_still_holds_is_left_alone_and_a_value_entered_since_is_not_emptied_again()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(orderId);
        await CarryOutAsync(orderId);
        // The agency gave the person a number again after the seal, and the backup has it.
        await SetNameFieldsAsync(r.NameId, "999111AA2");
        BackUp();
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((0, 0, false), (report.Unresolved, report.MarksSet, report.NeedsAttention));
        Assert.Equal((Sealed, "999111AA2"), (await MarksOfAsync(r.ArrestId), (await NameAsync(r.NameId)).FbiNumber));
        Assert.Empty(await RowsOfTheCheckAsync());
    }

    // ---- Entries that cannot be relied on ----

    /// <summary>Of two entries of an order, one cannot be relied on: the other record is sealed, that one hidden, and nothing is written on the order.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_that_sealed_with_an_entry_in_doubt_seals_what_it_can_hides_the_rest_and_is_told_once(bool isInBackup)
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        if (!isInBackup)
            BackUp();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await ClearEveryNameFieldAsync(orderId);
        if (isInBackup)
            BackUp();
        await CarryOutAsync(orderId);
        await RewriteAsync(format: 99, of: (await JournalAsync()).Single(e => e.Content.Contains(r.IncidentId.ToString(), StringComparison.OrdinalIgnoreCase)));
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((Sealed, RecordRestrictions.HeldForCourtOrder), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
        await using (var db = CreateDb())
        {
            var order = await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId);
            Assert.Equal(isInBackup ? CourtOrders.Confirmed : null, order?.Status);
        }
        Assert.True(report.NeedsAttention);
        var said = Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredSealsSet);
        Assert.Contains(isInBackup ? "not-carried-out,name-fields" : "not-in-register,name-fields", said.Payload, StringComparison.Ordinal);
        var rows = (await RowsOfTheCheckAsync()).Count;
        for (var i = 0; i < 2; i++)
            Assert.True((await CheckAsync()).NeedsAttention);
        Assert.Equal(rows, (await RowsOfTheCheckAsync()).Count);
        Assert.Equal((Sealed, RecordRestrictions.HeldForCourtOrder), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId)));
    }

    /// <summary>The only entry of the seal cannot be relied on, with a sound lift or none: the record is hidden, somebody is told, and it settles.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Of_an_order_whose_only_entry_is_in_doubt_the_record_is_hidden_after_a_restore_and_nobody_loses_it_without_one(bool isInBackup, bool lifted)
    {
        var r = await ArrestAsync();
        if (!isInBackup)
            BackUp();
        var orderId = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        if (isInBackup)
            BackUp();
        await CarryOutAsync(orderId);
        if (lifted)
            await LiftSealAsync(orderId);
        await RewriteAsync(format: 99, of: (await JournalAsync()).Single(e => e.Disposition != CourtOrderJournalEntry.Lifted));
        // Without a restore nobody loses the record over the journal, lifted or not.
        Assert.Equal(lifted ? None : Sealed, await MarksOfAsync(r.ArrestId));
        await CheckAsync();
        Assert.Equal(lifted ? None : Sealed, await MarksOfAsync(r.ArrestId));

        await RestoreAsync();
        for (var i = 0; i < 3; i++)
        {
            Assert.True((await CheckAsync()).NeedsAttention);
            Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(r.ArrestId));
        }
        var rows = await RowsOfTheCheckAsync();
        Assert.Equal(rows.Count, rows.Select(a => (a.ActionType, a.Message)).Distinct().Count());
        Assert.InRange(rows.Count, 1, 2);
    }

    [Fact]
    public async Task A_lift_in_doubt_of_an_order_that_sealed_leaves_it_sealed_and_is_told_once()
    {
        var r = await ArrestAsync();
        var orderId = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await LiftSealAsync(orderId);
        await RewriteAsync(format: 99, of: (await JournalAsync()).Single(e => e.Disposition == CourtOrderJournalEntry.Lifted));
        Assert.False((await CheckAsync()).NeedsAttention); // the register says that it was lifted
        await RestoreAsync();

        for (var i = 0; i < 2; i++)
            Assert.True((await CheckAsync()).NeedsAttention);

        Assert.Equal(Sealed, await MarksOfAsync(r.ArrestId));
        Assert.True((await OrderInDbAsync(orderId)) is { IsLifted: false });
        var said = Assert.Single(await RowsOfTheCheckAsync());
        Assert.Contains("lift-in-doubt", said.Payload, StringComparison.Ordinal);
        await LiftSealAsync(orderId);
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
    }

    /// <summary>The value one order kept went to another at the lift; a backup from before both, and the check, and both lifted again.</summary>
    [Fact]
    public async Task From_before_two_orders_that_sealed_records_of_one_person_each_keeps_what_it_emptied_and_the_first_is_lifted_again()
    {
        var r = await ArrestAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        var contact = await ContactAsync(r.NameId);
        BackUp();
        var one = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(one);
        await CarryOutAsync(one);
        var two = await SealedAsync((CourtOrders.FieldContactRecord, contact));
        await LiftSealAsync(one);
        await RestoreAsync();

        for (var i = 0; i < 2; i++)
        {
            Assert.True((await CheckAsync()).NeedsAttention);
            Assert.Equal((Sealed, Sealed), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contact)));
            Assert.Null((await NameAsync(r.NameId)).FbiNumber);
        }
        Assert.Equal(2, (await RowsOfTheCheckAsync()).Count);
        await LiftSealAsync(one);
        Assert.Null((await NameAsync(r.NameId)).FbiNumber);
        Assert.False((await CheckAsync()).NeedsAttention);
        await LiftSealAsync(two);
        Assert.Equal(Fbi, (await NameAsync(r.NameId)).FbiNumber);
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal((None, None), (await MarksOfAsync(r.ArrestId), await MarksOfAsync(contact)));
    }
}
