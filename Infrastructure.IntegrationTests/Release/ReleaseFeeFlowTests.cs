using System.Text;
using Authority.Records.Testing;
using Infrastructure.IntegrationTests.MasterIndices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration;
using Modules.Records.Application.Release;
using Modules.Records.Application.Release.Fees;
using Modules.Records.Application.Release.Letters;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Release;

/// <summary>
/// What a records request costs (Documents/specs/3.4-letters-and-fees.md, part "Fees") through the real pipeline on SQLite:
/// no estimate before the rates are confirmed, an estimate over $40 goes out only as its statement letter, a deposit is
/// asked for only where Gov't Code 552.263 allows and its arrival moves the statutory date and never the production date,
/// a final charge stays under what the statements allow, and no card number is kept. The amounts are worked by hand in
/// <c>ReleaseFeesTests</c>; here they are the state's own rates: $0.10 a page, $15.00 an hour, 20 percent overhead.
/// </summary>
public sealed class ReleaseFeeFlowTests : MasterIndexHarness
{
    private const string RequesterName = "Quentin Requesterly";

    // 16:00 UTC on Monday 9 November 2026 is that morning in Texas (ReleaseRequestFlowTests works its dates from it).
    private static readonly DateTime Received = new(2026, 11, 9, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly ReceivedOn = new(2026, 11, 9);

    private static readonly IReadOnlySet<string> Clerk = new HashSet<string>(Permissions.Agency);

    public ReleaseFeeFlowTests() => ActWith(Clerk);

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IUserDirectory>(new Directory());

    private sealed class Directory : IUserDirectory
    {
        public Task<IReadOnlyList<AgencyUserDto>> GetAgencyUsersAsync(Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AgencyUserDto>>(agencyId == AgencyA ? [new AgencyUserDto(UserA, "Dana Signwell", null, true, [])] : []);

        public Task<bool> BelongsToAgencyAsync(Guid userId, Guid agencyId, CancellationToken cancellationToken = default) =>
            Task.FromResult(agencyId == AgencyA && userId == UserA);
    }

    private async Task<Guid> LogAsync(string name = RequesterName, DateTime? received = null) =>
        (await Send(new LogReleaseRequestCommand(name, null, "quentin@example.test", ReleaseRequests.PublicRequester,
            ReleaseRequests.Email, "Every report of the burglary on Elm Street.", received ?? Received))).Id;

    /// <summary>The agency confirms the state's own rates, and says how large it is.</summary>
    private async Task ConfirmRatesAsync(string? largeStaff = "Yes")
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseFeeRates, ReleaseFeeRules.Texas.StateRates.ToString()));
        if (largeStaff is not null)
            await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseLargeStaff, largeStaff));
    }

    private DateOnly Today()
    {
        using var scope = Provider.CreateScope();
        var zone = scope.ServiceProvider.GetRequiredService<IAgencyTimeZoneProvider>().GetTimeZone(Acting.AgencyId);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, zone));
    }

    private async Task<PublicRecordsCalendar> CalendarAsync()
    {
        using var scope = Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<IApplicationDbContext>();
        return (await ReleaseSettings.ReadAsync(db, Acting.AgencyId, default)).Calendar;
    }

    private static ReleaseFeeLineEntry Pages(long count) => new(ReleaseFees.StandardPage, count);
    private static ReleaseFeeLineEntry Labor(long quarterHours, string? purpose = null) => new(ReleaseFees.Labor, quarterHours, Purpose: purpose);

    private Task<ReleaseFeeStatementDto> EstimateAsync(Guid requestId, params ReleaseFeeLineEntry[] lines) =>
        Send(new StartReleaseFeeStatementCommand(requestId, ReleaseFeeStatements.Estimate, lines));

    private Task<ReleaseFeeStatementDto> FinalChargeAsync(Guid requestId, params ReleaseFeeLineEntry[] lines) =>
        Send(new StartReleaseFeeStatementCommand(requestId, ReleaseFeeStatements.FinalCharge, lines));

    private async Task<ReleaseRequestDto> RequestAsync(Guid requestId) => (await Send(new GetReleaseRequestQuery(requestId)))!;

    private async Task<Guid?> VersionAsync(Guid requestId) => Guid.Parse((await RequestAsync(requestId)).Version);

    /// <summary>Writes money down, dated today, on the request as it stands.</summary>
    private async Task<Guid> PayAsync(
        Guid requestId, string kind, Guid? statementId, long cents, string method, string? receipt = null, string? payer = null, string? Note = null) =>
        await Send(new RecordReleasePaymentCommand(requestId, kind, statementId, cents, Today(), method, await VersionAsync(requestId), receipt, payer, Note));

    private async Task<ReleaseFeeStatementDto> TellAsync(Guid requestId, ReleaseFeeStatementDto statement)
    {
        await Send(new TellReleaseFeeCommand(requestId, statement.Id, Guid.Parse(statement.Version), Today(), ReleaseLetters.InPerson));
        return await StatementAsync(requestId, statement.Id);
    }

    private async Task<ReleaseFeeStatementDto> StatementAsync(Guid requestId, Guid id) =>
        (await RequestAsync(requestId)).Fees!.Statements.Single(s => s.Id == id);

    private async Task<string> CodeOf(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    /// <summary>Writes the statement letter of an estimate, makes it final and marks it sent today; returns the letter's text as stored.</summary>
    private async Task<(Guid LetterId, string Text)> SendByLetterAsync(Guid requestId, ReleaseFeeStatementDto estimate)
    {
        var letterId = await Send(new StartReleaseFeeLetterCommand(requestId, estimate.Id, Guid.Parse(estimate.Version)));
        var read = (await Send(new GetReleaseLetterQuery(requestId, letterId)))!;
        var final = await Send(new FinalizeReleaseLetterCommand(requestId, letterId, Guid.Parse(read.Version), TextChecked: true, read.TextFingerprint));
        await Send(new MarkReleaseLetterSentCommand(requestId, letterId, Guid.Parse(final.Version), Today(), ReleaseLetters.FirstClassMail));
        return (letterId, Encoding.UTF8.GetString((await Send(new GetReleaseLetterFileQuery(requestId, letterId))).Content));
    }

    [Fact]
    public async Task No_estimate_is_made_until_the_agency_has_confirmed_its_rates()
    {
        var requestId = await LogAsync();

        Assert.Equal("release.fees.rates-unconfirmed", await CodeOf(() => EstimateAsync(requestId, Pages(10))));
        var fees = (await RequestAsync(requestId)).Fees!;
        Assert.False(fees.RatesConfirmed);
        Assert.Empty(fees.Statements);
    }

    [Fact]
    public async Task An_estimate_of_forty_dollars_or_less_is_told_plainly_and_has_no_last_day_for_an_answer()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();

        // 40 pages at $0.10 is $4.00. The hour of labor is typed and not charged: 50 or fewer pages (552.261(a)).
        var estimate = await EstimateAsync(requestId, Pages(40), Labor(4));
        Assert.Equal(4_00, estimate.TotalCents);
        Assert.False(estimate.NeedsLetter);
        var labor = estimate.Lines.Single(l => l.Kind == ReleaseFees.Labor);
        Assert.Equal(0, labor.AmountCents);
        Assert.Contains("552.261(a)", labor.Rule);

        await Send(new TellReleaseFeeCommand(requestId, estimate.Id, Guid.Parse(estimate.Version), Today(), ReleaseLetters.Email));

        var told = await StatementAsync(requestId, estimate.Id);
        Assert.Equal(ReleaseFeeStatements.Sent, told.Status);
        Assert.False(told.Itemized);
        Assert.Null(told.AnswerDueOn);
        var request = await RequestAsync(requestId);
        Assert.Contains(request.Entries, e => e.Kind == ReleaseRequests.FeeStatementSent && e.Note!.Contains("$4.00"));
        Assert.Empty(request.Fees!.Notices);
        // A plain notice is not the itemized statement: with none sent, no more than $40 is collected (1 TAC 70.7(a)).
        Assert.Equal(40_00, request.Fees.FinalChargeMaxCents);
    }

    [Fact]
    public async Task An_estimate_over_forty_dollars_goes_out_only_as_its_letter_which_carries_the_lines_and_the_required_statements()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();

        // 200 pages $20.00; 2 hours of labor $30.00; overhead 20 percent of the labor $6.00: $56.00.
        var estimate = await EstimateAsync(requestId, Pages(200), Labor(8));
        Assert.Equal(56_00, estimate.TotalCents);
        Assert.True(estimate.NeedsLetter);
        Assert.False(estimate.Allowed.Tell);
        Assert.Equal("release.fees.letter", await CodeOf(() =>
            Send(new TellReleaseFeeCommand(requestId, estimate.Id, Guid.Parse(estimate.Version), Today(), ReleaseLetters.Email))));

        var letterId = await Send(new StartReleaseFeeLetterCommand(requestId, estimate.Id, Guid.Parse(estimate.Version)));

        // While the letter is written the estimate does not change, and is not thrown away.
        var inLetter = await StatementAsync(requestId, estimate.Id);
        Assert.Equal(letterId, inLetter.LetterId);
        Assert.Equal("release.fees.in-letter", await CodeOf(() =>
            Send(new SaveReleaseFeeStatementCommand(requestId, estimate.Id, Guid.Parse(inLetter.Version), [Pages(10)]))));

        var read = (await Send(new GetReleaseLetterQuery(requestId, letterId)))!;
        Assert.Equal(ReleaseLetters.CostStatement, read.Kind);
        Assert.Empty(read.Missing);
        Assert.Equal(3, read.Preview.Fees!.Rows.Count); // the pages, the labor and its overhead
        var final = await Send(new FinalizeReleaseLetterCommand(requestId, letterId, Guid.Parse(read.Version), TextChecked: true, read.TextFingerprint));
        await Send(new MarkReleaseLetterSentCommand(requestId, letterId, Guid.Parse(final.Version), Today(), ReleaseLetters.FirstClassMail));

        var text = Encoding.UTF8.GetString((await Send(new GetReleaseLetterFileQuery(requestId, letterId))).Content);
        Assert.Contains("Standard paper copies | 200 pages | $0.10 a page | $20.00", text);
        Assert.Contains("Overhead | $30.00 | 20 percent | $6.00", text);
        Assert.Contains("Estimated total: $56.00", text);
        foreach (var (_, phrase) in ReleaseFees.TexasStatementRequirements.Where(r => !r.Phrase.Contains("that method") && r.Statute != "552.2615(d)(1)")) // no other way typed, not an update
            Assert.Contains(phrase, text);

        // Sent through its letter: the last day for the written answer is the 10th business day after (552.2615(b)).
        var sent = await StatementAsync(requestId, estimate.Id);
        Assert.True(sent.Itemized);
        Assert.Equal((await CalendarAsync()).AddBusinessDays(Today(), 10), sent.AnswerDueOn);
        Assert.Null(sent.UnansweredSince);
        var request = await RequestAsync(requestId);
        var entry = Assert.Single(request.Entries, e => e.Kind == ReleaseRequests.FeeStatementSent);
        Assert.Contains("552.2615(b)", entry.Note);
        // The first statement sets the most a final charge may be: under 20 percent above $56.00, so $67.19.
        Assert.Equal(67_19, request.Fees!.FinalChargeMaxCents);
    }

    [Fact]
    public async Task A_letter_thrown_away_frees_its_estimate()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var estimate = await EstimateAsync(requestId, Pages(600));
        var letterId = await Send(new StartReleaseFeeLetterCommand(requestId, estimate.Id, Guid.Parse(estimate.Version)));
        var letter = (await Send(new GetReleaseLetterQuery(requestId, letterId)))!;

        await Send(new DiscardReleaseLetterCommand(requestId, letterId, Guid.Parse(letter.Version), "Written for the wrong estimate."));

        var freed = await StatementAsync(requestId, estimate.Id);
        Assert.Null(freed.LetterId);
        Assert.True(freed.Allowed.Edit);
        var saved = await Send(new SaveReleaseFeeStatementCommand(requestId, estimate.Id, Guid.Parse(freed.Version), [Pages(700)]));
        Assert.Equal(70_00, saved.TotalCents);
    }

    [Fact]
    public async Task The_answer_gives_the_day_to_produce_by_and_an_updated_estimate_names_the_one_before()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var first = await EstimateAsync(requestId, Pages(600));
        await SendByLetterAsync(requestId, first);
        var sent = await StatementAsync(requestId, first.Id);

        await Send(new RecordReleaseFeeAnswerCommand(requestId, first.Id, Guid.Parse(sent.Version), ReleaseFeeStatements.Accepted, Today()));

        // 1 TAC 70.7(h): the information is produced within 10 business days after the written answer, or a later date certified.
        var answered = await StatementAsync(requestId, first.Id);
        Assert.Equal((await CalendarAsync()).AddBusinessDays(Today(), 10), answered.ProduceByOn);
        Assert.Contains((await RequestAsync(requestId)).Fees!.Notices, n => n.Kind == "ProduceBy" && n.Text.Contains("70.7(h)"));

        // $60.00 becomes $90.00: an updated statement, which names the first and replaces it as the limit of the final charge.
        var updated = await EstimateAsync(requestId, Pages(900));
        Assert.Equal(first.Number, updated.ReplacesNumber);
        var (_, text) = await SendByLetterAsync(requestId, updated);
        Assert.Contains($"It replaces estimate {first.Number}", text);
        Assert.Contains("which estimated $60.00", text);
        Assert.Equal(90_00, (await RequestAsync(requestId)).Fees!.FinalChargeMaxCents);

        // Told since that it comes to $30.00: that is the last estimate the requester has, so no more than $40.00 is charged.
        var lower = await TellAsync(requestId, await EstimateAsync(requestId, Pages(300)));
        Assert.Equal(updated.Number, lower.ReplacesNumber);
        Assert.Equal(40_00, (await RequestAsync(requestId)).Fees!.FinalChargeMaxCents);
        Assert.Equal("release.fees.over-limit", await CodeOf(() => FinalChargeAsync(requestId, Pages(401))));
    }

    [Fact]
    public async Task A_letter_started_before_another_estimate_went_out_is_neither_made_final_nor_sent()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        async Task<Guid> StartAsync(ReleaseFeeStatementDto of) =>
            await Send(new StartReleaseFeeLetterCommand(requestId, of.Id, Guid.Parse((await StatementAsync(requestId, of.Id)).Version)));
        async Task<ReleaseLetterDto> ReadAsync(Guid id) => (await Send(new GetReleaseLetterQuery(requestId, id)))!;
        async Task FinalAsync(Guid id) { var l = await ReadAsync(id); await Send(new FinalizeReleaseLetterCommand(requestId, id, Guid.Parse(l.Version), true, l.TextFingerprint)); }
        async Task SentAsync(Guid id) => await Send(new MarkReleaseLetterSentCommand(requestId, id, Guid.Parse((await ReadAsync(id)).Version), Today(), ReleaseLetters.Email));

        // Three estimates with their letters, none sent: the first two final, the third a draft.
        var (one, two, three) = (await EstimateAsync(requestId, Pages(2000)), await EstimateAsync(requestId, Pages(1100)), await EstimateAsync(requestId, Pages(1200)));
        var (first, second, third) = (await StartAsync(one), await StartAsync(two), await StartAsync(three));
        await FinalAsync(first);
        await FinalAsync(second);
        await SentAsync(first);

        // The second says nothing of the first: its words and its limit would be untrue. The page says so before the server refuses.
        Assert.Contains($"Estimate {one.Number} was sent after this letter was started", (await ReadAsync(second)).CannotSend);
        Assert.Equal("release.fees.letter-old", await CodeOf(() => SentAsync(second)));
        Assert.Contains((await ReadAsync(third)).Missing, m => m.Code == "release.fees.letter-old");
        Assert.Equal("release.fees.letter-old", await CodeOf(() => FinalAsync(third)));

        // Thrown away and written again, it names the first, and its own amount is the most the final charge may be.
        await Send(new DiscardReleaseLetterCommand(requestId, second, Guid.Parse((await ReadAsync(second)).Version), "Written before the first went out."));
        Assert.Equal(one.Number, (await StatementAsync(requestId, two.Id)).ReplacesNumber);
        var (_, text) = await SendByLetterAsync(requestId, await StatementAsync(requestId, two.Id));
        Assert.Contains($"It replaces estimate {one.Number}", text);
        Assert.Equal(110_00, (await RequestAsync(requestId)).Fees!.FinalChargeMaxCents);
    }

    [Fact]
    public async Task A_deposit_is_asked_for_only_where_the_law_allows_and_its_arrival_moves_the_statutory_date_never_the_production_date()
    {
        await ConfirmRatesAsync(largeStaff: null);
        var requestId = await LogAsync();
        // $120.00: over $100, so a deposit may be asked for once the agency has said how large it is (552.263(a)).
        var estimate = await EstimateAsync(requestId, Pages(1200));
        await SendByLetterAsync(requestId, estimate);
        var sent = await StatementAsync(requestId, estimate.Id);
        Assert.False(sent.Allowed.AskDeposit);
        Assert.Contains("15 full-time employees", sent.Allowed.DepositRefused);
        Assert.Equal("release.deposit.staff", await CodeOf(() =>
            Send(new AskReleaseDepositCommand(requestId, estimate.Id, Guid.Parse(sent.Version), 60_00, Today()))));

        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseLargeStaff, "Yes"));
        await Send(new AskReleaseDepositCommand(requestId, estimate.Id, Guid.Parse(sent.Version), 60_00, Today()));

        var asked = await StatementAsync(requestId, estimate.Id);
        Assert.Equal((await CalendarAsync()).AddBusinessDays(Today(), 10), asked.DepositDueBefore);
        var before = (await RequestAsync(requestId)).Dates;
        Assert.Equal(ReceivedOn, before.ClockStartsOn);

        // Less than the deposit is a payment, not its arrival.
        Assert.Equal("release.deposit.amount", await CodeOf(() => PayAsync(requestId, ReleasePayments.Deposit, estimate.Id, 30_00, ReleasePayments.Check, "R-1001")));
        var depositId = await PayAsync(requestId, ReleasePayments.Deposit, estimate.Id, 60_00, ReleasePayments.Check, "R-1001");

        // 552.263(e): the request counts as received on the day the deposit is, for the charges and for asking for a ruling.
        var after = await RequestAsync(requestId);
        Assert.Equal(Today(), after.Dates.ClockStartsOn);
        Assert.Equal(before.ProductionDueOn, after.Dates.ProductionDueOn);
        Assert.NotEqual(before.StatutoryDueOn, after.Dates.StatutoryDueOn);
        Assert.Contains(after.Entries, e => e.Kind == ReleaseRequests.DepositReceived && e.Note!.Contains("552.263(e)"));
        Assert.Equal(60_00, after.Fees!.ReceivedCents);
        Assert.Equal(Today(), after.Fees.Statements.Single().DepositReceivedOn);

        // Entered by mistake: reversed with a reason, and the dates count again as before.
        await Send(new ReverseReleasePaymentCommand(requestId, depositId, "Entered on the wrong request."));
        var reversed = await RequestAsync(requestId);
        Assert.Equal(ReceivedOn, reversed.Dates.ClockStartsOn);
        Assert.Equal(before.StatutoryDueOn, reversed.Dates.StatutoryDueOn);
        Assert.Equal(0, reversed.Fees!.ReceivedCents);
        Assert.True(reversed.Fees.Payments.Single().Reversed);
        Assert.Null(reversed.Fees.Statements.Single().DepositReceivedOn);
    }

    [Fact]
    public async Task No_deposit_at_one_hundred_dollars_for_a_large_body_and_one_over_fifty_for_a_small_one()
    {
        await ConfirmRatesAsync(largeStaff: "Yes");
        var requestId = await LogAsync();
        var estimate = await EstimateAsync(requestId, Pages(1000)); // $100.00 exactly: not over $100
        await SendByLetterAsync(requestId, estimate);
        var sent = await StatementAsync(requestId, estimate.Id);
        Assert.False(sent.Allowed.AskDeposit);
        Assert.Equal("release.deposit.not-allowed", await CodeOf(() =>
            Send(new AskReleaseDepositCommand(requestId, estimate.Id, Guid.Parse(sent.Version), 50_00, Today()))));

        // Fewer than 16 full-time employees: over $50 (552.263(a)(2)(B)).
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseLargeStaff, "No"));
        Assert.True((await StatementAsync(requestId, estimate.Id)).Allowed.AskDeposit);
        await Send(new AskReleaseDepositCommand(requestId, estimate.Id, Guid.Parse(sent.Version), 50_00, Today()));
        Assert.Equal(50_00, (await StatementAsync(requestId, estimate.Id)).DepositCents);
    }

    [Fact]
    public async Task A_deposit_for_earlier_unpaid_amounts_needs_accepted_statements_and_more_than_one_hundred_dollars()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();

        Assert.Equal("release.deposit.not-allowed", await CodeOf(async () => await Send(new AskReleaseEarlierUnpaidDepositCommand(
            requestId, 150_00, "Requests R-2026-000002 and R-2026-000005.", StatementsAccepted: false, Today(), await VersionAsync(requestId)))));
        Assert.Equal("release.deposit.not-allowed", await CodeOf(async () => await Send(new AskReleaseEarlierUnpaidDepositCommand(
            requestId, 100_00, "Requests R-2026-000002 and R-2026-000005.", StatementsAccepted: true, Today(), await VersionAsync(requestId)))));

        var id = await Send(new AskReleaseEarlierUnpaidDepositCommand(
            requestId, 100_01, "Requests R-2026-000002 and R-2026-000005.", StatementsAccepted: true, Today(), await VersionAsync(requestId)));

        // 552.263(f) does not name this deposit: it has no day, and nothing counts as withdrawn for it.
        var asked = await StatementAsync(requestId, id);
        Assert.Equal(ReleaseFeeStatements.EarlierUnpaid, asked.Kind);
        Assert.Null(asked.DepositDueBefore);
        Assert.Null(asked.DepositUnpaidSince);
    }

    [Fact]
    public async Task A_final_charge_over_what_the_statement_allows_is_refused_and_one_within_it_is_paid_waived_and_refunded()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var estimate = await EstimateAsync(requestId, Pages(600)); // $60.00
        await SendByLetterAsync(requestId, estimate);

        // 20 percent or more above $60.00 is $72.00: refused (552.2615(d)(2)). $71.90 is under it.
        Assert.Equal("release.fees.over-limit", await CodeOf(() => FinalChargeAsync(requestId, Pages(720))));
        var charge = await FinalChargeAsync(requestId, Pages(719));
        Assert.Equal(71_90, charge.TotalCents);
        await Send(new TellReleaseFeeCommand(requestId, charge.Id, Guid.Parse(charge.Version), Today(), ReleaseLetters.InPerson));

        // 552.221(e): to be paid by the 60th day after the requester was told.
        var told = await StatementAsync(requestId, charge.Id);
        Assert.Equal(Today().AddDays(60), told.PayByOn);
        Assert.Equal(71_90, (await RequestAsync(requestId)).Fees!.BalanceCents);

        await PayAsync(requestId, ReleasePayments.Payment, null, 71_90, ReleasePayments.Cash, "R-2002", "Ana Payer");
        Assert.Equal(0, (await RequestAsync(requestId)).Fees!.BalanceCents);

        // Reduced to $50.00 in the public interest (552.267): $21.90 is owed back, and refunded as a line of its own.
        await Send(new WaiveReleaseFeeCommand(requestId, charge.Id, Guid.Parse(told.Version), ReleaseFeeStatements.PublicInterest, 50_00,
            "The copies go to the neighborhood association's safety meeting."));
        Assert.Equal(-21_90, (await RequestAsync(requestId)).Fees!.BalanceCents);
        Assert.Equal("release.payment.refund", await CodeOf(() => PayAsync(requestId, ReleasePayments.Refund, null, 80_00, ReleasePayments.Check)));
        await PayAsync(requestId, ReleasePayments.Refund, null, 21_90, ReleasePayments.Check, "R-2003");

        var settled = await RequestAsync(requestId);
        Assert.Equal(0, settled.Fees!.BalanceCents);
        Assert.Equal(2, settled.Fees.Payments.Count);
        Assert.Contains(settled.Entries, e => e.Kind == ReleaseRequests.ChargeWaived && e.Note!.Contains("reduced to $50.00"));
    }

    [Fact]
    public async Task A_text_that_looks_like_a_card_number_is_refused_and_nothing_of_it_is_stored()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();

        Assert.Equal("release.payment.card-number", await CodeOf(() => PayAsync(requestId, ReleasePayments.Payment, null, 4_00, ReleasePayments.CardAtCounter, "4111 1111 1111 1111")));
        Assert.Equal("release.payment.card-number", await CodeOf(() => PayAsync(requestId, ReleasePayments.Payment, null, 4_00, ReleasePayments.CardAtCounter, "R-1", Note: "card 4111-1111-1111-1111")));

        Assert.Equal("release.payment.card-number", await CodeOf(() => EstimateAsync(requestId, Pages(10),
            new ReleaseFeeLineEntry(ReleaseFees.CardFee, 0, 1_25, Note: "on 4111 1111 1111 1111"))));

        await using var db = CreateDb();
        Assert.False(await db.ReleasePayments.IgnoreQueryFilters().AnyAsync());
        Assert.False(await db.ReleaseFeeStatements.IgnoreQueryFilters().AnyAsync());
    }

    [Fact]
    public async Task A_deposit_that_arrives_after_a_ruling_was_requested_is_written_down_and_moves_no_date()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var estimate = await EstimateAsync(requestId, Pages(1200));
        await SendByLetterAsync(requestId, estimate);
        await Send(new AskReleaseDepositCommand(requestId, estimate.Id, Guid.Parse((await StatementAsync(requestId, estimate.Id)).Version), 60_00, Today()));
        await Send(new RecordReleaseRequestStepCommand(requestId, null, ReleaseRequests.RulingRequestedEntry, Today().AddDays(-1), null)); // on its own day the deposit counts
        var before = (await RequestAsync(requestId)).Dates;

        await PayAsync(requestId, ReleasePayments.Deposit, estimate.Id, 60_00, ReleasePayments.Check, "R-1001");

        var after = await RequestAsync(requestId);
        Assert.Equal(before.ClockStartsOn, after.Dates.ClockStartsOn);
        Assert.Equal(before.StatutoryDueOn, after.Dates.StatutoryDueOn);
        Assert.Equal(before.RulingSubmissionDueOn, after.Dates.RulingSubmissionDueOn);
        Assert.Contains(after.Entries, e => e.Kind == ReleaseRequests.DepositReceived && e.Note!.Contains("the dates stay"));
        Assert.Equal(60_00, after.Fees!.ReceivedCents);
    }

    [Fact]
    public async Task A_months_payments_are_a_file_for_the_finance_office_with_every_entry_and_no_ones_name()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var otherId = await LogAsync(name: "Petra Otherly");
        var day = Today();
        await PayAsync(requestId, ReleasePayments.Payment, null, 12_50, ReleasePayments.Cash, "=R-1", "Ana Payer", "Paid by her sister");
        var wrong = await PayAsync(requestId, ReleasePayments.Payment, null, 7_00, ReleasePayments.Check, "R-2");
        await Send(new ReverseReleasePaymentCommand(requestId, wrong, "Entered on the wrong request."));
        await PayAsync(requestId, ReleasePayments.Refund, null, 2_25, ReleasePayments.Check, "R-3");
        await PayAsync(otherId, ReleasePayments.Payment, null, 1000_00, ReleasePayments.MoneyOrder);

        var file = await Send(new ExportReleasePaymentsCommand(day.Year, day.Month));
        var rows = Encoding.UTF8.GetString(file.Content).TrimStart('\uFEFF').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Paid on,Request,Entry,How paid,Receipt,Amount,Counts as,Written down on,Written down by,Reversed on", rows[0]);
        var (paid, number) = ($"{day:yyyy-MM-dd}", (await RequestAsync(requestId)).Number);
        // Several entries of one request each keep their row. A typed receipt cannot be a formula; an amount below zero stays a number.
        Assert.StartsWith($"{paid},{number},Payment,Cash,'=R-1,12.50,12.50,", rows[1]);
        Assert.StartsWith($"{paid},{number},Payment,Check,R-2,7.00,0.00,", rows[2]);
        Assert.EndsWith($",{paid}", rows[2]); // reversed today
        Assert.StartsWith($"{paid},{number},Refund,Check,R-3,2.25,-2.25,", rows[3]);
        Assert.StartsWith($"{paid},{(await RequestAsync(otherId)).Number},Payment,Money order,,1000.00,1000.00,", rows[4]);
        Assert.Equal(4, file.RowCount);
        Assert.Equal([requestId, otherId], file.Records.Select(r => r.Id));
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(rows), "Quentin", "Requesterly", "Otherly", "Ana Payer", "sister", "wrong request");

        await using (var db = CreateDb())
        {
            var output = Assert.Single(await db.RecordOutputs.Where(o => o.OutputType == RecordOutputs.ReleasePaymentList).ToListAsync());
            Assert.Equal((4, RecordOutputs.Csv), (output.RowCount, output.Format));
        }

        // Another month has none of them, and the file is for those who read the request log and may export.
        Assert.Equal(0, (await Send(new ExportReleasePaymentsCommand(day.AddMonths(-2).Year, day.AddMonths(-2).Month))).RowCount);
        ActWith(Clerk.Where(p => p != Permissions.RecordsExport).ToHashSet());
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new ExportReleasePaymentsCommand(day.Year, day.Month)));
        ActWith(Clerk.Where(p => p != Permissions.ReleaseRead).ToHashSet());
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new ExportReleasePaymentsCommand(day.Year, day.Month)));
    }

    [Fact]
    public async Task A_request_changed_in_answer_to_a_deposit_is_logged_as_a_new_request_and_each_names_the_other()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var estimate = await EstimateAsync(requestId, Pages(1200));
        await SendByLetterAsync(requestId, estimate);
        var sent = await StatementAsync(requestId, estimate.Id);

        // Before a deposit is asked for, a change stays this request (552.2615(b)(2)): an updated estimate.
        Assert.Equal("release.fees.changed-request", await CodeOf(async () => await Send(new LogChangedReleaseRequestCommand(
            requestId, estimate.Id, "Only the first report.", ReleaseRequests.Email, await VersionAsync(requestId)))));

        await Send(new AskReleaseDepositCommand(requestId, estimate.Id, Guid.Parse(sent.Version), 60_00, Today()));
        var changed = await Send(new LogChangedReleaseRequestCommand(requestId, estimate.Id, "Only the first report.", ReleaseRequests.Email, await VersionAsync(requestId)));

        // 552.263(e-1): a separate request, received on the day the written change arrived.
        var second = await RequestAsync(changed.Id);
        Assert.Equal(RequesterName, second.RequesterName);
        Assert.Equal(Today(), second.ReceivedOn);
        var first = await RequestAsync(requestId);
        Assert.Contains(second.Entries, e => e.Note is { } note && note.Contains(first.Number) && note.Contains("552.263(e-1)"));
        Assert.Contains(first.Entries, e => e.Kind == ReleaseRequests.ChangedIntoNewRequest && e.Note!.Contains(second.Number));
        // The application closes nothing: the first request is still open for the clerk to close as withdrawn.
        Assert.NotEqual(ReleaseRequests.Closed, first.Status);
    }

    [Fact]
    public async Task Requests_of_one_requester_on_one_day_may_be_counted_together_never_those_of_another_person()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var sameDay = await LogAsync(name: "quentin requesterly");
        var another = await LogAsync(name: "Petra Otherly");
        var laterDay = await LogAsync(received: Received.AddDays(1));

        var fees = (await RequestAsync(requestId)).Fees!;
        Assert.Equal([sameDay], fees.Combinable.Select(c => c.Id));

        var combined = await Send(new StartReleaseFeeStatementCommand(requestId, ReleaseFeeStatements.Estimate, [Pages(30)], CombinedRequestIds: [sameDay]));
        Assert.Equal([sameDay], combined.CombinedRequestIds);
        foreach (var other in new[] { another, laterDay })
            Assert.Equal("release.fees.combined", await CodeOf(() =>
                Send(new StartReleaseFeeStatementCommand(requestId, ReleaseFeeStatements.Estimate, [Pages(30)], CombinedRequestIds: [other]))));
    }

    [Fact]
    public async Task Outside_Texas_there_are_lines_and_payments_and_none_of_the_Texas_rules()
    {
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.AgencyState, "OK"));
        // No ceiling where no law is on file: $1.00 a page.
        await Send(new SetAgencyConfigurationCommand(ConfigurationKeys.ReleaseFeeRates,
            ReleaseFeeRules.Texas.StateRates.ToString().Replace("StandardPage=10", "StandardPage=100")));
        var requestId = await LogAsync();

        // 40 pages and an hour of labor: both charged, with no 50-page rule. $40.00 + $15.00 + $3.00 overhead.
        var estimate = await EstimateAsync(requestId, Pages(40), Labor(4));
        Assert.Equal(58_00, estimate.TotalCents);
        Assert.All(estimate.Lines, l => Assert.Null(l.Rule));
        Assert.False(estimate.NeedsLetter);
        Assert.False(estimate.Allowed.StartLetter);
        Assert.Equal("release.letter.kind", await CodeOf(() =>
            Send(new StartReleaseFeeLetterCommand(requestId, estimate.Id, Guid.Parse(estimate.Version)))));

        await Send(new TellReleaseFeeCommand(requestId, estimate.Id, Guid.Parse(estimate.Version), Today(), ReleaseLetters.Email));
        var told = await StatementAsync(requestId, estimate.Id);
        Assert.Null(told.AnswerDueOn);
        Assert.False(told.Allowed.AskDeposit);
        Assert.Null(told.Allowed.DepositRefused);

        // A final charge of any size, with no limit and no day to pay by.
        var charge = await FinalChargeAsync(requestId, Pages(500));
        await Send(new TellReleaseFeeCommand(requestId, charge.Id, Guid.Parse(charge.Version), Today(), ReleaseLetters.Email));
        var fees = (await RequestAsync(requestId)).Fees!;
        Assert.False(fees.HasRules);
        Assert.Null(fees.FinalChargeMaxCents);
        Assert.Null(fees.Statements.Single(s => s.Id == charge.Id).PayByOn);
        Assert.Empty(fees.Notices);
        Assert.Empty(fees.Reminders);
        Assert.DoesNotContain(fees.Statements.SelectMany(s => s.Lines), l => (l.Rule ?? "").Contains("Gov't Code"));
    }

    [Fact]
    public async Task What_the_clerk_typed_and_who_paid_reach_the_audit_trail_only_among_its_values()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        await Send(new StartReleaseFeeStatementCommand(requestId, ReleaseFeeStatements.Estimate,
            [Pages(20), new ReleaseFeeLineEntry(ReleaseFees.Postage, 0, 3_15, Note: "Mailed to Zebedee Quillfeather")],
            LessCostlyWay: "Zebedee Quillfeather may read them at the front desk"));
        await PayAsync(requestId, ReleasePayments.Payment, null, 5_15, ReleasePayments.Cash, "R-77",
            "Zebedee Quillfeather", "Paid by Zebedee Quillfeather's sister");

        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.IgnoreQueryFilters().ToListAsync();
        Assert.Contains(audit, a => a.RequestName == nameof(StartReleaseFeeStatementCommand));
        // The amount is in the sealed trail (packet, "Permissions, audit"); the receipt number only in the request's own history.
        Assert.Contains(audit, a => a.Message.Contains($"R-{Today().Year}-000001: payment recorded: $5.15, cash.", StringComparison.Ordinal));
        Assert.DoesNotContain(audit, a => a.Message.Contains("R-77", StringComparison.Ordinal));
        Assert.Contains((await RequestAsync(requestId)).Entries, e => e.Kind == ReleaseRequests.PaymentRecorded && e.Note!.Contains("$5.15") && e.Note.Contains("R-77"));
        string[] typed = ["Quillfeather", "front desk", "sister"];
        // Among the old and new values, which take opening the request, and nowhere else.
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(audit.Select(a => new { a.Message, Payload = AuditLogValues.WithoutValues(a.Payload) })), typed);
        Assert.Contains(audit, a => a.RecordType == AuditSubjects.ReleaseRequest && a.Payload.Contains("\"Zebedee Quillfeather\"", StringComparison.Ordinal));
        IdentifierLeakAssert.NotInJson(System.Text.Json.JsonSerializer.Serialize(
            await db.OutboxMessages.IgnoreQueryFilters().Select(o => o.Content).ToListAsync()), typed);
    }

    [Fact]
    public async Task A_final_charge_takes_the_place_of_the_one_before_so_the_limit_holds_for_all_that_is_asked()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();

        // No statement was sent, so no more than $40.00 may be collected (1 TAC 70.7(a)): two charges of $39.00 are one of $39.00.
        var first = await TellAsync(requestId, await FinalChargeAsync(requestId, Pages(390)));
        var second = await FinalChargeAsync(requestId, Pages(390));
        Assert.Equal(39_00, (await RequestAsync(requestId)).Fees!.ChargedCents); // a draft changes nothing yet
        second = await TellAsync(requestId, second);

        var fees = (await RequestAsync(requestId)).Fees!;
        Assert.Equal((39_00, 39_00), (fees.ChargedCents, fees.BalanceCents));
        Assert.Equal((true, false), (fees.Statements.Single(s => s.Id == first.Id).Replaced, fees.Statements.Single(s => s.Id == second.Id).Replaced));
        Assert.Equal(first.Number, second.ReplacesNumber);
        Assert.Contains((await RequestAsync(requestId)).Entries, e => e.Kind == ReleaseRequests.ChargeTold && e.Note!.Contains($"It takes the place of {first.Number}, $39.00."));

        // Only the one that stands is waived.
        Assert.False(fees.Statements.Single(s => s.Id == first.Id).Allowed.Waive);
        Assert.Equal("release.fees.waive", await CodeOf(async () => await Send(new WaiveReleaseFeeCommand(
            requestId, first.Id, Guid.Parse((await StatementAsync(requestId, first.Id)).Version), ReleaseFeeStatements.PublicInterest, 0, "For a school."))));
    }

    [Fact]
    public async Task What_is_received_before_the_final_charge_is_held_and_a_deposit_for_earlier_requests_pays_nothing_of_this_one()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var estimate = await EstimateAsync(requestId, Pages(1200));
        await SendByLetterAsync(requestId, estimate);
        await Send(new AskReleaseDepositCommand(requestId, estimate.Id, Guid.Parse((await StatementAsync(requestId, estimate.Id)).Version), 60_00, Today()));
        await PayAsync(requestId, ReleasePayments.Deposit, estimate.Id, 60_00, ReleasePayments.Check);
        var held = (await RequestAsync(requestId)).Fees!;
        Assert.Equal((false, 0, 60_00), (held.ChargeTold, held.ChargedCents, held.ReceivedCents));

        var earlier = await Send(new AskReleaseEarlierUnpaidDepositCommand(requestId, 150_00, "R-2026-000002", StatementsAccepted: true, Today(), await VersionAsync(requestId)));
        await PayAsync(requestId, ReleasePayments.Deposit, earlier, 150_00, ReleasePayments.Cash);
        await TellAsync(requestId, await FinalChargeAsync(requestId, Pages(1200)));

        // $120.00 charged, $60.00 received for it: $60.00 due. The $150.00 settles the earlier requests.
        var fees = (await RequestAsync(requestId)).Fees!;
        Assert.Equal((true, 120_00, 60_00, 150_00, 60_00), (fees.ChargeTold, fees.ChargedCents, fees.ReceivedCents, fees.ReceivedForEarlierCents, fees.BalanceCents));
        Assert.Equal("release.payment.refund", await CodeOf(() => PayAsync(requestId, ReleasePayments.Refund, null, 60_01, ReleasePayments.Check)));
    }

    [Fact]
    public async Task The_same_payment_sent_twice_is_written_down_once_and_money_given_back_is_reversed_before_the_payment()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var payment = new RecordReleasePaymentCommand(requestId, ReleasePayments.Payment, null, 50_00, Today(), ReleasePayments.Cash, await VersionAsync(requestId));
        var paid = await Send(payment);
        await Assert.ThrowsAsync<RecordVersionConflictException>(() => Send(payment));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(payment with { ExpectedVersion = null }));
        Assert.Equal(50_00, (await RequestAsync(requestId)).Fees!.ReceivedCents);

        var refund = await PayAsync(requestId, ReleasePayments.Refund, null, 50_00, ReleasePayments.Cash);
        Assert.Equal("release.payment.refunded", await CodeOf(() => Send(new ReverseReleasePaymentCommand(requestId, paid, "Entered twice."))));
        Assert.Equal(0, (await RequestAsync(requestId)).Fees!.ReceivedCents);
        await Send(new ReverseReleasePaymentCommand(requestId, refund, "Not given back."));
        await Send(new ReverseReleasePaymentCommand(requestId, paid, "Entered twice."));
        Assert.Equal(0, (await RequestAsync(requestId)).Fees!.ReceivedCents);
    }

    [Fact]
    public async Task What_the_page_offers_on_a_statement_is_what_the_server_takes()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();

        // $40.00 or less needs no statement letter, and its letter would say that the request is withdrawn without an answer.
        var small = await EstimateAsync(requestId, Pages(400));
        Assert.Equal((true, false), (small.Allowed.Tell, small.Allowed.StartLetter));
        Assert.Equal("release.fees.letter", await CodeOf(() => Send(new StartReleaseFeeLetterCommand(requestId, small.Id, Guid.Parse(small.Version)))));

        // An estimate a later one took the place of takes no deposit any more.
        var large = await EstimateAsync(requestId, Pages(2000));
        await SendByLetterAsync(requestId, large);
        Assert.Equal(200_00, (await StatementAsync(requestId, large.Id)).DepositMostCents);
        var lower = await TellAsync(requestId, await EstimateAsync(requestId, Pages(300)));
        var before = await StatementAsync(requestId, large.Id);
        Assert.Equal((true, false), (before.Replaced, before.Allowed.AskDeposit));
        Assert.Equal("release.deposit.not-allowed", await CodeOf(() => Send(new AskReleaseDepositCommand(requestId, large.Id, Guid.Parse(before.Version), 60_00, Today()))));
        Assert.Equal(large.Number, lower.ReplacesNumber);

        // A cost the law does not charge comes back as it was typed, and is charged once the pages are in two buildings.
        var supplies = await EstimateAsync(requestId, Pages(10), new ReleaseFeeLineEntry(ReleaseFees.Supplies, 0, 2_50, Note: "A box"));
        var line = supplies.Lines.Single(l => l.Kind == ReleaseFees.Supplies);
        Assert.Equal((0, 2_50), (line.AmountCents, line.CostCents));

        // A waived draft keeps its lines: other lines would undo the waiver.
        var charge = await FinalChargeAsync(requestId, Pages(300));
        await Send(new WaiveReleaseFeeCommand(requestId, charge.Id, Guid.Parse(charge.Version), ReleaseFeeStatements.PublicInterest, 0, "For a school."));
        charge = await StatementAsync(requestId, charge.Id);
        Assert.Equal((false, true), (charge.Allowed.Edit, charge.Allowed.Discard));
        Assert.Equal("release.fees.waived", await CodeOf(() => Send(new SaveReleaseFeeStatementCommand(requestId, charge.Id, Guid.Parse(charge.Version), [Pages(310)]))));

        // Odd input is refused in words, not with a fault.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => EstimateAsync(requestId, null!, Pages(1)));
        Assert.Equal("release.date.future", await CodeOf(() => Send(new TellReleaseFeeCommand(
            requestId, supplies.Id, Guid.Parse(supplies.Version), DateOnly.MaxValue, ReleaseLetters.Email))));
    }

    [Fact]
    public async Task A_statement_letter_thrown_away_leaves_no_file_with_the_words_its_estimate_can_lose()
    {
        await ConfirmRatesAsync();
        var requestId = await LogAsync();
        var estimate = await Send(new StartReleaseFeeStatementCommand(
            requestId, ReleaseFeeStatements.Estimate, [Pages(600)], LessCostlyWay: "Zebedee Quillfeather may read them at the front desk"));
        var letterId = await Send(new StartReleaseFeeLetterCommand(requestId, estimate.Id, Guid.Parse(estimate.Version)));
        var read = (await Send(new GetReleaseLetterQuery(requestId, letterId)))!;
        var final = await Send(new FinalizeReleaseLetterCommand(requestId, letterId, Guid.Parse(read.Version), TextChecked: true, read.TextFingerprint));
        await using (var db = CreateDb())
            Assert.Single(await db.ReleaseLetterFiles.Where(f => f.LetterId == letterId).ToListAsync());

        await Send(new DiscardReleaseLetterCommand(requestId, letterId, Guid.Parse(final.Version), "A name was in it."));

        await using (var db = CreateDb())
            Assert.Empty(await db.ReleaseLetterFiles.Where(f => f.LetterId == letterId).ToListAsync());
        Assert.True((await StatementAsync(requestId, estimate.Id)).Allowed.Edit);
    }
}
