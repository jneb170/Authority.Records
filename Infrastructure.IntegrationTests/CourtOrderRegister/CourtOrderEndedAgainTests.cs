using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;
using static Modules.Records.Domain.Common.RecordRestrictions;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The check after a restore ends an order again that had ended (roadmap 1.20 PR 10b; 3.3, D28, D29): a backup has the order whole, or as it was at any step
/// before, or not at all, and the register would go on naming the person. What it says on orders whose record another order removed is ended again too (B11 (4)).
/// </summary>
public sealed class CourtOrderEndedAgainTests : CourtOrderEndingHarness
{
    private const string Before = "before the order", Open = "open", Confirmed = "confirmed", Done = "carried out", Sent = "letters sent";

    public CourtOrderEndedAgainTests() => AsCustodian();

    /// <summary>What the register has of an order that ended.</summary>
    private sealed record Ending(
        (int Year, long Number, string Kind) Order, string Status, bool IsReduced, string Subject, string? Court, string? CauseNumber, DateOnly? ReceivedOn, DateTime? ClosedAtUtc,
        Guid? NoteId, string Letters, string Lines);

    private async Task<Ending> EndingAsync(Guid orderId)
    {
        var o = await OrderInDbAsync(orderId);
        return new Ending((o.Year, o.Number, o.KindCode), o.Status, o.IsReduced, o.SubjectName, o.Court, o.CauseNumber, o.ReceivedOn, o.ClosedAtUtc, o.ReductionJournalEntryId,
            string.Join("; ", o.Letters.OrderBy(l => l.Kind, StringComparer.Ordinal).Select(l => $"{l.Kind} {l.SentOn:O} {l.Method} {l.IsOfEarlierReceipt}")),
            string.Join("; ", o.ScopeLines.OrderBy(l => l.Id).Select(l =>
                $"{l.Id} {l.RecordType} {l.RecordId} {l.Disposition} {l.JournalEntryId} ended {l.IsEndedAsRemoved} number {l.RecordNumber} name {l.PersonNameId} fields {l.NameFields.Count} sealed {l.WasSealed}")));
    }

    private async Task<bool> HasOrderAsync(Guid orderId)
    {
        await using var db = CreateDb();
        return await db.CourtOrders.IgnoreQueryFilters().AnyAsync(o => o.Id == orderId);
    }

    private async Task<bool> HasArrestAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        return await db.Arrests.IgnoreQueryFilters().AnyAsync(a => a.Id == arrestId);
    }

    private async Task<List<AuditLogReadModel>> SaidAsync(Guid orderId) =>
        (await RowsOfTheCheckAsync()).Where(a => a.ActionType == IntegrityActions.RestoredOrderEnded && a.AggregateId == orderId).ToList();

    /// <summary>The check that ends <paramref name="orders"/> orders again, and one after it that finds nothing to do and says nothing.</summary>
    private async Task<CourtOrderRestoreReport> CheckTwiceAsync(int endedAgain)
    {
        var report = await CheckAsync();
        Assert.Equal((endedAgain, 0, 0, 0), (report.EndedAgain, report.Unresolved, report.Held, report.Damaged));
        var (rows, alerts) = ((await RowsOfTheCheckAsync()).Count, (await AlertsAsync()).Count);
        var again = await CheckAsync();
        Assert.Equal((0, 0, 0, 0, false), (again.EndedAgain, again.MarksSet, again.RemovedAgain, again.Unresolved, again.NeedsAttention));
        Assert.Equal((rows, alerts), ((await RowsOfTheCheckAsync()).Count, (await AlertsAsync()).Count));
        return report;
    }

    /// <summary>An order with a backup from one of its steps, verified after that.</summary>
    private async Task<Guid> EndedAsync(string backUpAt, Func<Guid, Task> scope, string kind = CourtOrderKinds.TexasExpunction)
    {
        void At(string step)
        {
            if (step == backUpAt)
                BackUp();
        }

        At(Before);
        var orderId = await LogAsync(Today.AddDays(-5), kind);
        await scope(orderId);
        At(Open);
        await ConfirmAsync(orderId);
        At(Confirmed);
        await CarryOutAsync(orderId);
        At(Done);
        foreach (var letter in (await GetAsync(orderId)).LettersOwed)
            await SentAsync(orderId, letter);
        At(Sent);
        await VerifyAsync(orderId);
        return orderId;
    }

    private Func<Guid, Task> Removing(params Record[] arrests) => async orderId =>
    {
        foreach (var arrest in arrests)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, arrest.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
    };

    // ---- An order that removed its records ----

    [Theory]
    [InlineData(Sent)]
    [InlineData(Done)]
    [InlineData(Confirmed)]
    [InlineData(Open)]
    [InlineData(Before)]
    public async Task An_order_that_was_verified_ends_again_whatever_the_backup_has_of_it(string backUpAt)
    {
        var r = await QuietArrestAsync("AR-26-EA1");
        var orderId = await EndedAsync(backUpAt, Removing(r));
        var ended = await EndingAsync(orderId);
        Assert.Equal((CourtOrders.Verified, true, string.Empty), (ended.Status, ended.IsReduced, ended.Subject));

        await RestoreAsync();
        Assert.Equal(backUpAt != Before, await HasOrderAsync(orderId));
        if (backUpAt != Before)
            Assert.Equal(SubjectName, (await OrderInDbAsync(orderId)).SubjectName);
        var isBack = await HasArrestAsync(r.ArrestId);
        Assert.Equal(backUpAt is Before or Open or Confirmed, isBack);
        var report = await CheckTwiceAsync(endedAgain: 1);

        Assert.Equal(isBack ? 1 : 0, report.RemovedAgain);
        Assert.False(await HasArrestAsync(r.ArrestId));
        Assert.Equal(ended, await EndingAsync(orderId));
        Assert.Equal(UserA, (await OrderInDbAsync(orderId)).ClosedByUserId);

        // Said once, by a row and an alert that name the order alone.
        var said = Assert.Single(await SaidAsync(orderId));
        Assert.Contains("It has ended again", said.Message, StringComparison.Ordinal);
        Assert.Equal(backUpAt == Before, said.Message.Contains("it was written again", StringComparison.Ordinal));
        // Where the backup has its scope as it was carried out, the removal itself does that again.
        Assert.Equal(backUpAt is Open, said.Message.Contains("not carried out", StringComparison.Ordinal));
        // One alert is open at a time: it says what was found first.
        var alert = Assert.Single(await AlertsAsync());
        Assert.Contains(isBack ? "removed again" : "It has ended again", alert.Detail, StringComparison.Ordinal);
        foreach (var text in new[] { said.Message, said.Payload, alert.Detail! })
        {
            Assert.DoesNotContain("Quillfeather", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(CauseNumber, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(r.ArrestId.ToString(), text, StringComparison.OrdinalIgnoreCase);
        }

        // Its page opens, and says no more than it did.
        var page = await GetAsync(orderId);
        Assert.Equal((CourtOrders.Verified, string.Empty), (page.Status, page.SubjectName));
    }

    [Fact]
    public async Task An_order_whose_number_was_given_out_since_is_written_again_with_a_new_one()
    {
        var orderId = await EndedAsync(Before, Removing(await QuietArrestAsync("AR-26-EA2")));
        var ended = await EndingAsync(orderId);
        await RestoreAsync();
        var since = await OrderInDbAsync(await LogAsync(finalOn: null));
        Assert.Equal((ended.Order.Year, ended.Order.Number), (since.Year, since.Number));

        await CheckTwiceAsync(endedAgain: 1);

        var again = await EndingAsync(orderId);
        Assert.Equal(ended with { Order = (ended.Order.Year, ended.Order.Number + 1, ended.Order.Kind) }, again);
        Assert.Contains("so it has a new one", Assert.Single(await SaidAsync(orderId)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task What_the_backup_has_on_the_order_that_the_journal_does_not_goes_and_the_kept_court_reference_stays()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CourtOrderKeepsCourtReference, "On"));
        var r = await QuietArrestAsync("AR-26-EA3");
        var other = await QuietArrestAsync("AR-26-EA4", "Harrowgate", "Linus");
        var orderId = await LogAsync(Today.AddDays(-5));
        await Removing(r, other)(orderId);
        BackUp();
        // The backup has a line that somebody took off since, which was another person's.
        await Send(new RemoveCourtOrderScopeLineCommand(orderId, null, (await GetAsync(orderId)).ScopeLines.Single(l => l.RecordId == other.ArrestId).Id));
        await ConfirmAsync(orderId);
        await CarryOutAsync(orderId);
        await EndAsync(orderId);
        var ended = await EndingAsync(orderId);
        Assert.Equal((Court, CauseNumber), (ended.Court, ended.CauseNumber));

        await RestoreAsync();
        Assert.Equal(2, (await OrderInDbAsync(orderId)).ScopeLines.Count);
        await CheckTwiceAsync(endedAgain: 1);

        Assert.Equal(ended, await EndingAsync(orderId));
        Assert.True(await HasArrestAsync(other.ArrestId));
    }

    // ---- With a record that the order keeps closed ----

    [Theory]
    [InlineData(Done)]
    [InlineData(Confirmed)]
    [InlineData(Before)]
    public async Task The_record_an_ended_order_keeps_closed_is_closed_again_and_its_line_can_still_end(string backUpAt)
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        if (backUpAt == Before)
            BackUp();
        var order = await ConfirmedRetainingAsync(removed, kept, clear: true);
        if (backUpAt == Confirmed)
            BackUp();
        await CarryOutAsync(order.OrderId);
        if (backUpAt == Done)
            BackUp();
        await EndAsync(order.OrderId);
        var ended = await EndingAsync(order.OrderId);
        Assert.True((await OrderInDbAsync(order.OrderId)).IsReduced);
        Assert.Equal((Sealed, (string?)null), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));

        await RestoreAsync();
        await CheckTwiceAsync(endedAgain: 1);

        Assert.False(await HasArrestAsync(removed.ArrestId));
        Assert.Equal((Sealed, (string?)null), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
        var stored = await OrderInDbAsync(order.OrderId);
        var line = stored.ScopeLines.Single(l => l.Id == order.LineId);
        Assert.True(stored.HoldsSeal(line) && line is { KeepsClosed: true, WasSealed: true });
        Assert.Equal(Fbi, Assert.Single(line.NameFields).Kept);
        // The journal does not have when to look at it again: where the backup does not either, somebody looks now.
        if (backUpAt == Before)
            Assert.InRange(line.ReviewOn!.Value, Today, Today.AddDays(1));
        else
            Assert.Equal(ReviewOn, line.ReviewOn);
        Assert.Equal(backUpAt == Before, (await Send(new GetCourtOrderRetainedLinesQuery())).Any(i => i.OrderId == order.OrderId && i.ReviewDue));
        Assert.Equal((ended.Status, true, ended.NoteId, ended.Letters), (stored.Status, stored.IsReduced, stored.ReductionJournalEntryId, (await EndingAsync(order.OrderId)).Letters));
        Assert.All(await RowsOfTheCheckAsync(), a => Assert.DoesNotContain("\"leftToDo\":\"ending", a.Payload, StringComparison.Ordinal));

        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        Assert.Equal((None, Fbi), (await MarksOfAsync(kept.ArrestId), (await NameAsync(kept.NameId)).FbiNumber));
    }

    // ---- An order that another one left with no record ----

    [Theory]
    [InlineData("before both")]
    [InlineData("before the mark")]
    [InlineData("before the removal")]
    [InlineData("after the removal")]
    public async Task An_order_whose_only_record_another_removed_ends_again_and_has_nothing_to_lift(string backUpAt)
    {
        void At(string step)
        {
            if (step == backUpAt)
                BackUp();
        }

        var r = await QuietArrestAsync("AR-26-EA5");
        At("before both");
        var sealing = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        At("before the mark");
        await CarryOutAsync(sealing);
        var destroying = await ConfirmedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        At("before the removal");
        await CarryOutAsync(destroying);
        At("after the removal");
        await EndAsync(sealing);
        await EndAsync(destroying);
        var ended = (await EndingAsync(sealing), await EndingAsync(destroying));
        Assert.True(ended.Item1.IsReduced && ended.Item2.IsReduced);

        await RestoreAsync();
        await CheckTwiceAsync(endedAgain: 2);

        Assert.False(await HasArrestAsync(r.ArrestId));
        Assert.Equal(ended.Item2, await EndingAsync(destroying));
        Assert.Equal(ended.Item1, await EndingAsync(sealing));
        var order = await OrderInDbAsync(sealing);
        Assert.True(order is { HasNoRecordLeft: true, IsLifted: false, IsLiftToRepeat: false });
        Assert.Equal("court-order.reduced", (await Assert.ThrowsAsync<DomainException>(() => Send(new LiftCourtOrderCommand(sealing, null, VacatedSeal)))).Code);
        Assert.All(await RowsOfTheCheckAsync(), a => Assert.DoesNotContain("lift", a.Message, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_that_the_removal_itself_ended_ends_again_with_it(bool wasThere)
    {
        var r = await QuietArrestAsync("AR-26-EA6");
        if (!wasThere)
            BackUp();
        var restricting = await NondisclosureAsync(r.NameId, (CourtOrders.ArrestRecord, r.ArrestId));
        await CarryOutAsync(restricting);
        await EndAsync(restricting);
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        var inspecting = await InspectionAsync(r.ArrestId);
        if (wasThere)
            BackUp();
        await DestroyedAsync(r.ArrestId);
        var ended = (await EndingAsync(restricting), await EndingAsync(inspecting));
        Assert.True(ended.Item1.IsReduced && ended.Item2.IsReduced);
        Assert.False((await OrderInDbAsync(sealing)).IsReduced);

        await RestoreAsync();
        // With the removal, where the orders are there: that is no work of its own.
        var report = await CheckTwiceAsync(endedAgain: wasThere ? 0 : 2);

        Assert.Equal(1, report.RemovedAgain);
        Assert.Equal(ended.Item1, await EndingAsync(restricting));
        var inspected = await EndingAsync(inspecting);
        Assert.Equal(ended.Item2 with { Lines = inspected.Lines }, inspected);
        Assert.DoesNotContain(r.ArrestRecordNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), inspected.Lines, StringComparison.Ordinal);
        Assert.Null((await OrderInDbAsync(inspecting)).InspectorName);
        if (!wasThere)
            return;
        // Of the one that is still owed its letter, the line is ended and the rest waits for somebody.
        var waits = await OrderInDbAsync(sealing);
        Assert.Equal((true, false, SubjectName), (waits.HasNoRecordLeft, waits.IsReduced, waits.SubjectName));
        await EndAsync(sealing);
    }

    /// <summary>
    /// What the removal does with it is what it did then: the agency's setting is as old as the backup, and a certificate can have gone since. The entry says both.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_that_the_removal_ends_again_has_its_letters_and_its_court_reference_as_the_journal_says(bool kept)
    {
        Task KeepsAsync(bool on) => Send(new SetAgencyConfigurationCommand(ConfigurationKeys.CourtOrderKeepsCourtReference, on ? "On" : "Off"));
        var r = await QuietArrestAsync("AR-26-EAJ");
        await KeepsAsync(!kept);
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await EndAsync(sealing);
        BackUp();
        await KeepsAsync(kept);
        await SentAsync(sealing, CourtOrders.CertificateLetter, Today.AddDays(-1));
        await DestroyedAsync(r.ArrestId);
        var ended = await EndingAsync(sealing);
        Assert.Equal((true, kept ? CauseNumber : null), (ended.IsReduced, ended.CauseNumber));
        Assert.Contains(CourtOrders.CertificateLetter, ended.Letters, StringComparison.Ordinal);

        await RestoreAsync();
        await CheckTwiceAsync(endedAgain: 0);

        Assert.Equal(ended, await EndingAsync(sealing));
    }

    /// <summary>
    /// An order to seal that exempted every record it had is on no journal but for its end, so nothing carries it out again before that. A line that was taken off
    /// since the backup is not one of its records.
    /// </summary>
    [Theory]
    [InlineData(Before)]
    [InlineData(Confirmed)]
    [InlineData(Done)]
    public async Task An_order_that_exempted_every_record_ends_again_once_another_removed_them(string backUpAt)
    {
        var r = await QuietArrestAsync("AR-26-EAK");
        var stays = await QuietArrestAsync("AR-26-EAL", "Harrowgate", "Linus");
        if (backUpAt == Before)
            BackUp();
        var sealing = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Exempt), (CourtOrders.ArrestRecord, stays.ArrestId, CourtOrders.Exempt));
        if (backUpAt == Confirmed)
            BackUp();
        await Send(new RemoveCourtOrderScopeLineCommand(sealing, null, (await GetAsync(sealing)).ScopeLines.Single(l => l.RecordId == stays.ArrestId).Id));
        await ConfirmAsync(sealing);
        await CarryOutAsync(sealing);
        if (backUpAt == Done)
            BackUp();
        await DestroyedAsync(r.ArrestId);
        await EndAsync(sealing);
        var ended = await EndingAsync(sealing);
        Assert.True(ended.IsReduced);

        await RestoreAsync();
        await CheckTwiceAsync(endedAgain: 1);

        // The journal does not name what was exempt: where the backup does not either, the order has its number and its end alone.
        Assert.Equal(backUpAt == Before ? ended with { Lines = string.Empty } : ended, await EndingAsync(sealing));
        Assert.Equal((false, true, None), (await HasArrestAsync(r.ArrestId), await HasArrestAsync(stays.ArrestId), await MarksOfAsync(stays.ArrestId)));
    }

    /// <summary>One that nobody had opened when the backup was made as well: there it lists its records, and was never carried out.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_inspection_order_ends_again_with_its_last_record_and_stays_open_for_another(bool wasOpen)
    {
        var gone = await QuietArrestAsync("AR-26-EAE");
        var stays = await QuietArrestAsync("AR-26-EAF", "Harrowgate", "Linus");
        await SealedAsync((CourtOrders.ArrestRecord, gone.ArrestId), (CourtOrders.ArrestRecord, stays.ArrestId));
        var ofOne = await InspectionAsync(open: wasOpen, gone.ArrestId);
        var ofBoth = await InspectionAsync(open: true, gone.ArrestId, stays.ArrestId);
        BackUp();
        if (!wasOpen)
            await OpenInspectionAsync(ofOne);
        await DestroyedAsync(gone.ArrestId);
        var ended = (await EndingAsync(ofOne), await EndingAsync(ofBoth));
        Assert.Equal((true, false, CourtOrders.CarriedOut), (ended.Item1.IsReduced, ended.Item2.IsReduced, ended.Item2.Status));

        await RestoreAsync();
        var report = await CheckTwiceAsync(endedAgain: wasOpen ? 0 : 1);

        Assert.Equal(1, report.RemovedAgain);
        Assert.Equal(ended, (await EndingAsync(ofOne), await EndingAsync(ofBoth)));
        Assert.Null((await OrderInDbAsync(ofOne)).InspectorName);
        Assert.Equal(Sealed, await MarksOfAsync(stays.ArrestId));
    }

    [Fact]
    public async Task An_order_that_sealed_is_not_written_as_ended_while_its_record_is_back()
    {
        var r = await QuietArrestAsync("AR-26-EAG");
        BackUp();
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await EndAsync(sealing);
        await DestroyedAsync(r.ArrestId);
        await RestoreAsync();

        // Something stands in the way of the removal, and the seal cannot be put on at that moment either.
        await TakeEvidenceAsync(r.ArrestId);
        using (CourtOrderRepeat.TryHoldRebuilds(JurisdictionId))
            Assert.True((await CheckAsync()).Unresolved > 0);
        Assert.False(await HasOrderAsync(sealing));

        await CheckAsync();
        Assert.True((await MarksOfAsync(r.ArrestId)).HasFlag(Sealed));
        var order = await OrderInDbAsync(sealing);
        Assert.True(order.HoldsSeal(Assert.Single(order.ScopeLines)));

        await ClearTheWayAsync();
        await CheckAsync();
        Assert.False(await HasArrestAsync(r.ArrestId));
        Assert.True((await OrderInDbAsync(sealing)).IsReduced);
        Assert.False((await CheckAsync()).NeedsAttention);
    }

    [Fact]
    public async Task An_order_written_again_says_nothing_of_the_record_that_another_removed()
    {
        var gone = await QuietArrestAsync("AR-26-EA7");
        var stays = await QuietArrestAsync("AR-26-EA8", "Harrowgate", "Linus");
        BackUp();
        var sealing = await SealedAsync((CourtOrders.ArrestRecord, gone.ArrestId), (CourtOrders.ArrestRecord, stays.ArrestId));
        await DestroyedAsync(gone.ArrestId);
        Assert.True((await OrderInDbAsync(sealing)).ScopeLines.Single(l => l.RecordId == gone.ArrestId).IsEndedAsRemoved);

        await RestoreAsync();
        await CheckTwiceAsync(endedAgain: 1);

        var order = await OrderInDbAsync(sealing);
        Assert.Equal((CourtOrders.CarriedOut, false), (order.Status, order.IsReduced));
        Assert.True(order.ScopeLines.Single(l => l.RecordId == gone.ArrestId) is { IsEndedAsRemoved: true, RecordNumber: null, PersonNameId: null });
        Assert.True(order.HoldsSeal(order.ScopeLines.Single(l => l.RecordId == stays.ArrestId)));
        Assert.Equal(Sealed, await MarksOfAsync(stays.ArrestId));
        Assert.Empty(await SaidAsync(sealing));
    }

    // ---- What a seal had emptied of a name, where the sealed record went since (B7) ----

    /// <summary>
    /// The number on the name says that the person was booked. The order that sealed the arrest took it off, and the one that destroyed the arrest let it go for good: a backup
    /// from before the seal has it on the name again. A number that somebody enters after the restore is another one, and stays.
    /// </summary>
    [Theory]
    [InlineData(Before, true)]
    [InlineData(Before, false)]
    [InlineData(Confirmed, true)]
    [InlineData(Confirmed, false)]
    [InlineData(Done, false)]
    public async Task What_a_seal_emptied_of_a_name_goes_again_where_another_order_removed_the_record(string backUpAt, bool ended)
    {
        var r = await QuietArrestAsync("AR-26-EN1");
        await SetNameFieldsAsync(r.NameId, Fbi, local: "L-4471");
        var sealing = await SealedAndDestroyedAsync(r, backUpAt);
        if (ended)
            await EndAsync(sealing);
        var before = ended ? await EndingAsync(sealing) : null;
        Assert.Equal((null, null), await NumbersAsync(r.NameId));

        await RestoreAsync();
        await CheckAsync();

        Assert.False(await HasArrestAsync(r.ArrestId));
        Assert.Equal((null, null), await NumbersAsync(r.NameId));
        if (ended)
            Assert.Equal(before, await EndingAsync(sealing));
        else
            Assert.Equal(backUpAt != Before, await HasOrderAsync(sealing));

        await SetNameFieldsAsync(r.NameId, "998877AA1");
        var (rows, alerts) = ((await RowsOfTheCheckAsync()).Count, (await AlertsAsync()).Count);
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal(("998877AA1", null), await NumbersAsync(r.NameId));
        Assert.Equal((rows, alerts), ((await RowsOfTheCheckAsync()).Count, (await AlertsAsync()).Count));
    }

    [Fact]
    public async Task What_a_seal_emptied_goes_again_where_the_order_still_seals_another_record()
    {
        var gone = await QuietArrestAsync("AR-26-EN2");
        var stays = await QuietArrestAsync("AR-26-EN3", "Harrowgate", "Linus");
        await SetNameFieldsAsync(gone.NameId, Fbi);
        await SetNameFieldsAsync(stays.NameId, "551020CD4");
        BackUp();
        var sealing = await SealingAsync((CourtOrders.ArrestRecord, gone.ArrestId), (CourtOrders.ArrestRecord, stays.ArrestId));
        await ClearEveryNameFieldAsync(sealing);
        await CarryOutAsync(sealing);
        await DestroyedAsync(gone.ArrestId);

        await RestoreAsync();
        await CheckTwiceAsync(endedAgain: 1);

        Assert.Equal(((null, null), (null, null)), (await NumbersAsync(gone.NameId), await NumbersAsync(stays.NameId)));
        var order = await OrderInDbAsync(sealing);
        Assert.Equal("551020CD4", Assert.Single(order.ScopeLines.SelectMany(l => l.NameFields)).Kept);
        await LiftSealAsync(sealing);
        Assert.Equal(((null, null), ("551020CD4", null)), (await NumbersAsync(gone.NameId), await NumbersAsync(stays.NameId)));
    }

    /// <summary>As when the arrest went the first time: the order that still seals a record of the person keeps the number, and its lift puts it back.</summary>
    [Theory]
    [InlineData(Before)]
    [InlineData(Confirmed)]
    public async Task What_a_seal_emptied_goes_to_the_order_that_still_seals_a_record_of_the_person_after_a_restore_too(string backUpAt)
    {
        var r = await QuietArrestAsync("AR-26-EN4");
        await SetNameFieldsAsync(r.NameId, Fbi);
        var contact = await ContactAsync(r.NameId);
        if (backUpAt == Before)
            BackUp();
        var ofArrest = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(ofArrest);
        if (backUpAt == Confirmed)
            BackUp();
        await CarryOutAsync(ofArrest);
        var ofContact = await SealedAsync((CourtOrders.FieldContactRecord, contact));
        var destroying = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(destroying, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await Send(new SetAsideCourtOrderCandidatesCommand(destroying, null, [new(CourtOrders.FieldContactRecord, contact)], CourtOrders.NotCoveredByOrder, "Sealed by itself."));
        await ConfirmAsync(destroying);
        await CarryOutAsync(destroying);

        await RestoreAsync();
        await CheckAsync();

        Assert.Equal((Sealed, (null, null)), (await MarksOfAsync(contact), await NumbersAsync(r.NameId)));
        Assert.Equal(Fbi, Assert.Single(Assert.Single((await OrderInDbAsync(ofContact)).ScopeLines).NameFields).Kept);
        await LiftSealAsync(ofContact);
        Assert.Equal((Fbi, null), await NumbersAsync(r.NameId));
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal((Fbi, null), await NumbersAsync(r.NameId));
    }

    [Theory]
    [InlineData(Before)]
    [InlineData(Confirmed)]
    public async Task What_a_lift_had_put_back_before_the_record_went_stays_on_the_name(string backUpAt)
    {
        var r = await QuietArrestAsync("AR-26-EN5");
        await SetNameFieldsAsync(r.NameId, Fbi);
        await SealedAndDestroyedAsync(r, backUpAt, lifted: true);
        Assert.Equal((Fbi, null), await NumbersAsync(r.NameId));

        await RestoreAsync();
        await CheckAsync();

        Assert.False(await HasArrestAsync(r.ArrestId));
        Assert.Equal((Fbi, null), await NumbersAsync(r.NameId));
        Assert.False((await CheckAsync()).NeedsAttention);
    }

    /// <summary>The same of a record that an order to destroy kept closed, and that a later one destroyed.</summary>
    [Theory]
    [InlineData(Before, true)]
    [InlineData(Before, false)]
    [InlineData(Confirmed, true)]
    [InlineData(Confirmed, false)]
    [InlineData(Done, false)]
    public async Task What_the_seal_of_a_record_kept_closed_emptied_goes_again_where_a_later_order_removed_it(string backUpAt, bool ended)
    {
        var (removed, kept) = await TwoArrestsAsync();
        await SetNameFieldsAsync(kept.NameId, Fbi);
        if (backUpAt == Before)
            BackUp();
        var order = await ConfirmedRetainingAsync(removed, kept, clear: true);
        if (backUpAt == Confirmed)
            BackUp();
        await CarryOutAsync(order.OrderId);
        if (backUpAt == Done)
            BackUp();
        if (ended)
            await EndAsync(order.OrderId);
        await DestroyedAsync(kept.ArrestId);
        Assert.Equal((null, null), await NumbersAsync(kept.NameId));

        await RestoreAsync();
        await CheckAsync();

        Assert.Equal((false, false), (await HasArrestAsync(removed.ArrestId), await HasArrestAsync(kept.ArrestId)));
        Assert.Equal((null, null), await NumbersAsync(kept.NameId));
        Assert.Equal(ended || backUpAt != Before, await HasOrderAsync(order.OrderId));
        if (await HasOrderAsync(order.OrderId))
            Assert.True((await OrderInDbAsync(order.OrderId)).ScopeLines.Single(l => l.Id == order.LineId) is { IsEndedAsRemoved: true, NameFields.Count: 0 });

        await SetNameFieldsAsync(kept.NameId, "998877AA1");
        var (rows, alerts) = ((await RowsOfTheCheckAsync()).Count, (await AlertsAsync()).Count);
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal(("998877AA1", null), await NumbersAsync(kept.NameId));
        Assert.Equal((rows, alerts), ((await RowsOfTheCheckAsync()).Count, (await AlertsAsync()).Count));
    }

    [Fact]
    public async Task One_that_only_looks_counts_what_a_seal_had_emptied_and_leaves_it_there()
    {
        var r = await QuietArrestAsync("AR-26-EN6");
        await SetNameFieldsAsync(r.NameId, Fbi);
        await SealedAndDestroyedAsync(r, Before);
        await RestoreAsync();
        // The arrest is gone already, and the number is not.
        await CheckAsync();
        await SetNameFieldsAsync(r.NameId, Fbi);
        await using (var db = CreateDb())
            await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.ActionType == IntegrityActions.RestoredSealsSet).ExecuteDeleteAsync();

        var report = await Check.LookAsync(CancellationToken.None);

        Assert.Equal((0, 1), (report.MarksSet, report.Unresolved));
        Assert.Equal((Fbi, null), await NumbersAsync(r.NameId));
        await CheckAsync();
        Assert.Equal((null, null), await NumbersAsync(r.NameId));
    }

    /// <summary>An order that sealed the arrest and emptied every field of the person's name, with a backup from one of its steps, and one that destroyed the arrest after it.</summary>
    private async Task<Guid> SealedAndDestroyedAsync(Record r, string backUpAt, bool lifted = false)
    {
        AsCustodian();
        if (backUpAt == Before)
            BackUp();
        var sealing = await SealingAsync((CourtOrders.ArrestRecord, r.ArrestId));
        await ClearEveryNameFieldAsync(sealing);
        if (backUpAt == Confirmed)
            BackUp();
        await CarryOutAsync(sealing);
        if (backUpAt == Done)
            BackUp();
        if (lifted)
            await LiftSealAsync(sealing);
        await DestroyedAsync(r.ArrestId);
        return sealing;
    }

    private async Task<(string? Fbi, string? Local)> NumbersAsync(Guid nameId)
    {
        var name = await NameAsync(nameId);
        return (name.FbiNumber, name.LocalNumber);
    }

    /// <summary>The journal still says whom the earlier order protects on the report: it is written again with them, and forgets them in the same check.</summary>
    [Theory]
    [InlineData(Before)]
    [InlineData(Done)]
    public async Task An_earlier_order_on_a_shared_report_has_no_id_of_the_person_after_a_restore(string backUpAt)
    {
        var r = await SharedReportAsync();
        if (backUpAt == Before)
            BackUp();
        var earlier = await NondisclosureAsync(r.PersonId, (CourtOrders.ArrestRecord, r.ArrestId), (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(earlier);
        if (backUpAt == Done)
            BackUp();
        await ExpungedFromAsync(r);
        await RestoreAsync();

        await CheckAsync();

        var order = await OrderInDbAsync(earlier);
        Assert.Equal((CourtOrders.CarriedOut, false, 2), (order.Status, order.IsReduced, order.ScopeLines.Count));
        Assert.All(order.ScopeLines, l => Assert.Null(l.PersonNameId));
        Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(Nondisclosed));
        Assert.False((await CheckAsync()).NeedsAttention);
    }

    /// <summary>
    /// The backup is from before the seal, so it says that anybody could open the record: the journal says that it was sealed when it went, and a line about it stays a
    /// custodian's to read, on the order that destroyed it as on an earlier one.
    /// </summary>
    [Fact]
    public async Task What_is_said_of_a_record_that_was_sealed_after_the_backup_is_still_a_custodians_to_read()
    {
        var gone = await QuietArrestAsync("AR-26-EAE");
        var stays = await QuietArrestAsync("AR-26-EAF", "Harrowgate", "Linus");
        var restricting = await NondisclosureAsync(gone.NameId, (CourtOrders.ArrestRecord, gone.ArrestId), (CourtOrders.ArrestRecord, stays.ArrestId));
        await CarryOutAsync(restricting);
        var destroying = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(destroying, null, CourtOrders.ArrestRecord, gone.ArrestId, CourtOrders.Remove));
        await ConfirmAsync(destroying);
        BackUp();
        await SealedAsync((CourtOrders.ArrestRecord, gone.ArrestId));
        await CarryOutAsync(destroying);
        Assert.True(await IsHiddenFromAClerkAsync(restricting) && await IsHiddenFromAClerkAsync(destroying));
        await RestoreAsync();

        await CheckAsync();

        Assert.False(await HasArrestAsync(gone.ArrestId));
        Assert.True(await IsHiddenFromAClerkAsync(restricting), "the earlier order");
        Assert.True(await IsHiddenFromAClerkAsync(destroying), "the order that destroyed it");

        async Task<bool> IsHiddenFromAClerkAsync(Guid orderId)
        {
            Assert.True((await OrderInDbAsync(orderId)).ScopeLines.Single(l => l.RecordId == gone.ArrestId).DoneAtUtc is not null);
            AsClerk();
            var lines = (await GetAsync(orderId)).ScopeLines;
            AsCustodian();
            return lines.Count(l => !l.Readable) == 1 && lines.All(l => l.RecordId != gone.ArrestId);
        }
    }

    // ---- An order that found no records ----

    [Theory]
    [InlineData(Before)]
    [InlineData(Open)]
    [InlineData(Done)]
    public async Task An_order_that_found_no_records_ends_again(string backUpAt)
    {
        void At(string step)
        {
            if (step == backUpAt)
                BackUp();
        }

        At(Before);
        var (byLetter, bySomebody) = (await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasJuvenileSealing), await LogAsync(Today.AddDays(-5)));
        At(Open);
        foreach (var orderId in new[] { byLetter, bySomebody })
        {
            await Send(new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.NoRecords, "Searched by name and date of birth."));
            ActAs(Supervisor, AgencyA);
            await Send(new ConfirmCourtOrderCloseCommand(orderId, CourtOrders.NoRecords, await VersionAsync(orderId)));
            AsCustodian();
        }
        At(Done);
        await SentAsync(byLetter, CourtOrders.NoRecordsLetter);
        await VerifyAsync(bySomebody);
        var ended = (await EndingAsync(byLetter), await EndingAsync(bySomebody));
        Assert.True(ended.Item1.IsReduced && ended.Item2.IsReduced);

        await RestoreAsync();
        await CheckTwiceAsync(endedAgain: 2);

        Assert.Equal(ended.Item1 with { ClosedAtUtc = null }, await EndingAsync(byLetter) with { ClosedAtUtc = null });
        Assert.Equal(ended.Item2 with { ClosedAtUtc = null }, await EndingAsync(bySomebody) with { ClosedAtUtc = null });
        foreach (var orderId in new[] { byLetter, bySomebody })
        {
            var order = await OrderInDbAsync(orderId);
            Assert.NotNull(order.ClosedAtUtc);
            Assert.Null(order.CarriedOutAtUtc);
            // Who had confirmed it is known only to a register that has it; the journal says who ended it.
            Assert.Equal(backUpAt == Done ? Supervisor : (Guid?)null, order.ClosedByUserId);
            Assert.Single(await SaidAsync(orderId));
        }
    }

    // ---- What cannot be relied on ----

    [Theory]
    [InlineData("not understood")]
    [InlineData("another kind")]
    [InlineData("no records")]
    [InlineData("withdrawn")]
    public async Task An_entry_that_cannot_be_relied_on_ends_nothing_and_stands_in_nothings_way(string what)
    {
        var r = await QuietArrestAsync("AR-26-EA9");
        var orderId = await EndedAsync(what == "withdrawn" ? Done : Confirmed, Removing(r));
        await RestoreAsync();
        var note = await NoteOfAsync(orderId);
        if (what == "not understood")
            await RewriteAsync(format: 99, of: note);
        else if (what == "another kind")
            await RewriteAsync(json => json["reduction"]!["kindCode"] = CourtOrderKinds.TexasJuvenileSealing, of: note);
        else if (what == "no records")
            await RewriteAsync(json => json["reduction"]!["status"] = CourtOrders.NoRecords, of: note);
        else
            await using (var db = CreateDb())
                await db.CourtOrders.IgnoreQueryFilters().Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, CourtOrders.Withdrawn));

        // One that only looks counts, and says nothing.
        Assert.True((await Check.LookAsync(CancellationToken.None)).Unresolved > 0);
        Assert.Empty(await RowsOfTheCheckAsync());

        var report = await CheckAsync();
        Assert.Equal((0, 1), (report.EndedAgain, report.Unresolved));
        Assert.Equal(what == "withdrawn" ? 0 : 1, report.RemovedAgain);
        Assert.False(await HasArrestAsync(r.ArrestId));
        var order = await OrderInDbAsync(orderId);
        Assert.Equal((false, SubjectName, (Guid?)null), (order.IsReduced, order.SubjectName, order.ReductionJournalEntryId));

        // Told once, and counted until somebody has looked.
        Assert.Equal((0, 1), ((await CheckAsync()) is var next ? (next.EndedAgain, next.Unresolved) : default));
        var said = Assert.Single(await SaidAsync(orderId));
        Assert.Contains("somebody has to look", said.Message, StringComparison.Ordinal);
        Assert.Contains("\"leftToDo\":\"ending-in-doubt\"", said.Payload, StringComparison.Ordinal);
        Assert.Single(await AlertsAsync());

        if (what == "withdrawn")
            return;
        // Whoever looks verifies it, as it stands: the removal was finished, and the letters go on it again.
        await EndAsync(orderId);
        Assert.True((await OrderInDbAsync(orderId)).IsReduced);
    }

    [Fact]
    public async Task An_order_the_register_does_not_have_is_not_written_by_a_part_of_what_the_journal_said()
    {
        var gone = await QuietArrestAsync("AR-26-EAA");
        var second = await QuietArrestAsync("AR-26-EAB", "Harrowgate", "Linus");
        var orderId = await EndedAsync(Before, Removing(gone, second));
        await RestoreAsync();
        await RewriteAsync(format: 99, of: (await JournalAsync()).Single(e => e.Content.Contains(second.ArrestId.ToString(), StringComparison.OrdinalIgnoreCase)));

        for (var i = 0; i < 2; i++)
        {
            var report = await CheckAsync();
            Assert.Equal((0, true), (report.EndedAgain, report.Unresolved > 0));
        }

        Assert.False(await HasOrderAsync(orderId));
        Assert.True(await HasArrestAsync(second.ArrestId));
    }

    /// <summary>
    /// The journal lost that a record was kept closed, and has that its line ended: that is an entry under the same line, and does not say what the line did.
    /// </summary>
    [Theory]
    [InlineData(Confirmed)]
    [InlineData(Before)]
    public async Task An_order_of_which_the_journal_lost_the_record_it_kept_closed_is_not_ended_by_the_rest(string backUpAt)
    {
        var (removed, kept) = await TwoArrestsAsync();
        if (backUpAt == Before)
            BackUp();
        var order = await ConfirmedRetainingAsync(removed, kept);
        if (backUpAt == Confirmed)
            BackUp();
        await CarryOutAsync(order.OrderId);
        await AskEndAsync(order);
        await ConfirmEndAsync(order);
        await EndAsync(order.OrderId);
        await RestoreAsync();
        var entry = (await JournalAsync()).Single(e => e.LineId == order.LineId && e.Disposition == CourtOrders.Seal);
        File.Delete(CompletionPath(entry.Id));
        File.Delete(IntentPath(entry.Id));
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.Where(e => e.Id == entry.Id).ExecuteDeleteAsync();

        for (var i = 0; i < 2; i++)
        {
            var report = await CheckAsync();
            Assert.Equal((0, true), (report.EndedAgain, report.Unresolved > 0));
        }

        Assert.False(await HasArrestAsync(removed.ArrestId));
        if (backUpAt == Before)
            Assert.False(await HasOrderAsync(order.OrderId));
        else
            Assert.Contains((await OrderInDbAsync(order.OrderId)).ScopeLines, l => l.Id == order.LineId && l.RecordId == kept.ArrestId);
        Assert.Contains("\"leftToDo\":\"ending-not-repeated\"", Assert.Single(await SaidAsync(order.OrderId)).Payload, StringComparison.Ordinal);
    }

    /// <summary>
    /// The journal lost what it said of one record, or that its removal was completed: the record is back, and the order the backup has is all that says it was to go.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_order_of_which_the_journal_lost_a_part_is_not_ended_by_the_rest(bool whole)
    {
        var gone = await QuietArrestAsync("AR-26-EAH");
        var lost = await QuietArrestAsync("AR-26-EAI", "Harrowgate", "Linus");
        var orderId = await EndedAsync(Confirmed, Removing(gone, lost));
        await RestoreAsync();
        var entry = (await JournalAsync()).Single(e => e.Content.Contains(lost.ArrestId.ToString(), StringComparison.OrdinalIgnoreCase));
        File.Delete(CompletionPath(entry.Id));
        if (whole)
            File.Delete(IntentPath(entry.Id));
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.Where(e => e.Id == entry.Id).ExecuteDeleteAsync();

        for (var i = 0; i < 2; i++)
        {
            var report = await CheckAsync();
            Assert.Equal((0, true), (report.EndedAgain, report.Unresolved > 0));
        }

        Assert.Equal((false, true), (await HasArrestAsync(gone.ArrestId), await HasArrestAsync(lost.ArrestId)));
        var order = await OrderInDbAsync(orderId);
        Assert.Equal((false, SubjectName), (order.IsReduced, order.SubjectName));
        Assert.Contains(order.ScopeLines, l => l.RecordId == lost.ArrestId && l.Disposition == CourtOrders.Remove);
        Assert.Contains("\"leftToDo\":\"ending-not-repeated\"", Assert.Single(await SaidAsync(orderId)).Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_entry_whose_one_copy_is_damaged_ends_the_order_the_sound_one_names()
    {
        var orderId = await EndedAsync(Done, Removing(await QuietArrestAsync("AR-26-EAJ")));
        await RestoreAsync();
        var note = await NoteOfAsync(orderId);
        await using (var accounts = CreateAccountsDb())
            await accounts.CourtOrderJournalEntries.Where(e => e.Id == note.Id).ExecuteUpdateAsync(s => s
                .SetProperty(e => e.OrderId, Guid.NewGuid()).SetProperty(e => e.AgencyId, AgencyB).SetProperty(e => e.Content, "{}"));

        var report = await CheckAsync();

        Assert.Equal((1, 0, 1), (report.EndedAgain, report.Unresolved, report.Damaged));
        Assert.True((await OrderInDbAsync(orderId)).IsReduced);
    }

    [Fact]
    public async Task An_order_that_the_backup_has_as_not_matched_was_opened_again_and_ends_as_the_journal_says()
    {
        var r = await QuietArrestAsync("AR-26-EAC");
        var orderId = await EndedAsync(Open, Removing(r));
        var ended = await EndingAsync(orderId);
        await RestoreAsync();
        await using (var db = CreateDb())
            await db.CourtOrders.IgnoreQueryFilters().Where(o => o.Id == orderId).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, CourtOrders.CannotIdentify));

        await CheckTwiceAsync(endedAgain: 1);

        Assert.Equal(ended, await EndingAsync(orderId));
    }

    /// <summary>The backup has the inspection order as logged, and its record is back and cannot go yet: the order waits with its line, and is not told of as one with none.</summary>
    [Fact]
    public async Task An_inspection_order_that_was_not_open_in_the_backup_waits_for_its_record_to_be_removed_again()
    {
        var gone = await QuietArrestAsync("AR-26-EAG");
        await SealedAsync((CourtOrders.ArrestRecord, gone.ArrestId));
        var inspecting = await InspectionAsync(open: false, gone.ArrestId);
        BackUp();
        await OpenInspectionAsync(inspecting);
        await DestroyedAsync(gone.ArrestId);
        var ended = await EndingAsync(inspecting);
        await RestoreAsync();
        await TakeEvidenceAsync(gone.ArrestId);

        Assert.True((await CheckAsync()).NeedsAttention);

        var order = await OrderInDbAsync(inspecting);
        Assert.Equal((false, gone.ArrestId), (order.IsReduced, Assert.Single(order.ScopeLines).RecordId));
        Assert.Empty(await SaidAsync(inspecting));

        await ClearTheWayAsync();
        await CheckAsync();

        Assert.Equal(ended, await EndingAsync(inspecting));
        Assert.False((await CheckAsync()).NeedsAttention);
    }

    [Fact]
    public async Task One_that_only_looks_counts_an_order_that_should_have_ended_and_changes_nothing()
    {
        var orderId = await EndedAsync(Done, Removing(await QuietArrestAsync("AR-26-EAD")));
        await RestoreAsync();

        var report = await Check.LookAsync(CancellationToken.None);

        Assert.Equal((0, 1), (report.EndedAgain, report.Unresolved));
        Assert.False((await OrderInDbAsync(orderId)).IsReduced);
        Assert.Empty(await RowsOfTheCheckAsync());
        Assert.Empty(await AlertsAsync());
    }
}
