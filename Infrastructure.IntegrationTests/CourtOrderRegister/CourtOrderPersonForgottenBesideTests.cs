using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.CreateArrest;
using Modules.Records.Application.CourtOrderRegister;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Infrastructure.IntegrationTests.CourtOrderRegister;

/// <summary>
/// What stands beside a report that a later order takes a person out of (roadmap 1.20 PR 10c): its case, others of nearly the same name, an earlier order that was
/// withdrawn, and what a restored backup says of a question that nobody has answered.
/// </summary>
public sealed class CourtOrderPersonForgottenBesideTests : CourtOrderPersonForgottenHarness
{
    private const string SetAside = "set aside", Kept = "kept in use";
    private const string NamesArrest = "for the arrest", NamesNoArrest = "for no arrest", GivenToAnother = "against whoever takes their place";

    /// <summary>A later order, confirmed, that takes the person out of the report, and leaves its case: decided as another person's, or kept by the order's own words.</summary>
    private async Task<Guid> TakingOutBesideAsync(Guid incidentId, Guid personId, Guid caseId, string left)
    {
        var orderId = await LogAsync(Today.AddDays(-5));
        await using (var db = CreateDb())
            await TakeOutAsync(orderId, CourtOrders.IncidentRecord, incidentId, personId, await EntriesOf(db, incidentId, personId).ToArrayAsync());
        if (left == Kept)
            await Send(new AddCourtOrderScopeLineCommand(orderId, null, CourtOrders.CaseRecord, caseId, CourtOrders.Retain, Note: "Paragraph 6.", RetainClosed: false));
        await ConfirmAsync(orderId);
        return orderId;
    }

    /// <summary>
    /// A case names nobody by itself: whoever is on its report is on it. An order that covers both would otherwise go on naming the person for the sake of the case, which the later
    /// order leaves alone, and nobody would be asked.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.Restrict, SetAside)]
    [InlineData(CourtOrders.Restrict, Kept)]
    [InlineData(CourtOrders.Seal, SetAside)]
    [InlineData(CourtOrders.Seal, Kept)]
    public async Task Whoever_is_taken_out_of_a_report_is_out_of_its_case(string effect, string left)
    {
        var r = await SuspectOnlyAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        var earlier = await EarlierAsync(effect, r.PersonId, (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));
        BackUp();

        await CarryOutAsync(await TakingOutBesideAsync(r.IncidentId, r.PersonId, caseId, left));

        await AssertForgottenAsync(earlier, r.IncidentId);
        Assert.All((await OrderInDbAsync(earlier)).ScopeLines, l => Assert.True(l.IsPersonOut));

        await RestoreAsync();
        Assert.Equal((0, 0), ((await CheckAsync()).Unresolved, (await CheckAsync()).Unresolved));
        await AssertForgottenAsync(earlier, r.IncidentId);
    }

    /// <summary>A case that the later order lets the agency keep, with a filing against the person, goes on naming them, and so does the earlier order that covers it.</summary>
    [Fact]
    public async Task A_case_that_stays_with_a_filing_against_the_person_still_has_them()
    {
        var r = await SuspectOnlyAsync();
        var caseId = await OpenCaseAsync(r.IncidentId);
        await DraftFilingAsync(caseId, r.PersonId, null);
        var earlier = await EarlierAsync(CourtOrders.Seal, r.PersonId, (CourtOrders.IncidentRecord, r.IncidentId), (CourtOrders.CaseRecord, caseId));

        await CarryOutAsync(await TakingOutBesideAsync(r.IncidentId, r.PersonId, caseId, Kept));

        var order = await OrderInDbAsync(earlier);
        Assert.Equal((false, SubjectName), (order.IsPersonForgotten, order.SubjectName));
        Assert.Equal((true, (string?)null), (order.ScopeLines.Single(l => l.RecordId == r.IncidentId).IsPersonOut, order.ScopeLines.Single(l => l.RecordId == caseId).PersonGone));
    }

    /// <summary>
    /// The arrest went to the prosecutor, as most do, and the person is on the report by it alone. The filing goes with the arrest, or is against whoever takes their place on it, so it
    /// says no more than the arrest does that they are on the report, or in its case.
    /// </summary>
    [Theory]
    [InlineData(CourtOrders.Restrict, NamesArrest)]
    [InlineData(CourtOrders.Seal, NamesNoArrest)]
    [InlineData(CourtOrders.Restrict, GivenToAnother)]
    public async Task A_filing_that_does_not_stay_against_the_person_keeps_them_on_nothing(string effect, string filing)
    {
        var a = await QuietArrestAsync("AR-26-PF8");
        await PutOnReportAsync(a.IncidentId, await CreateNameAsync("Thornbury", "Ambrose", new DateTime(1984, 2, 6)), "Victim");
        var caseId = await OpenCaseAsync(a.IncidentId);
        var filingId = await DraftFilingAsync(caseId, a.NameId, filing == NamesNoArrest ? null : a.ArrestId);
        await DeliverOutboxAsync();
        var earlier = await EarlierAsync(effect, a.NameId, (CourtOrders.IncidentRecord, a.IncidentId), (CourtOrders.CaseRecord, caseId));
        Guid later, real = default;
        if (filing == GivenToAnother)
        {
            (later, real) = (await MistakenAsync(), await RealAsync());
            await LineAsync(later, a.ArrestId, a.NameId, real);
            await ConfirmAsync(later);
        }
        else
            later = await ConfirmedAsync((CourtOrders.ArrestRecord, a.ArrestId));
        BackUp();

        await CarryOutAsync(later);
        await AssertGoneAsync();

        await RestoreAsync();
        Assert.Equal((0, 0), ((await CheckAsync()).Unresolved, (await CheckAsync()).Unresolved));
        await AssertGoneAsync();

        async Task AssertGoneAsync()
        {
            await AssertForgottenAsync(earlier, a.IncidentId);
            Assert.All((await OrderInDbAsync(earlier)).ScopeLines, l => Assert.True(l.IsPersonOut));
            await using var db = CreateDb();
            Assert.Equal(filing == GivenToAnother ? [(filingId, real)] : Array.Empty<(Guid, Guid)>(),
                await db.CaseFilings.IgnoreQueryFilters().Select(f => ValueTuple.Create(f.Id, f.DefendantNameId)).ToListAsync());
        }
    }

    /// <summary>Two arrests of the person, each with its filing, and one goes: by the other they are on the report still, and the earlier order goes on knowing them.</summary>
    [Fact]
    public async Task A_filing_for_an_arrest_that_stays_keeps_the_person_on_the_report()
    {
        var a = await QuietArrestAsync("AR-26-PF9");
        await Send(new CreateArrestCommand(a.NameId, DateTime.UtcNow.Date.AddDays(-20).AddHours(10), [a.IncidentNumber], "AR-26-PF10"));
        Guid second;
        await using (var read = CreateDb())
            second = await read.Arrests.Where(x => x.NameId == a.NameId && x.Id != a.ArrestId).Select(x => x.Id).SingleAsync();
        var caseId = await OpenCaseAsync(a.IncidentId);
        await DraftFilingAsync(caseId, a.NameId, a.ArrestId);
        var stays = await DraftFilingAsync(caseId, a.NameId, second);
        await DeliverOutboxAsync();
        var earlier = await EarlierAsync(CourtOrders.Restrict, a.NameId, (CourtOrders.IncidentRecord, a.IncidentId));

        await CarryOutAsync(await ConfirmedAsync((CourtOrders.ArrestRecord, a.ArrestId)));

        var order = await OrderInDbAsync(earlier);
        Assert.Equal((false, SubjectName, (string?)null), (order.IsPersonForgotten, order.SubjectName, Assert.Single(order.ScopeLines).PersonGone));
        await using var db = CreateDb();
        Assert.Equal(stays, await db.CaseFilings.Select(f => f.Id).SingleAsync());
    }

    /// <summary>Twins have one date of birth, and the name index finds the one by the other's name. Somebody can also be on the report by their arrest alone.</summary>
    [Theory]
    [InlineData("a name that sounds the same")]
    [InlineData("one of the same name by an arrest")]
    public async Task Somebody_who_could_be_a_twin_is_asked_about(string why)
    {
        var arrested = why == "one of the same name by an arrest" ? await QuietArrestAsync("AR-26-PF7") : await QuietArrestAsync("AR-26-PF7", "Vexley", "Orson");
        var person = await CreateNameAsync("Quillfeather", "Marlowe", Born.ToDateTime(TimeOnly.MinValue));
        await PutOnReportAsync(arrested.IncidentId, person, "Suspect");
        await DeliverOutboxAsync();
        var earlier = await SealedForAsync(why == "a name that sounds the same" ? "Marlow Quillfeather" : SubjectName, Born, (CourtOrders.IncidentRecord, arrested.IncidentId));

        await TakenOutAsync(arrested.IncidentId, person);

        var order = await OrderInDbAsync(earlier);
        Assert.Equal((false, true), (order.IsPersonForgotten, Assert.Single(order.ScopeLines).IsPersonInDoubt));
        await AnswerAsync(earlier, stillOnRecord: false);
        await AssertForgottenAsync(earlier, arrested.IncidentId);
    }

    /// <summary>The check after a restore asks again, and says no more of it than the first time: no row of the trail, no event, and the version the order had.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    public async Task A_question_that_comes_back_with_a_backup_is_told_to_nobody_else(bool? answer)
    {
        var r = await SuspectOnlyAsync();
        var earlier = await SealedForAsync(SubjectName, null, (CourtOrders.IncidentRecord, r.IncidentId));
        var version = await VersionAsync(earlier);
        BackUp();
        await TakenOutAsync(r.IncidentId, r.PersonId);
        if (answer is { } stillOnRecord)
            await AnswerAsync(earlier, stillOnRecord);
        Assert.Equal(version, await VersionAsync(earlier));

        await RestoreAsync();
        var trail = await TrailOfAsync(earlier);
        Assert.Equal((0, 0), ((await CheckAsync()).Unresolved, (await CheckAsync()).Unresolved));

        Assert.Equal(answer is null, await IsWaitedForAsync(earlier));
        Assert.Equal(version, await VersionAsync(earlier));
        Assert.Equal(trail, await TrailOfAsync(earlier));
        Assert.DoesNotContain(await RowsOfTheCheckAsync(), a => a.AggregateId == earlier);
        Assert.NotNull((await OrderInDbAsync(earlier)).PersonJournalEntryId);
    }

    /// <summary>
    /// An order that was withdrawn has no entry of anything done, so what the journal says of its person is no contradiction. One that the backup has as open, and that marks
    /// records, is put right while open, and asks again after it is withdrawn again.
    /// </summary>
    [Theory]
    [InlineData("withdrawn", null)]
    [InlineData("withdrawn", true)]
    [InlineData("withdrawn", false)]
    [InlineData("open", null)]
    public async Task An_order_that_was_withdrawn_is_asked_about_again(string backUpAt, bool? answer)
    {
        var r = await SuspectOnlyAsync();
        var withdrawn = await LogForAsync(CourtOrderKinds.TexasJuvenileSealing, SubjectName, null);
        await Send(new AddCourtOrderScopeLineCommand(withdrawn, null, CourtOrders.IncidentRecord, r.IncidentId, CourtOrders.Seal, Instruction: "Adviser: as the order says."));
        if (backUpAt == "open")
            BackUp();
        await WithdrawAsync();
        if (backUpAt == "withdrawn")
            BackUp();
        await TakenOutAsync(r.IncidentId, r.PersonId);
        Assert.True(Assert.Single((await OrderInDbAsync(withdrawn)).ScopeLines).IsPersonInDoubt);
        if (answer is { } stillOnRecord)
            await AnswerAsync(withdrawn, stillOnRecord);

        await RestoreAsync();
        await SoundAsync();
        if (backUpAt == "open")
        {
            // An open order that marks records is asked while it is open.
            Assert.True(await IsWaitedForPersonAsync());
            await WithdrawAsync();
            await SoundAsync();
        }

        var order = await OrderInDbAsync(withdrawn);
        Assert.Equal((CourtOrders.Withdrawn, answer == false, answer == false ? string.Empty : SubjectName), (order.Status, order.IsReduced, order.SubjectName));
        Assert.Equal(answer is null, await IsWaitedForPersonAsync());
        Assert.DoesNotContain(await RowsOfTheCheckAsync(), a => a.ActionType == IntegrityActions.RestoredOrderEnded && a.Payload.Contains("entry-in-doubt", StringComparison.Ordinal));

        async Task SoundAsync()
        {
            Assert.Equal(0, (await CheckAsync()).Unresolved);
            Assert.False((await CheckAsync()).NeedsAttention);
        }
        async Task<bool> IsWaitedForPersonAsync() => Assert.Single((await GetAsync(withdrawn)).ScopeLines).PersonToCheck;
        async Task WithdrawAsync()
        {
            await Send(new ProposeCourtOrderCloseCommand(withdrawn, null, CourtOrders.Withdrawn, "Quillfeather's attorney called."));
            var clerk = Acting;
            ActAs(Supervisor, AgencyA);
            await Send(new ConfirmCourtOrderCloseCommand(withdrawn, CourtOrders.Withdrawn, await VersionAsync(withdrawn)));
            ActAs(clerk.UserId, clerk.AgencyId);
        }
    }

    /// <summary>The list of the copies that left goes with the person: an empty one would say that nothing left.</summary>
    [Fact]
    public async Task The_list_of_the_copies_that_left_is_refused_once_it_went()
    {
        var r = await SuspectOnlyAsync();
        var earlier = await EarlierAsync(CourtOrders.Seal, r.PersonId, (CourtOrders.IncidentRecord, r.IncidentId));
        Assert.NotNull(await CopiesAsync(earlier));

        await TakenOutAsync(r.IncidentId, r.PersonId);

        await AssertForgottenAsync(earlier, r.IncidentId);
        Assert.Equal("court-order.reduced", (await Assert.ThrowsAsync<DomainException>(() => CopiesAsync(earlier))).Code);
    }
}
