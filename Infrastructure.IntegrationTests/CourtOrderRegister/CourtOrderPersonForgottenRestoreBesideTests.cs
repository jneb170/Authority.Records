using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// The check after a restore, beside the order whose person was taken out (roadmap 1.20 PR 10c; 3.3, D29): an inspection order, one that was corrected, one that is about
/// somebody else, one that nothing in the journal carries out again, and one whose turn a record of another matter must not hold up.
/// </summary>
public sealed class CourtOrderPersonForgottenRestoreBesideTests : CourtOrderPersonForgottenHarness
{
    private const string Others = "881200PA4";
    private const string WasFbi = "551209HC3", WasOthers = "660012DD8";

    [Theory]
    [InlineData("listed", false)]
    [InlineData("listed", true)]
    [InlineData("opened", true)]
    public async Task An_inspection_order_is_closed_and_forgotten_again(string backUpAt, bool opened)
    {
        var r = await SharedReportAsync();
        await SealedForAsync(SubjectName, Born, (CourtOrders.IncidentRecord, r.IncidentId));
        var inspecting = await InspectionAsync(open: false);
        await Send(new AddCourtOrderScopeLineCommand(inspecting, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Inspect));
        if (backUpAt == "listed")
            BackUp();
        if (opened)
            await OpenInspectionAsync(inspecting);
        if (backUpAt == "opened")
            BackUp();
        await TakenOutAsync(r);
        await RestoreAsync();

        var report = await CheckAsync();
        Assert.Equal((0, 0, 0), (report.Unresolved, report.Held, report.Damaged));
        var rows = (await RowsOfTheCheckAsync()).Count;
        Assert.False((await CheckAsync()).NeedsAttention);
        Assert.Equal(rows, (await RowsOfTheCheckAsync()).Count);

        var order = await OrderInDbAsync(inspecting);
        Assert.Equal((opened ? CourtOrders.Verified : CourtOrders.Withdrawn, true, string.Empty), (order.Status, order.IsReduced, order.SubjectName));
        Assert.Equal(((string?)null, (string?)null), (order.InspectorName, order.CauseNumber));
        Assert.Equal(r.IncidentId, Assert.Single(order.ScopeLines).RecordId);
    }

    /// <summary>Corrected to somebody else after the later order, it is about them in every backup from then on, and what was said of the first person is not said of them.</summary>
    [Fact]
    public async Task An_order_corrected_to_somebody_else_is_not_forgotten_after_a_restore()
    {
        var r = await SuspectOnlyAsync();
        var earlier = await NondisclosureAsync(r.PersonId, (CourtOrders.IncidentRecord, r.IncidentId));
        await TakenOutAsync(r.IncidentId, r.PersonId);
        BackUp();
        await Send(new UpdateCourtOrderCommand(earlier, null, Court, CauseNumber, "Example", Today.AddDays(-40), Today.AddDays(-5), Other, OtherBorn));
        await Send(new ChangeCourtOrderScopeLineCommand(earlier, null, (await OrderInDbAsync(earlier)).ScopeLines.Single().Id, CourtOrders.Restrict, r.OtherId));
        await ConfirmAsync(earlier);
        await CarryOutAsync(earlier);
        await EndAsync(earlier);
        await RestoreAsync();

        await CheckAsync();
        await CheckAsync();

        var line = Assert.Single((await OrderInDbAsync(earlier)).ScopeLines);
        Assert.Equal((r.OtherId, false), (line.PersonNameId, line.IsPersonOut));
    }

    /// <summary>
    /// A seal about somebody else emptied the person's numbers too, since they were on its report (B7). Taken out of it again, the seal gives them up again, and never puts them
    /// back on the name at its lift: what it keeps of whoever stays does go back.
    /// </summary>
    [Theory]
    [InlineData("before the seal")]
    [InlineData("sealed")]
    public async Task A_seal_about_somebody_else_does_not_keep_the_persons_numbers_again(string backUpAt)
    {
        var r = await SharedReportAsync();
        // And what each was before (roadmap 1.29, D16).
        await TypeAsync(r.PersonId, CourtOrders.NameFbiNumber, WasFbi, Fbi);
        await TypeAsync(r.OtherId, CourtOrders.NameFbiNumber, WasOthers, Others);
        var sealing = await SealingForAsync(Other, OtherBorn, (CourtOrders.IncidentRecord, r.IncidentId));
        await ClearEveryNameFieldAsync(sealing);
        if (backUpAt == "before the seal")
            BackUp();
        await CarryOutAsync(sealing);
        await EndAsync(sealing);
        if (backUpAt == "sealed")
            BackUp();
        await TakenOutAsync(r);
        var kept = await KeptAsync();
        Assert.DoesNotContain(Fbi, kept);
        await RestoreAsync();

        await CheckAsync();
        await CheckAsync();

        Assert.Equal(kept, await KeptAsync());
        if (backUpAt == "before the seal")
            await EndAsync(sealing);
        await LiftSealAsync(sealing);
        Assert.Equal(((string?)null, Others), ((await NameAsync(r.PersonId)).FbiNumber, (await NameAsync(r.OtherId)).FbiNumber));
        await using var db = CreateDb();
        Assert.Equal(new[] { (Others, (Guid?)null), (WasOthers, null) }.Order(),
            (await db.IndexFacts.AsNoTracking().Where(f => f.Field == "fbi-number").Select(f => new { f.Value, f.ClosedByOrderLineId }).ToListAsync()).Select(f => (f.Value!, f.ClosedByOrderLineId)).Order());

        async Task<List<string?>> KeptAsync() =>
            Assert.Single((await OrderInDbAsync(sealing)).ScopeLines).NameFields.Select(f => f.Kept).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The same of somebody whom the report named by a filing alone, for the arrest that the later order removes: the report is on none of that order's lines, and they are on it no
    /// more all the same.
    /// </summary>
    [Fact]
    public async Task Nor_does_it_keep_those_of_somebody_who_went_with_their_arrest_and_its_filing()
    {
        var a = await QuietArrestAsync("AR-26-PF11");
        var other = await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1));
        await PutOnReportAsync(a.IncidentId, other, "Suspect");
        await DraftFilingAsync(await OpenCaseAsync(a.IncidentId), a.NameId, a.ArrestId);
        await DeliverOutboxAsync();
        await SetNameFieldsAsync(a.NameId, Fbi);
        await SetNameFieldsAsync(other, Others);
        var sealing = await SealingForAsync(Other, OtherBorn, (CourtOrders.IncidentRecord, a.IncidentId));
        await ClearEveryNameFieldAsync(sealing);
        await CarryOutAsync(sealing);
        await EndAsync(sealing);
        Assert.Equal(new[] { Others, Fbi }.Order(StringComparer.Ordinal), await KeptAsync());
        var later = await ConfirmedAsync((CourtOrders.ArrestRecord, a.ArrestId));
        BackUp();
        await CarryOutAsync(later);
        Assert.Equal([Others], await KeptAsync());
        await RestoreAsync();

        await CheckAsync();
        await CheckAsync();

        Assert.Equal([Others], await KeptAsync());
        await LiftSealAsync(sealing);
        Assert.Equal(((string?)null, Others), ((await NameAsync(a.NameId)).FbiNumber, (await NameAsync(other)).FbiNumber));

        async Task<List<string?>> KeptAsync() =>
            Assert.Single((await OrderInDbAsync(sealing)).ScopeLines).NameFields.Select(f => f.Kept).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>An arrest of another matter is back and cannot be removed again while its evidence is in custody, for years perhaps. It holds up what became of its own order alone.</summary>
    [Fact]
    public async Task A_record_of_another_matter_that_is_in_the_way_holds_up_nothing()
    {
        var r = await SuspectOnlyAsync();
        var earlier = await EarlierAsync(CourtOrders.Restrict, r.PersonId, (CourtOrders.IncidentRecord, r.IncidentId));
        var elsewhere = await QuietArrestAsync("AR-26-PF2", "Brackenbury", "Thaddeus");
        var stuck = await ConfirmedAsync((CourtOrders.ArrestRecord, elsewhere.ArrestId));
        BackUp();
        await CarryOutAsync(stuck);
        await TakenOutAsync(r.IncidentId, r.PersonId);
        await RestoreAsync();
        await TakeEvidenceAsync(elsewhere.ArrestId);

        Assert.True((await CheckAsync()).Unresolved > 0);

        await AssertForgottenAsync(earlier, r.IncidentId);
    }

    /// <summary>
    /// The record in the way is the person's own arrest, on the same report, which nobody else's order names: they are on that report by it again, so the earlier order waits, and
    /// forgets them once it is gone.
    /// </summary>
    [Fact]
    public async Task The_persons_own_arrest_in_the_way_holds_up_the_order_on_its_report()
    {
        var a = await QuietArrestAsync("AR-26-PF3");
        await PutOnReportAsync(a.IncidentId, await CreateNameAsync("Vexley", "Orson", new DateTime(1979, 9, 1)), "Suspect");
        await DeliverOutboxAsync();
        var earlier = await EarlierAsync(CourtOrders.Restrict, a.NameId, (CourtOrders.IncidentRecord, a.IncidentId));
        var later = await ConfirmedAsync((CourtOrders.ArrestRecord, a.ArrestId));
        BackUp();
        await CarryOutAsync(later);
        await AssertForgottenAsync(earlier, a.IncidentId);
        await RestoreAsync();
        await TakeEvidenceAsync(a.ArrestId);

        await CheckAsync();
        var order = await OrderInDbAsync(earlier);
        Assert.Equal((false, SubjectName), (order.IsPersonForgotten, order.SubjectName));

        await ClearTheWayAsync();
        await CheckAsync();
        await AssertForgottenAsync(earlier, a.IncidentId);
    }

    /// <summary>An order that seals and exempted its one record changed nothing, so the journal has nothing to carry it out again by: somebody is told once, and then it is put right.</summary>
    [Fact]
    public async Task An_order_that_changed_no_record_is_somebodys_to_carry_out_again()
    {
        var r = await SuspectOnlyAsync();
        var earlier = await LogForAsync(CourtOrderKinds.TexasJuvenileSealing, SubjectName, Born);
        await Send(new AddCourtOrderScopeLineCommand(earlier, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Exempt, Note: "Paragraph 6."));
        await ConfirmAsync(earlier);
        BackUp();
        await CarryOutAsync(earlier);
        await EndAsync(earlier);
        await TakenOutAsync(r.IncidentId, r.PersonId);
        await AssertForgottenAsync(earlier, r.IncidentId);
        await RestoreAsync();

        await CheckAsync();
        Assert.Equal(1, (await CheckAsync()).Unresolved);

        var said = Assert.Single(await RowsOfTheCheckAsync(), a => a.AggregateId == earlier);
        Assert.Contains("\"leftToDo\":\"not-carried-out\"", said.Payload, StringComparison.Ordinal);
        Assert.All([.. Typed, "forgot", "person"], t => Assert.DoesNotContain(t, said.Message!, StringComparison.OrdinalIgnoreCase));

        await CarryOutAsync(earlier);
        Assert.Equal(0, (await CheckAsync()).Unresolved);
        await AssertForgottenAsync(earlier, r.IncidentId);
    }
}
