using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.CourtOrderRegister;
using static Modules.Records.Domain.Common.RecordRestrictions;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The check after a restore, of an order in force whose person a later order took out of its records (roadmap 1.20 PR 10c; 3.3, D28, D29): a backup from any step
/// of either order has the person on the earlier one again, and the journal says that the register had forgotten them.
/// </summary>
public sealed class CourtOrderPersonForgottenRestoreTests : CourtOrderPersonForgottenHarness
{
    private const string Nothing = "neither order", EarlierOpen = "the earlier one open", EarlierConfirmed = "the earlier one confirmed", EarlierDone = "the earlier one carried out",
        EarlierVerified = "the earlier one verified", LaterOpen = "the later one open", LaterConfirmed = "the later one confirmed", LaterDone = "the later one carried out";

    /// <summary>What the register has of an order in force, but for its version and the days of a letter's row.</summary>
    private async Task<string> StateAsync(Guid orderId)
    {
        var o = await OrderInDbAsync(orderId);
        return string.Join(" | ",
        [
            $"{o.DisplayNumber} {o.KindCode} {o.Status} reduced {o.IsReduced} forgotten {o.IsPersonForgotten} lifted {o.IsLifted} '{o.SubjectName}' {o.SubjectDateOfBirth} {o.Court} {o.CauseNumber}",
            $"{o.ReceivedOn:O} closed {o.ClosedAtUtc:O} by {o.ClosedByUserId} entry {o.PersonJournalEntryId} matters {o.Matters.Count} set aside {o.SetAsides.Count}",
            .. o.Letters.OrderBy(l => l.Kind, StringComparer.Ordinal).Select(l => $"{l.Kind} {l.SentOn:O} {l.Method}"),
            .. o.ScopeLines.OrderBy(l => l.Id).Select(l =>
                $"{l.Id} {l.RecordType} {l.RecordId} {l.Disposition} {l.JournalEntryId} ended {l.IsEndedAsRemoved} person {l.PersonNameId} {l.PersonGone} '{l.Note}' '{l.Instruction}' {l.NameFields.Count}"),
        ]);
    }

    /// <summary>The check that puts things right, and two more with somebody's ordinary work between them, which find nothing to do and say nothing.</summary>
    private async Task CheckedAsync(Guid incidentId, Guid nameId)
    {
        var report = await CheckAsync();
        Assert.Equal((0, 0, 0), (report.Unresolved, report.Held, report.Damaged));
        await QuietAsync();
        await TellAsync(incidentId, "Supplement", "A neighbor was asked. Nothing new.");
        await WithoutTextAsync(incidentId);
        await SetNameFieldsAsync(nameId, null, "L-4471");
        await QuietAsync();

        async Task QuietAsync()
        {
            var (rows, alerts) = ((await RowsOfTheCheckAsync()).Count, (await AlertsAsync()).Count);
            var again = await CheckAsync();
            Assert.Equal((0, 0, 0, 0, false), (again.EndedAgain, again.MarksSet, again.RemovedAgain, again.Unresolved, again.NeedsAttention));
            Assert.Equal((rows, alerts), ((await RowsOfTheCheckAsync()).Count, (await AlertsAsync()).Count));
        }
    }

    private async Task<List<AuditLogReadModel>> SaidAsync(Guid orderId) =>
        (await RowsOfTheCheckAsync()).Where(a => a.ActionType == IntegrityActions.RestoredOrderEnded && a.AggregateId == orderId).ToList();

    [Theory]
    [InlineData(CourtOrders.Restrict, Nothing)]
    [InlineData(CourtOrders.Restrict, EarlierOpen)]
    [InlineData(CourtOrders.Restrict, EarlierConfirmed)]
    [InlineData(CourtOrders.Restrict, EarlierDone)]
    [InlineData(CourtOrders.Restrict, EarlierVerified)]
    [InlineData(CourtOrders.Restrict, LaterOpen)]
    [InlineData(CourtOrders.Restrict, LaterConfirmed)]
    [InlineData(CourtOrders.Restrict, LaterDone)]
    [InlineData(CourtOrders.Seal, Nothing)]
    [InlineData(CourtOrders.Seal, EarlierOpen)]
    [InlineData(CourtOrders.Seal, EarlierConfirmed)]
    [InlineData(CourtOrders.Seal, EarlierDone)]
    [InlineData(CourtOrders.Seal, EarlierVerified)]
    [InlineData(CourtOrders.Seal, LaterOpen)]
    [InlineData(CourtOrders.Seal, LaterConfirmed)]
    [InlineData(CourtOrders.Seal, LaterDone)]
    public async Task The_register_forgets_the_person_again_whatever_the_backup_has(string effect, string backUpAt)
    {
        void At(string step)
        {
            if (step == backUpAt)
                BackUp();
        }

        var r = await SharedReportAsync();
        At(Nothing);
        var earlier = effect == CourtOrders.Seal
            ? await LogForAsync(CourtOrderKinds.TexasJuvenileSealing, SubjectName, Born)
            : await LogForAsync(CourtOrderKinds.TexasNondisclosure, SubjectName, Born);
        await Send(new AddCourtOrderScopeLineCommand(earlier, null, CourtOrders.IncidentRecord, r.IncidentId, effect,
            effect == CourtOrders.Restrict ? r.PersonId : null, Instruction: "Adviser: as the order says."));
        if (effect == CourtOrders.Seal)
            await DecideEveryNameFieldAsync(earlier, clear: false);
        At(EarlierOpen);
        await ConfirmAsync(earlier);
        At(EarlierConfirmed);
        await CarryOutAsync(earlier);
        At(EarlierDone);
        await EndAsync(earlier);
        At(EarlierVerified);
        var later = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(later, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Remove, Instruction: "Adviser: remove it."));
        await TakeOutAsync(later, CourtOrders.IncidentRecord, r.IncidentId, r.PersonId, r.Suspect, r.Witness);
        At(LaterOpen);
        await ConfirmAsync(later);
        At(LaterConfirmed);
        await CarryOutAsync(later);
        await AssertForgottenAsync(earlier, r.IncidentId);
        At(LaterDone);
        await EndAsync(later);
        var state = await StateAsync(earlier);

        await RestoreAsync();
        if (backUpAt is not (Nothing or LaterDone))
            Assert.Equal((SubjectName, CauseNumber), ((await OrderInDbAsync(earlier)).SubjectName, (await OrderInDbAsync(earlier)).CauseNumber));
        await CheckedAsync(r.IncidentId, r.OtherId);

        await AssertForgottenAsync(earlier, r.IncidentId);
        // A line that the check wrote again from the journal has no number of its record: that is on the paper alone. Everything else is as it was.
        Assert.Equal(state, await StateAsync(earlier));
        Assert.True((await MarksOfAsync(r.IncidentId)).HasFlag(effect == CourtOrders.Seal ? Sealed : Nondisclosed));
        Assert.True((await OrderInDbAsync(later)).IsReduced);
        foreach (var said in await SaidAsync(earlier))
            foreach (var text in Typed.Concat(["inDoubt", "person"]))
                Assert.DoesNotContain(text, $"{said.Message} {said.Payload}", StringComparison.OrdinalIgnoreCase);

        if (effect == CourtOrders.Seal)
            await LiftSealAsync(earlier);
        else
            await LiftAsync(earlier);
        Assert.False((await MarksOfAsync(r.IncidentId)).HasFlag(effect == CourtOrders.Seal ? Sealed : Nondisclosed));
        Assert.Null((await OrderInDbAsync(earlier)).Lift!.Authority);
    }

    /// <summary>The earlier order was not carried out yet when the later one took the person out: from a backup of that time it is told again, carried out since or not.</summary>
    [Theory]
    [InlineData(CourtOrders.Restrict, false)]
    [InlineData(CourtOrders.Restrict, true)]
    [InlineData(CourtOrders.Seal, false)]
    [InlineData(CourtOrders.Seal, true)]
    public async Task An_order_that_was_open_at_the_time_knows_again_that_the_person_is_gone(string effect, bool carriedOutSince)
    {
        var r = await SharedReportAsync();
        var earlier = effect == CourtOrders.Seal
            ? await SealingForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId))
            : await NondisclosureAsync(r.PersonId, (CourtOrders.IncidentRecord, r.IncidentId));
        BackUp();
        await TakenOutAsync(r);
        if (carriedOutSince)
        {
            await CarryOutAsync(earlier);
            await EndAsync(earlier);
        }
        var state = await StateAsync(earlier);

        await RestoreAsync();
        if (carriedOutSince)
            await CheckedAsync(r.IncidentId, r.OtherId);
        else
            // With no ordinary work between: a name that is edited has to be decided again before a seal.
            Assert.Equal((0, 0), ((await CheckAsync()).Unresolved, (await CheckAsync()).Unresolved));

        Assert.Equal(state, await StateAsync(earlier));
        if (!carriedOutSince)
        {
            await CarryOutAsync(earlier);
            await EndAsync(earlier);
        }
        await AssertForgottenAsync(earlier, r.IncidentId);
    }

    /// <summary>An order that was never carried out can hold a line that was to keep its record closed. Its end lists no line, and can be done again.</summary>
    [Fact]
    public async Task A_withdrawn_order_with_a_record_it_was_to_keep_closed_forgets_its_person_again()
    {
        var r = await SharedReportAsync();
        var orderId = await LogAsync(Today.AddDays(-5));
        await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.ArrestRecord, r.ArrestId, CourtOrders.Retain,
            Note: "Quillfeather's lawsuit.", RetainClosed: true, Instruction: "Adviser: keep what Quillfeather sued over."));
        BackUp();
        await Send(new ProposeCourtOrderCloseCommand(orderId, null, CourtOrders.Withdrawn, "Quillfeather's attorney called."));
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderCloseCommand(orderId, CourtOrders.Withdrawn, await VersionAsync(orderId)));
        ActAs(UserA, AgencyA);
        await TakenOutAsync(r);
        Assert.True((await OrderInDbAsync(orderId)).IsReduced);

        await RestoreAsync();
        await CheckedAsync(r.IncidentId, r.OtherId);

        var order = await OrderInDbAsync(orderId);
        Assert.Equal((CourtOrders.Withdrawn, true, string.Empty, (string?)null), (order.Status, order.IsReduced, order.SubjectName, order.CauseNumber));
        foreach (var row in new[] { await RowAsync("CourtOrders", orderId), await RowAsync("CourtOrderScopeLines", order.ScopeLines.Single().Id) })
            Assert.All(new[] { "Quillfeather", CauseNumber, Court }, t => Assert.DoesNotContain(t, row, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(EarlierVerified)]
    [InlineData(LaterDone)]
    [InlineData("the lift")]
    public async Task An_order_lifted_after_it_forgot_its_person_is_so_again(string backUpAt)
    {
        var r = await SharedReportAsync();
        var earlier = await EarlierAsync(CourtOrders.Restrict, r, (CourtOrders.IncidentRecord, r.IncidentId));
        if (backUpAt == EarlierVerified)
            BackUp();
        await TakenOutAsync(r);
        if (backUpAt == LaterDone)
            BackUp();
        await LiftAsync(earlier);
        if (backUpAt == "the lift")
            BackUp();
        var state = await StateAsync(earlier);

        await RestoreAsync();
        await CheckedAsync(r.IncidentId, r.OtherId);

        await AssertForgottenAsync(earlier, r.IncidentId, isLifted: true);
        Assert.Equal(state, await StateAsync(earlier));
        Assert.Null((await OrderInDbAsync(earlier)).Lift!.Authority);
        Assert.False((await MarksOfAsync(r.IncidentId)).HasFlag(Nondisclosed));
    }

    /// <summary>What was in doubt is so again, and what somebody answered is not asked again.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_somebody_had_to_say_or_said_is_as_it_was_left(bool? answer)
    {
        var r = await SharedReportAsync();
        var earlier = await SealedForAsync(SubjectName, null, (CourtOrders.IncidentRecord, r.IncidentId));
        BackUp();
        await TakenOutAsync(r);
        if (answer is { } stillOnRecord)
            await AnswerAsync(earlier, stillOnRecord);
        var state = await StateAsync(earlier);

        await RestoreAsync();
        await CheckedAsync(r.IncidentId, r.OtherId);

        Assert.Equal(state, await StateAsync(earlier));
        Assert.Equal(answer is null, await IsWaitedForAsync(earlier));
        Assert.Equal((answer == false, answer is null), ((await OrderInDbAsync(earlier)).IsPersonForgotten, Assert.Single((await GetAsync(earlier)).ScopeLines).PersonToCheck));
        foreach (var said in await SaidAsync(earlier))
            Assert.DoesNotContain("doubt", $"{said.Message} {said.Payload}", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>An order that still waited for its letter knew its person, and knows them again with the line as it was: the one who verifies it lets the register forget.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_order_that_owed_its_letter_is_as_it_was_left(bool verified)
    {
        var r = await SharedReportAsync();
        var earlier = await SealingForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId));
        await CarryOutAsync(earlier);
        BackUp();
        await TakenOutAsync(r);
        if (verified)
            await EndAsync(earlier);
        var state = await StateAsync(earlier);

        await RestoreAsync();
        await CheckedAsync(r.IncidentId, r.OtherId);

        Assert.Equal(state, await StateAsync(earlier));
        if (!verified)
        {
            Assert.Equal((CourtOrders.CarriedOut, SubjectName), ((await OrderInDbAsync(earlier)).Status, (await OrderInDbAsync(earlier)).SubjectName));
            await EndAsync(earlier);
        }
        await AssertForgottenAsync(earlier, r.IncidentId);
    }

    [Theory]
    [InlineData("before")]
    [InlineData("open")]
    [InlineData("withdrawn")]
    public async Task An_order_that_was_withdrawn_is_forgotten_again(string backUpAt)
    {
        var r = await SharedReportAsync();
        if (backUpAt == "before")
            BackUp();
        var withdrawn = await LogAsync(Today.AddDays(-5), CourtOrderKinds.TexasNondisclosure);
        await Send(new AddCourtOrderScopeLineCommand(withdrawn, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Restrict, r.PersonId));
        if (backUpAt == "open")
            BackUp();
        await Send(new ProposeCourtOrderCloseCommand(withdrawn, null, CourtOrders.Withdrawn, "Quillfeather's attorney called."));
        ActAs(Supervisor, AgencyA);
        await Send(new ConfirmCourtOrderCloseCommand(withdrawn, CourtOrders.Withdrawn, await VersionAsync(withdrawn)));
        ActAs(UserA, AgencyA);
        if (backUpAt == "withdrawn")
            BackUp();
        await TakenOutAsync(r);
        Assert.True((await OrderInDbAsync(withdrawn)).IsReduced);

        await RestoreAsync();
        await CheckedAsync(r.IncidentId, r.OtherId);

        var row = await RowAsync("CourtOrders", withdrawn);
        Assert.All(Typed, t => Assert.DoesNotContain(t, row, StringComparison.OrdinalIgnoreCase));
        var order = await OrderInDbAsync(withdrawn);
        Assert.Equal((CourtOrders.Withdrawn, true, (DateTime?)null), (order.Status, order.IsReduced, order.CarriedOutAtUtc));
        Assert.All(order.ScopeLines, l => Assert.Equal((null, false), (l.PersonNameId, l.IsEndedAsRemoved)));
    }

    /// <summary>What the seal keeps of somebody who is still on the report is kept again, and of the person it is not, nor is it on their name again.</summary>
    [Theory]
    [InlineData(Nothing)]
    [InlineData(EarlierConfirmed)]
    [InlineData(EarlierVerified)]
    public async Task What_the_seal_kept_of_the_person_is_not_kept_again(string backUpAt)
    {
        const string others = "881200PA4";
        var r = await SharedReportAsync();
        await SetNameFieldsAsync(r.PersonId, Fbi);
        await SetNameFieldsAsync(r.OtherId, others);
        if (backUpAt == Nothing)
            BackUp();
        var earlier = await SealingForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId));
        await ClearEveryNameFieldAsync(earlier);
        if (backUpAt == EarlierConfirmed)
            BackUp();
        await CarryOutAsync(earlier);
        await EndAsync(earlier);
        if (backUpAt == EarlierVerified)
            BackUp();
        await TakenOutAsync(r);

        await RestoreAsync();
        await CheckedAsync(r.IncidentId, r.VictimId);

        await AssertForgottenAsync(earlier, r.IncidentId);
        var kept = Assert.Single((await OrderInDbAsync(earlier)).ScopeLines.Single().NameFields);
        Assert.Equal((r.OtherId, others), (kept.NameId, kept.Kept));
        Assert.Equal(((string?)null, (string?)null), ((await NameAsync(r.OtherId)).FbiNumber, (await NameAsync(r.PersonId)).FbiNumber));
    }

    /// <summary>
    /// Where the latest entry cannot be relied on, the register keeps what the backup has and somebody is told once: no earlier entry is taken for the last word, and
    /// what the later order did is done again all the same.
    /// </summary>
    [Theory]
    [InlineData("not understood")]
    [InlineData("another kind")]
    [InlineData("a status it cannot have")]
    public async Task An_entry_that_cannot_be_relied_on_changes_nothing_and_somebody_is_told_once(string what)
    {
        var r = await SharedReportAsync();
        var earlier = await SealedForAsync(SubjectName, null, (CourtOrders.IncidentRecord, r.IncidentId));
        BackUp();
        await TakenOutAsync(r);
        await AnswerAsync(earlier, stillOnRecord: false);
        await RestoreAsync();
        var entry = (await SaidOfPersonAsync(earlier))[^1];
        if (what == "not understood")
            await RewriteAsync(format: 99, of: entry);
        else if (what == "another kind")
            await RewriteAsync(json => json["person"]!["kindCode"] = CourtOrderKinds.TexasNondisclosure, of: entry);
        else
            await RewriteAsync(json => json["person"]!["forgotten"]!["status"] = CourtOrders.NoRecords, of: entry);

        Assert.True((await Check.LookAsync(CancellationToken.None)).Unresolved > 0);
        Assert.Empty(await RowsOfTheCheckAsync());
        var report = await CheckAsync();
        Assert.Equal((0, 1), (report.EndedAgain, report.Unresolved));
        var order = await OrderInDbAsync(earlier);
        Assert.Equal((false, SubjectName, (Guid?)null), (order.IsPersonForgotten, order.SubjectName, order.PersonJournalEntryId));
        await using (var db = CreateDb())
            Assert.Empty(await EntriesOf(db, r.IncidentId, r.PersonId).ToListAsync());

        Assert.Equal(1, (await CheckAsync()).Unresolved);
        var said = Assert.Single(await SaidAsync(earlier));
        Assert.Contains("somebody has to look", said.Message, StringComparison.Ordinal);
        Assert.Contains("\"leftToDo\":\"entry-in-doubt\"", said.Payload, StringComparison.Ordinal);
        Assert.All([.. Typed, "forgot", "person"], t => Assert.DoesNotContain(t, said.Message, StringComparison.OrdinalIgnoreCase));
        Assert.Single(await AlertsAsync());
    }
}
