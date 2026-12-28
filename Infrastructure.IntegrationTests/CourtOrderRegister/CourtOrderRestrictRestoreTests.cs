using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The check after a restore and the orders of nondisclosure (roadmap 1.20 PR 6b, D15, D20, D29): a backup brings no record of theirs back, and
/// is without their marks, their lifts, or the orders themselves.
/// </summary>
public sealed class CourtOrderRestrictRestoreTests : CourtOrderRestoreHarness
{
    private const RecordRestrictions Marked = RecordRestrictions.Nondisclosed;
    private const RecordRestrictions None = RecordRestrictions.None;

    private async Task<(Record Record, Guid OrderId)> ConfirmedAsync()
    {
        var r = await ArrestAsync();
        return (r, await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId)));
    }

    private async Task<(RecordRestrictions Arrest, RecordRestrictions Incident)> MarksAsync(Record r) =>
        (await MarksOfAsync(r.ArrestId), await MarksOfAsync(r.IncidentId));

    private async Task<CourtOrder?> OrderAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return await db.CourtOrders.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(o => o.Id == orderId);
    }

    private async Task<List<CourtOrderJournalEntry>> EntriesAsync()
    {
        await using var accounts = CreateAccountsDb();
        return await accounts.CourtOrderJournalEntries.AsNoTracking().OrderBy(e => e.WrittenAtUtc).ToListAsync();
    }

    private async Task<string> SaidAsync() => Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredMarksSet).Message!;

    /// <summary>A check after which nothing is left to do or to say.</summary>
    private async Task AssertSettledAsync(int entries)
    {
        var before = await ContentAsync();
        Assert.Equal(new CourtOrderRestoreReport(entries, 0, 0, 0, 0), await CheckAsync());
        Assert.Equal(before, await ContentAsync());
    }

    [Fact]
    public async Task Without_a_restore_the_check_changes_nothing()
    {
        var (r, orderId) = await ConfirmedAsync();
        await CarryOutAsync(orderId);
        await AssertSettledAsync(entries: 2);
        await LiftAsync(orderId);
        await AssertSettledAsync(entries: 3);
        Assert.Equal((None, None), await MarksAsync(r));
        Assert.Empty(await RowsOfTheCheckAsync());
    }

    [Fact]
    public async Task A_backup_from_before_the_order_was_carried_out_gets_its_marks_and_the_order_its_end()
    {
        var (r, orderId) = await ConfirmedAsync();
        await IssueReleaseCopyAsync(await DraftReleaseCopyAsync(r.IncidentId));
        BackUp();
        await CarryOutAsync(orderId);
        var was = (await OrderAsync(orderId))!;
        await RestoreAsync();
        Assert.Equal((None, None), await MarksAsync(r));

        // A host that only serves says so, and writes nothing.
        var before = await ContentAsync();
        Assert.Equal(new CourtOrderRestoreReport(2, 0, 2, 0, 0), await Check.LookAsync(CancellationToken.None));
        Assert.Equal(before, await ContentAsync());

        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0, MarksSet: 1), await CheckAsync());

        Assert.Equal((Marked, Marked), await MarksAsync(r));
        var order = (await OrderAsync(orderId))!;
        Assert.Equal((CourtOrders.CarriedOut, (Guid?)null), (order.Status, order.CarriedOutByUserId));
        Assert.Equal(was.ScopeLines.OrderBy(l => l.Id).Select(l => (l.Id, l.JournalEntryId)), order.ScopeLines.OrderBy(l => l.Id).Select(l => (l.Id, l.JournalEntryId)));
        await using (var db = CreateDb())
        {
            Assert.Equal(2, await db.CourtOrderStoreCounts.IgnoreQueryFilters().CountAsync(c => c.OrderId == orderId && c.Store == "RestrictedRecords"));
            Assert.Equal(1, await db.CourtOrderCopiesLeft.IgnoreQueryFilters().CountAsync(c => c.OrderId == orderId && c.Kind == CourtOrders.ReleasedCopy));
        }
        var said = Assert.Single(await RowsOfTheCheckAsync());
        Assert.Equal((AuditCategories.Integrity, IntegrityActions.RestoredMarksSet, orderId, "Critical"), (said.Category, said.ActionType, said.AggregateId, said.Severity));
        foreach (var never in new[] { r.ArrestId, r.IncidentId, r.NameId })
            Assert.DoesNotContain(never.ToString(), said.Message + said.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.Single(await AlertsAsync());
        await AssertSettledAsync(entries: 2);
        await LiftAsync(orderId);
        Assert.Equal((None, None), await MarksAsync(r));
    }

    [Fact]
    public async Task An_order_the_backup_does_not_have_is_written_again_so_that_it_can_be_lifted()
    {
        var r = await ArrestAsync();
        BackUp();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(orderId);
        var was = (await OrderAsync(orderId))!;
        await RestoreAsync();

        Assert.Equal(1, (await CheckAsync()).MarksSet);

        Assert.Equal((Marked, Marked), await MarksAsync(r));
        var order = (await OrderAsync(orderId))!;
        Assert.Equal((was.DisplayNumber, was.KindCode, was.Effect, CourtOrders.CarriedOut, string.Empty, (string?)null),
            (order.DisplayNumber, order.KindCode, order.Effect, order.Status, order.SubjectName, order.CauseNumber));
        Assert.Equal(was.ScopeLines.OrderBy(l => l.Id).Select(l => (l.Id, l.RecordType, l.RecordId, l.Disposition, l.PersonNameId, l.JournalEntryId)),
            order.ScopeLines.OrderBy(l => l.Id).Select(l => (l.Id, l.RecordType, l.RecordId, l.Disposition, l.PersonNameId, l.JournalEntryId)));
        Assert.Contains("It was written again with its records alone", await SaidAsync(), StringComparison.Ordinal);
        // The backup's counter is older than the order: the next one does not get its number.
        Assert.Equal(was.Number + 1, (await OrderAsync(await LogAsync(null)))!.Number);
        await AssertSettledAsync(entries: 2);
        await LiftAsync(orderId);
        Assert.Equal((None, None), await MarksAsync(r));
        Assert.Equal(Vacated, (await GetAsync(orderId)).Lift!.Authority);
    }

    [Fact]
    public async Task An_order_whose_number_was_given_again_since_is_written_with_a_new_one()
    {
        var r = await ArrestAsync();
        BackUp();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        var number = (await OrderAsync(orderId))!.Number;
        await RestoreAsync();
        var since = await LogAsync(null); // before anybody checked
        Assert.Equal(number, (await OrderAsync(since))!.Number);

        await CheckAsync();

        Assert.Equal(number + 1, (await OrderAsync(orderId))!.Number);
        Assert.Contains("it has a new one", await SaidAsync(), StringComparison.Ordinal);
        Assert.Equal(number + 2, (await OrderAsync(await LogAsync(null)))!.Number);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_backup_from_before_the_lift_is_lifted_again(bool asked)
    {
        var (r, orderId) = await ConfirmedAsync();
        await CarryOutAsync(orderId);
        if (asked)
            await Send(new LiftCourtOrderCommand(orderId, null, Vacated));
        BackUp();
        if (asked)
            await ConfirmLiftAsync(orderId);
        else
            await LiftAsync(orderId);
        await RestoreAsync();
        Assert.Equal((Marked, Marked), await MarksAsync(r));

        Assert.Equal(new CourtOrderRestoreReport(3, 0, 0, 0, 0, MarksSet: 1), await CheckAsync());

        Assert.Equal((None, None), await MarksAsync(r));
        var lift = (await GetAsync(orderId)).Lift!;
        Assert.Equal((asked ? Vacated : null, null), (lift.Authority, lift.Confirmed)); // who confirmed it is not in the journal
        Assert.NotNull(lift.LiftedAtUtc);
        Assert.Contains("It had been lifted", await SaidAsync(), StringComparison.Ordinal);
        await AssertSettledAsync(entries: 3);
    }

    [Fact]
    public async Task A_backup_from_before_an_order_that_was_carried_out_and_lifted_has_both()
    {
        var (r, orderId) = await ConfirmedAsync();
        BackUp();
        await CarryOutAsync(orderId);
        await LiftAsync(orderId);
        await RestoreAsync();

        Assert.Equal(1, (await CheckAsync()).MarksSet);

        Assert.Equal((None, None), await MarksAsync(r));
        var order = (await OrderAsync(orderId))!;
        Assert.True(order is { Status: CourtOrders.CarriedOut, IsLifted: true });
        await AssertSettledAsync(entries: 3);
    }

    /// <summary>It marked nothing, so the journal has its lift alone, and that is all there is to know of it.</summary>
    [Fact]
    public async Task An_order_with_no_line_that_was_carried_out_and_lifted_since_the_backup_is_so_again()
    {
        var r = await ArrestAsync();
        var orderId = await WarrantOrderAsync(r);
        BackUp();
        await CarryOutAsync(orderId);
        await LiftAsync(orderId);
        await RestoreAsync();
        Assert.Equal(CourtOrders.Confirmed, (await OrderAsync(orderId))!.Status);

        Assert.Equal(new CourtOrderRestoreReport(1, 0, 0, 0, 0, 1), await CheckAsync());

        Assert.True(await OrderAsync(orderId) is { Status: CourtOrders.CarriedOut, IsLifted: true, ScopeLines.Count: 0 });
        Assert.DoesNotContain("cannot be relied on", await SaidAsync(), StringComparison.Ordinal);
        await AssertSettledAsync(entries: 1);
    }

    [Fact]
    public async Task Of_two_orders_on_a_record_the_one_that_was_not_lifted_keeps_its_mark()
    {
        var r = await ArrestAsync();
        BackUp();
        var stands = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(stands);
        var lifted = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(lifted);
        await LiftAsync(lifted);
        var numbers = ((await OrderAsync(stands))!.DisplayNumber, (await OrderAsync(lifted))!.DisplayNumber);
        await RestoreAsync();

        // Neither order is in the backup. The lifted one marks nothing, and the register has it again, as lifted and with its number.
        Assert.Equal(2, (await CheckAsync()).MarksSet);
        Assert.Equal((Marked, None), await MarksAsync(r));
        Assert.True((await OrderAsync(lifted))!.IsLifted);
        Assert.Equal(numbers, ((await OrderAsync(stands))!.DisplayNumber, (await OrderAsync(lifted))!.DisplayNumber));
        await AssertSettledAsync(entries: 4);
        await LiftAsync(stands);
        Assert.Equal((None, None), await MarksAsync(r));
    }

    /// <summary>What was carried out is what the journal says, and not what the scope was when the backup was made.</summary>
    [Theory]
    [InlineData("open")]
    [InlineData("person")]
    [InlineData("lines")]
    public async Task An_order_the_backup_has_at_another_moment_is_carried_out_as_the_journal_says(string moment)
    {
        var r = await ArrestAsync();
        var other = await CreateNameAsync("Heronwick", "Ada", new DateTime(1981, 2, 3));
        var orderId = await NondisclosureAsync(moment == "person" ? other : r.NameId, moment == "lines"
            ? [(CourtOrders.IncidentRecord, r.IncidentId)]
            : [(CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId)]);
        if (moment == "open")
            await Send(new ReopenCourtOrderScopeCommand(orderId, null));
        BackUp();
        if (moment != "open")
            await Send(new ReopenCourtOrderScopeCommand(orderId, null));
        var onReport = (await OrderAsync(orderId))!.ScopeLines.Single(l => l.RecordId == r.IncidentId).Id;
        if (moment == "person")
            await Send(new ChangeCourtOrderScopeLineCommand(orderId, null, onReport, CourtOrders.Restrict, r.NameId));
        if (moment == "lines")
        {
            // Another line for the same report, with another id, and the arrest beside it.
            await Send(new RemoveCourtOrderScopeLineCommand(orderId, null, onReport));
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Restrict));
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Restrict, r.NameId));
        }
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        var was = (await OrderAsync(orderId))!;
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0, MarksSet: 1), await CheckAsync());

        Assert.Equal((Marked, Marked), await MarksAsync(r));
        var order = (await OrderAsync(orderId))!;
        Assert.Equal((CourtOrders.CarriedOut, was.SubjectName, was.DisplayNumber), (order.Status, order.SubjectName, order.DisplayNumber));
        Assert.Equal(was.ScopeLines.OrderBy(l => l.Id).Select(l => (l.Id, l.RecordId, l.PersonNameId, l.JournalEntryId)),
            order.ScopeLines.OrderBy(l => l.Id).Select(l => (l.Id, l.RecordId, l.PersonNameId, l.JournalEntryId)));
        Assert.Contains("carried out again", await SaidAsync(), StringComparison.Ordinal);
        await AssertSettledAsync(entries: 2);
        await LiftAsync(orderId);
        Assert.Equal((None, None), await MarksAsync(r));
        await AssertSettledAsync(entries: 3);
    }

    /// <summary>One entry in doubt: the sound ones mark their records, and nothing is written on the order, or as the order, by a part of what was done.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_of_which_an_entry_is_in_doubt_has_its_sound_marks_and_waits_for_somebody(bool isInBackup)
    {
        var r = await ArrestAsync();
        if (!isInBackup)
            BackUp();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        if (isInBackup)
            BackUp();
        await CarryOutAsync(orderId);
        await RewriteAsync(format: 99, of: (await EntriesAsync()).Single(e => e.Content.Contains(r.IncidentId.ToString(), StringComparison.OrdinalIgnoreCase)));
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((2, 1, 1), (report.Unresolved, report.Held, report.MarksSet));
        Assert.Equal((Marked, RecordRestrictions.HeldForCourtOrder), await MarksAsync(r));
        Assert.Equal(isInBackup ? CourtOrders.Confirmed : null, (await OrderAsync(orderId))?.Status);
        var said = Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredMarksSet);
        Assert.Contains("cannot be relied on", said.Message, StringComparison.Ordinal);
        Assert.Contains("\"writtenAgain\":false", said.Payload, StringComparison.Ordinal);
        // The order removed nothing, so nobody is told to remove what it hides.
        var held = Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredRecordsHeld);
        Assert.Contains("The order removed nothing", held.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(await AlertsAsync(), a => a.Detail.Contains("had removed", StringComparison.Ordinal));
        // Said once, and still counted as left to do.
        report = await CheckAsync();
        Assert.Equal((2, 0), (report.Unresolved, report.MarksSet));
        Assert.Equal(2, (await RowsOfTheCheckAsync()).Count);
    }

    [Fact]
    public async Task A_damaged_entry_hides_its_record_only_while_nothing_else_says_what_became_of_it()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId);
        var entry = Assert.Single(await EntriesAsync());
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.ExecuteUpdateAsync(s => s.SetProperty(e => e.ContentSha256, new string('0', 64)));
        await File.WriteAllTextAsync(IntentPath(entry.Id), (await File.ReadAllTextAsync(IntentPath(entry.Id))).Replace(entry.ContentSha256, new string('0', 64), StringComparison.Ordinal));

        // The record is as the order left it, in use: nobody loses it over the journal.
        var report = await CheckAsync();
        Assert.Equal((0, 0, 1), (report.Unresolved, report.Held, report.Damaged));
        Assert.Equal(Marked, await MarksOfAsync(r.ArrestId));

        await RestoreAsync();
        report = await CheckAsync();
        Assert.Equal((1, 1, 1, 0), (report.Unresolved, report.Held, report.Damaged, report.MarksSet));
        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(r.ArrestId));

        // A person carries the order out again: the record is under its mark, and shown.
        await CarryOutAsync(orderId);
        Assert.Equal(0, (await CheckAsync()).Unresolved);
        Assert.Equal(Marked, await MarksOfAsync(r.ArrestId));
    }

    /// <summary>Two agencies' orders whose marks cannot be put on: each has its own records hidden, in its own agency's name, until they can.</summary>
    [Fact]
    public async Task Records_whose_marks_cannot_be_put_on_again_are_hidden_order_by_order_until_they_can()
    {
        var (first, firstOrder) = await ConfirmedAsync();
        ActAs(UserB, AgencyB);
        var (second, secondOrder) = await ConfirmedAsync();
        BackUp();
        await CarryOutAsync(secondOrder);
        ActAs(UserA, AgencyA);
        await CarryOutAsync(firstOrder);
        await RestoreAsync();
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER no_mark_is_told BEFORE INSERT ON AuditTrailEntries WHEN NEW.ActionType = 'RestoredMarksSet' BEGIN SELECT RAISE(ABORT, 'not now'); END");

        Assert.Equal(new CourtOrderRestoreReport(4, 0, Unresolved: 4, Held: 4, 0), await CheckAsync());

        const RecordRestrictions hidden = RecordRestrictions.HeldForCourtOrder;
        Assert.Equal((hidden, hidden, hidden, hidden), (await MarksOfAsync(first.ArrestId), await MarksOfAsync(first.IncidentId),
            await MarksOfAsync(second.ArrestId), await MarksOfAsync(second.IncidentId)));
        var told = await RowsOfTheCheckAsync();
        Assert.All(told, a => Assert.Equal(IntegrityActions.RestoredRecordsHeld, a.ActionType));
        Assert.Equal(new[] { (firstOrder, (Guid?)AgencyA), (secondOrder, AgencyB) }.Order(), told.Select(a => (a.AggregateId, a.AgencyId)).Order());

        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER no_mark_is_told");
        Assert.Equal(new CourtOrderRestoreReport(4, 0, 0, 0, 0, MarksSet: 2), await CheckAsync());
        Assert.Equal(((Marked, Marked), (Marked, Marked)), (await MarksAsync(first), await MarksAsync(second)));
    }

    [Fact]
    public async Task What_an_older_version_hid_because_it_did_not_know_such_an_order_is_shown_again()
    {
        var (r, orderId) = await ConfirmedAsync();
        await CarryOutAsync(orderId);
        await using (var db = CreateDb())
            await db.Set<RestrictedRecord>().IgnoreQueryFilters().ExecuteUpdateAsync(s =>
                s.SetProperty(m => m.Restrictions, m => m.Restrictions | (int)RecordRestrictions.HeldForCourtOrder));

        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0), await CheckAsync());

        Assert.Equal((Marked, Marked), await MarksAsync(r));
        Assert.Equal(IntegrityActions.RestoredRecordsShown, Assert.Single(await RowsOfTheCheckAsync()).ActionType);
    }

    /// <summary>What a later version writes, which this one does not know: the record is not left open to the public on that account.</summary>
    [Fact]
    public async Task An_entry_of_a_mark_that_this_version_does_not_understand_is_not_skipped()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId);
        await RewriteAsync(format: 99);
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((1, 1, 0), (report.Unresolved, report.Held, report.MarksSet));
        Assert.Equal(RecordRestrictions.HeldForCourtOrder, await MarksOfAsync(r.ArrestId));
        Assert.Equal(CourtOrders.Confirmed, (await OrderAsync(orderId))!.Status);
    }

    [Theory]
    [InlineData("rows", 1)]
    [InlineData("kind", 1)]
    [InlineData("type", 0)] // it names no record that is there
    [InlineData("person", 1)]
    [InlineData("mark", 1)]
    public async Task An_entry_of_a_mark_that_says_anything_else_is_not_acted_on(string part, int unresolved)
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId);
        await RewriteAsync(content =>
        {
            switch (part)
            {
                case "rows": content["rows"] = JsonSerializer.SerializeToNode(new Dictionary<string, string[]> { ["Arrests"] = [r.ArrestId.ToString("D")] }); break;
                case "kind": content["mark"]!["kindCode"] = CourtOrderKinds.TexasExpunction; break;
                case "type": content["recordType"] = CourtOrders.NameRecord; break;
                case "person": content["mark"]!["personNameId"] = r.NameId.ToString("D"); break;
                default: content.Remove("mark"); break;
            }
        });
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((0, 0, unresolved), (report.RemovedAgain, report.MarksSet, report.Unresolved));
        await using var db = CreateDb();
        Assert.True(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
        Assert.Equal(CourtOrders.Confirmed, (await OrderAsync(orderId))!.Status);
    }

    [Fact]
    public async Task A_lift_in_doubt_lifts_nothing_and_is_somebodys_to_look_at()
    {
        var (r, orderId) = await ConfirmedAsync();
        await CarryOutAsync(orderId);
        BackUp();
        await LiftAsync(orderId);
        var lift = (await EntriesAsync()).Single(e => e.Disposition == CourtOrderJournalEntry.Lifted);
        await RewriteAsync(format: 99, of: lift);
        Assert.Equal(0, (await CheckAsync()).Unresolved); // the register says that it was lifted
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((2, 0, 0), (report.Unresolved, report.Held, report.MarksSet));
        Assert.Equal((Marked, Marked), await MarksAsync(r));
        Assert.False((await OrderAsync(orderId))!.IsLifted);
        await AssertToldOnceAsync(orderId, "An entry of the journal says that it was lifted, and cannot be relied on", unresolved: 2);

        // Two people lift it again, and nothing is left to do.
        await LiftAsync(orderId);
        Assert.Equal(0, (await CheckAsync()).Unresolved);
        Assert.Equal((None, None), await MarksAsync(r));
    }

    private async Task AssertToldOnceAsync(Guid orderId, string what, int unresolved)
    {
        var said = Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredMarksSet);
        Assert.Equal(orderId, said.AggregateId);
        Assert.Contains(what, said.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("no longer kept from the public", said.Message, StringComparison.Ordinal);
        Assert.Contains(await AlertsAsync(), a => a.Detail.Contains("could not be held against all that the journal says", StringComparison.Ordinal));
        var again = await CheckAsync();
        Assert.Equal((unresolved, 0), (again.Unresolved, again.MarksSet));
        Assert.Single(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredMarksSet);
    }

    /// <summary>A lift that can be relied on, of an order of which another entry cannot: nothing is lifted by a part of what was done, and somebody is told.</summary>
    [Theory]
    [InlineData(2, 1)] // the arrest's entry can still be relied on
    [InlineData(1, 1)] // no line is left that says which records it was of
    public async Task A_lift_of_an_order_with_an_entry_in_doubt_is_somebodys_to_do_again(int records, int unresolved)
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, new[] { (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.ArrestRecord, r.ArrestId) }[..records]);
        await CarryOutAsync(orderId);
        BackUp();
        await LiftAsync(orderId);
        await RewriteAsync(format: 99, of: (await EntriesAsync()).Single(e => e.Content.Contains(r.IncidentId.ToString(), StringComparison.OrdinalIgnoreCase)));
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((unresolved, 0, 0), (report.Unresolved, report.Held, report.MarksSet));
        Assert.Equal(Marked, await MarksOfAsync(r.IncidentId));
        Assert.False((await OrderAsync(orderId))!.IsLifted);
        await AssertToldOnceAsync(orderId, "The journal says that it was lifted, and that could not be done again", unresolved);
    }

    /// <summary>The same from a backup of before it was carried out: a court has released the records, so none is restricted again.</summary>
    [Fact]
    public async Task A_lifted_order_with_an_entry_in_doubt_is_not_carried_out_again()
    {
        var (r, orderId) = await ConfirmedAsync();
        BackUp();
        await CarryOutAsync(orderId);
        await LiftAsync(orderId);
        await RewriteAsync(format: 99, of: (await EntriesAsync()).Single(e => e.Content.Contains(r.IncidentId.ToString(), StringComparison.OrdinalIgnoreCase)));
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((2, 1, 0), (report.Unresolved, report.Held, report.MarksSet));
        Assert.Equal((None, RecordRestrictions.HeldForCourtOrder), await MarksAsync(r));
        Assert.Equal(CourtOrders.Confirmed, (await OrderAsync(orderId))!.Status);
        await AssertToldOnceAsync(orderId, "The journal says that it was lifted, and that could not be done again", unresolved: 2);
    }

    private async Task ForgetInAccountsAsync(Guid entryId)
    {
        await using var accounts = CreateAccountsDb();
        await accounts.CourtOrderJournalEntries.Where(e => e.Id == entryId).ExecuteDeleteAsync();
    }

    /// <summary>
    /// Both databases are from before the order, and the file of one entry cannot be read: which record it is of, and that it is one of this order's, nothing
    /// says. The order is not written as if it had never had that line.
    /// </summary>
    [Fact]
    public async Task An_order_is_not_written_by_a_part_while_an_entry_of_the_journal_cannot_be_read()
    {
        var (r, orderId) = await ConfirmedAsync();
        BackUp();
        await CarryOutAsync(orderId);
        var lost = (await EntriesAsync()).Single(e => e.Content.Contains(r.IncidentId.ToString(), StringComparison.OrdinalIgnoreCase));
        await ForgetInAccountsAsync(lost.Id);
        var file = await File.ReadAllTextAsync(IntentPath(lost.Id));
        await File.WriteAllTextAsync(IntentPath(lost.Id), file[..20]);
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((1, 1, 1), (report.Unresolved, report.Damaged, report.MarksSet));
        Assert.Equal((Marked, None), await MarksAsync(r));
        var order = (await OrderAsync(orderId))!;
        Assert.Equal((CourtOrders.Confirmed, 2), (order.Status, order.ScopeLines.Count));

        // Somebody puts the file right.
        await File.WriteAllTextAsync(IntentPath(lost.Id), file);
        report = await CheckAsync();
        Assert.Equal((0, 0, 1), (report.Unresolved, report.Damaged, report.MarksSet));
        Assert.Equal((Marked, Marked), await MarksAsync(r));
        order = (await OrderAsync(orderId))!;
        Assert.Equal((CourtOrders.CarriedOut, 2), (order.Status, order.ScopeLines.Count));
        await AssertSettledAsync(entries: 2);
    }

    /// <summary>An order's marks are committed as one: an entry whose end was never written was carried out when another of its attempt was.</summary>
    [Fact]
    public async Task An_entry_without_its_end_was_carried_out_with_the_others_of_its_attempt()
    {
        var (r, orderId) = await ConfirmedAsync();
        BackUp();
        await CarryOutAsync(orderId);
        var entry = (await EntriesAsync()).Single(e => e.Content.Contains(r.IncidentId.ToString(), StringComparison.OrdinalIgnoreCase));
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.Where(e => e.Id == entry.Id).ExecuteUpdateAsync(s => s.SetProperty(e => e.CompletedAtUtc, (DateTime?)null));
        File.Delete(CompletionPath(entry.Id));
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0, MarksSet: 1), await CheckAsync());

        Assert.Equal((Marked, Marked), await MarksAsync(r));
        var order = (await OrderAsync(orderId))!;
        Assert.Equal((CourtOrders.CarriedOut, 2), (order.Status, order.ScopeLines.Count));
        await AssertSettledAsync(entries: 2);
    }

    /// <summary>The register still says which records the order marked: a lift takes the mark off each, whatever the journal has lost.</summary>
    [Fact]
    public async Task A_lift_done_again_takes_every_mark_the_register_has_off()
    {
        var (r, orderId) = await ConfirmedAsync();
        await CarryOutAsync(orderId);
        BackUp();
        await LiftAsync(orderId);
        var lost = (await EntriesAsync()).Single(e => e.Content.Contains(r.IncidentId.ToString(), StringComparison.OrdinalIgnoreCase));
        await ForgetInAccountsAsync(lost.Id);
        File.Delete(IntentPath(lost.Id));
        File.Delete(CompletionPath(lost.Id));
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0, MarksSet: 1), await CheckAsync());

        Assert.Equal((None, None), await MarksAsync(r));
        Assert.True((await OrderAsync(orderId))!.IsLifted);
        await AssertSettledAsync(entries: 2);
    }

    /// <summary>Carried out, restored, its line taken off and put on again, carried out again, and restored once more: the last line of the record counts.</summary>
    [Fact]
    public async Task A_record_that_had_two_lines_of_one_order_since_the_backup_has_one_again()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        BackUp();
        await CarryOutAsync(orderId);
        await RestoreAsync();
        await Send(new ReopenCourtOrderScopeCommand(orderId, null));
        await Send(new RemoveCourtOrderScopeLineCommand(orderId, null, (await OrderAsync(orderId))!.ScopeLines.Single().Id));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Restrict));
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        var line = (await OrderAsync(orderId))!.ScopeLines.Single().Id;
        await RestoreAsync();

        Assert.Equal(new CourtOrderRestoreReport(2, 0, 0, 0, 0, MarksSet: 1), await CheckAsync());

        Assert.Equal(Marked, await MarksOfAsync(r.ArrestId));
        var order = (await OrderAsync(orderId))!;
        Assert.Equal((CourtOrders.CarriedOut, line), (order.Status, order.ScopeLines.Single().Id));
        await AssertSettledAsync(entries: 2);
    }

    /// <summary>Nothing the journal says of the order can be relied on, and one of its entries says that it was lifted.</summary>
    [Fact]
    public async Task A_lift_in_doubt_of_an_order_with_no_sound_entry_is_told_as_well()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(orderId);
        BackUp();
        await LiftAsync(orderId);
        foreach (var entry in await EntriesAsync())
            await RewriteAsync(format: 99, of: entry);
        Assert.Equal(0, (await CheckAsync()).Unresolved); // the register says that it was lifted
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((1, 0, 0), (report.Unresolved, report.Held, report.MarksSet));
        Assert.Equal(Marked, await MarksOfAsync(r.ArrestId));
        await AssertToldOnceAsync(orderId, "An entry of the journal says that it was lifted, and cannot be relied on", unresolved: 1);
    }

    [Fact]
    public async Task An_attempt_that_was_undone_marks_nothing_after_a_restore()
    {
        var r = await ArrestAsync();
        var orderId = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        Executor.AfterIntent = _ => throw new IOException("The process stopped here.");
        await Assert.ThrowsAnyAsync<Exception>(() => CarryOutAsync(orderId));
        Executor.AfterIntent = null;

        await CheckAsync();

        Assert.Equal(None, await MarksOfAsync(r.ArrestId));
        Assert.Equal(CourtOrders.Confirmed, (await OrderAsync(orderId))!.Status);
    }

    /// <summary>The pass after a commit tells a person what did not finish: the order is carried out, and it is the lift that has to be done again.</summary>
    [Fact]
    public async Task A_lift_that_did_not_finish_is_told_as_a_lift()
    {
        var (_, orderId) = await ConfirmedAsync();
        await CarryOutAsync(orderId);
        BackUp();
        await LiftAsync(orderId);
        await RestoreAsync();
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.Where(e => e.Disposition == CourtOrderJournalEntry.Lifted).ExecuteUpdateAsync(s => s
                .SetProperty(e => e.CompletedAtUtc, (DateTime?)null).SetProperty(e => e.WrittenAtUtc, DateTime.UtcNow.AddHours(-1)));

        await AfterCommit.RunAsync(null, CancellationToken.None);

        var said = Assert.Single(Executor.Said.Lines, l => l.Message.Contains("was never completed", StringComparison.Ordinal)).Message;
        Assert.Contains("its lift has to be confirmed again", said, StringComparison.Ordinal);
        Assert.DoesNotContain("carry the order out", said, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_order_of_marks_stands_beside_one_whose_records_are_removed_again()
    {
        var r = await ArrestAsync();
        await WithoutTextAsync(r.IncidentId);
        BackUp();
        var restricts = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(restricts);
        var removes = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(removes);
        await RestoreAsync();

        var report = await CheckAsync();

        Assert.Equal((1, 0, 1), (report.RemovedAgain, report.Unresolved, report.MarksSet));
        Assert.Equal(Marked, await MarksOfAsync(r.IncidentId));
        await using (var db = CreateDb())
            Assert.False(await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == r.ArrestId));
        Assert.True((await OrderAsync(restricts))!.ScopeLines.Single(l => l.RecordId == r.ArrestId).WasRestricted); // it can no longer be asked
        Assert.Equal(0, (await CheckAsync()).Unresolved);
    }
}
