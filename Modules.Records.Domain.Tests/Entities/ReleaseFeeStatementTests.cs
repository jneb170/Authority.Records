using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// A request's cost statements, deposits and payments (Documents/specs/3.4-letters-and-fees.md, "Fees"). The days follow
/// Gov't Code 552.2615(b), 552.263(e), (f) and 552.221(e) and 1 Tex. Admin. Code 70.7, read on 2026-12-28.
/// </summary>
public sealed class ReleaseFeeStatementTests
{
    private static readonly StateProfile Texas = StateProfile.Texas;
    private static readonly StateProfile Oklahoma = new("OK");
    private static readonly ReleaseFeeRules Rules = Texas.ReleaseFeeRules!;
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 7, 20, 20, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Today = new(2026, 7, 20);
    private static readonly DateOnly Received = new(2026, 5, 20); // a Wednesday
    private static readonly DateOnly Sent = new(2026, 6, 1); // a Monday

    /// <summary>Ten business days after Monday 1 June 2026, with no holiday between: 2, 3, 4, 5, 8, 9, 10, 11, 12 and Monday 15 June.</summary>
    private static readonly DateOnly AnswerDue = new(2026, 6, 15);

    private static ReleaseDeadlinePolicy PolicyOf(StateProfile state) => new(state, new PublicRecordsCalendar(state), 10, ReleaseRequests.BusinessDays);
    private static readonly ReleaseDeadlinePolicy Policy = PolicyOf(Texas);

    private static ReleaseRequest Request(StateProfile? state = null) =>
        ReleaseRequest.Log(Guid.NewGuid(), Guid.NewGuid(), 2026, 12, new ReleaseRequester("A. Requester", null, "a@example.org", ReleaseRequests.PublicRequester),
            new ReleaseReceipt(Now.AddDays(-61), Received, ReleaseRequests.Email, null), "Offense report 26-000123", [], null,
            PolicyOf(state ?? Texas), Today, Clerk, Now);

    private static ReleaseFeeEdit Pages(long pages, params ReleaseFeeLineInput[] more) =>
        new([new(ReleaseFees.StandardPage, pages), .. more], false, null, []);

    private static ReleaseFeeStatement Draft(ReleaseRequest request, ReleaseFeeEdit edit, string kind = ReleaseFeeStatements.Estimate,
        int sequence = 1, (long, string)? limit = null)
    {
        var statement = ReleaseFeeStatement.Start(request, sequence, kind, Clerk, Now);
        statement.SetLines(request, edit, Rules.StateRates, Texas, limit, [], Now);
        return statement;
    }

    /// <summary>An estimate that went out in a letter on <see cref="Sent"/>, after those <paramref name="before"/> it.</summary>
    private static ReleaseFeeStatement SentInLetter(ReleaseRequest request, long pages, int sequence = 1, params ReleaseFeeStatement[] before)
    {
        var statement = Draft(request, Pages(pages), sequence: sequence);
        statement.AttachLetter(Guid.NewGuid(), Rules, [.. before, statement]);
        statement.MarkSent(request, Policy, Sent, ReleaseLetters.Email, $"R-2026-000012-L{sequence}", null, [.. before, statement], Today, Clerk, Now);
        return statement;
    }

    private static string Code(Action act) => Assert.Throws<DomainException>(act).Code;

    [Fact]
    public void An_estimate_over_forty_dollars_goes_out_only_as_a_letter_and_then_has_a_last_day_for_the_answer()
    {
        var request = Request();
        var statement = Draft(request, Pages(401)); // $40.10
        Assert.Equal("release.fees.letter",
            Code(() => statement.MarkSent(request, Policy, Sent, ReleaseLetters.Email, null, null, [statement], Today, Clerk, Now)));

        statement.AttachLetter(Guid.NewGuid(), Rules, [statement]);
        Assert.Equal("release.fees.in-letter", Code(() => statement.SetLines(request, Pages(500), Rules.StateRates, Texas, null, [], Now)));
        statement.MarkSent(request, Policy, Sent, ReleaseLetters.Email, "R-2026-000012-L1", null, [statement], Today, Clerk, Now);

        Assert.True(statement.IsItemizedStatement);
        Assert.Equal(AnswerDue, statement.AnswerDueOn);
        var entry = request.Entries.Single(e => e.Kind == ReleaseRequests.FeeStatementSent);
        Assert.Contains("$40.10", entry.Note);
        Assert.Contains("552.2615(b)", entry.Note);
        Assert.Equal("release.fees.not-draft", Code(() => statement.SetLines(request, Pages(500), Rules.StateRates, Texas, null, [], Now)));
    }

    [Fact]
    public void A_charge_of_forty_dollars_is_a_plain_notice_with_no_last_day_and_no_deposit()
    {
        var request = Request();
        var statement = Draft(request, Pages(400)); // $40.00
        statement.MarkSent(request, Policy, Sent, ReleaseLetters.InPerson, null, null, [statement], Today, Clerk, Now);

        Assert.False(statement.IsItemizedStatement);
        Assert.Null(statement.AnswerDueOn);
        Assert.Null(statement.UnansweredSince(Today, false));
        Assert.Equal("release.fees.no-statement",
            Code(() => statement.RecordAnswer(request, ReleaseFeeStatements.Accepted, Sent, Policy, Today, Clerk, Now)));
        Assert.Equal("release.deposit.not-allowed", Code(() => statement.AskForDeposit(request, 1000, Sent, true, Policy, [statement], Today, Clerk, Now)));
    }

    [Fact]
    public void With_no_written_answer_the_request_counts_as_withdrawn_from_the_day_after_the_tenth_business_day()
    {
        var request = Request();
        var statement = SentInLetter(request, 500);

        Assert.Null(statement.UnansweredSince(AnswerDue, false)); // the 10th business day is still in time
        Assert.Equal(AnswerDue.AddDays(1), statement.UnansweredSince(AnswerDue.AddDays(1), false));
        Assert.Null(statement.UnansweredSince(Today, replacedByASentStatement: true));
        Assert.False(request.IsClosed); // nothing closes the request

        statement.RecordAnswer(request, ReleaseFeeStatements.Accepted, new DateOnly(2026, 6, 10), Policy, Today, Clerk, Now);
        Assert.Null(statement.UnansweredSince(Today, false));
        // 70.7(h): ten business days after the written answer arrived.
        Assert.Equal(Policy.Calendar.AddBusinessDays(new DateOnly(2026, 6, 10), 10), statement.ProduceByOn);
        Assert.Equal("release.fees.answered",
            Code(() => statement.RecordAnswer(request, ReleaseFeeStatements.Modified, new DateOnly(2026, 6, 11), Policy, Today, Clerk, Now)));
    }

    [Fact]
    public void An_answer_is_one_of_the_three_the_law_names_and_not_before_the_statement()
    {
        var request = Request();
        var statement = SentInLetter(request, 500);
        Assert.Equal("release.fees.answer", Code(() => statement.RecordAnswer(request, "Declined", Sent, Policy, Today, Clerk, Now)));
        Assert.Equal("release.fees.answer-before",
            Code(() => statement.RecordAnswer(request, ReleaseFeeStatements.Complained, Sent.AddDays(-1), Policy, Today, Clerk, Now)));
        // An answer after the last day is still written down: the clerk decides what follows.
        statement.RecordAnswer(request, ReleaseFeeStatements.Complained, AnswerDue.AddDays(3), Policy, Today, Clerk, Now);
        Assert.Equal(ReleaseFeeStatements.Complained, statement.Answer);
    }

    [Theory]
    [InlineData(1000, true, false)] // $100.00 for a body with more than 15 full-time employees
    [InlineData(1001, true, true)]
    [InlineData(500, false, false)] // $50.00 for a smaller body
    [InlineData(501, false, true)]
    public void A_deposit_is_asked_for_only_over_the_laws_amount(long pages, bool largeStaff, bool allowed)
    {
        var request = Request();
        var statement = SentInLetter(request, pages);
        void Ask() => statement.AskForDeposit(request, 2500, Sent, largeStaff, Policy, [statement], Today, Clerk, Now);
        if (allowed)
        {
            Ask();
            Assert.Equal(2500, statement.DepositCents);
        }
        else
        {
            Assert.Equal("release.deposit.not-allowed", Code(Ask));
        }
    }

    [Fact]
    public void A_deposit_unpaid_counts_as_withdrawn_from_the_tenth_business_day_itself()
    {
        var request = Request();
        var statement = SentInLetter(request, 2000); // $200.00
        Assert.Equal("release.deposit.before-statement", Code(() => statement.AskForDeposit(request, 5000, Sent.AddDays(-1), true, Policy, [statement], Today, Clerk, Now)));
        Assert.Equal("release.deposit.amount", Code(() => statement.AskForDeposit(request, 20001, Sent, true, Policy, [statement], Today, Clerk, Now)));
        statement.AskForDeposit(request, 10000, Sent, true, Policy, [statement], Today, Clerk, Now);

        // 552.263(f): "before the 10th business day after the date the deposit or bond is required".
        Assert.Equal(AnswerDue, statement.DepositDueBefore);
        Assert.Null(statement.DepositUnpaidSince(new DateOnly(2026, 6, 12), false)); // the 9th business day
        Assert.Equal(AnswerDue, statement.DepositUnpaidSince(AnswerDue, false));
        Assert.Equal("release.deposit.asked", Code(() => statement.AskForDeposit(request, 100, Sent, true, Policy, [statement], Today, Clerk, Now)));
        Assert.Contains("552.263(f)", request.Entries.Single(e => e.Kind == ReleaseRequests.DepositRequested).Note);
    }

    [Fact]
    public void The_day_the_deposit_arrives_restarts_the_statutory_date_and_not_the_production_date()
    {
        var request = Request();
        var (statutory, production, target) = (request.StatutoryDueOn, request.ProductionDueOn, request.TargetDueOn);
        var statement = SentInLetter(request, 2000);
        statement.AskForDeposit(request, 10000, Sent, true, Policy, [statement], Today, Clerk, Now);
        var arrived = new DateOnly(2026, 6, 8);
        Assert.Equal("release.deposit.before-asked", Code(() => statement.RecordDepositReceived(request, 100_00, Sent.AddDays(-1), Policy, Today, Clerk, Now)));

        Assert.Equal("release.deposit.amount", Code(() => statement.RecordDepositReceived(request, 99_99, arrived, Policy, Today, Clerk, Now)));

        statement.RecordDepositReceived(request, 100_00, arrived, Policy, Today, Clerk, Now);

        Assert.Equal(arrived, request.ClockStartsOn);
        Assert.Equal(Policy.StatutoryDueOn(arrived), request.StatutoryDueOn);
        Assert.Equal(statutory, request.OriginalStatutoryDueOn); // the first one is kept
        Assert.Equal(production, request.ProductionDueOn); // 552.263(e) names subchapters F and G, not E
        Assert.Equal(Policy.TargetDueOn(arrived), request.TargetDueOn);
        Assert.NotEqual(target, request.TargetDueOn);
        Assert.Null(statement.DepositUnpaidSince(Today, false));
        Assert.Contains("552.263(e)", request.Entries.Single(e => e.Kind == ReleaseRequests.DepositReceived).Note);

        // Entered by mistake: the dates count again as before.
        statement.ReverseDepositReceived(request, 100_00, "Entered on the wrong request.", Policy, Clerk, Now);
        Assert.Equal(Received, request.ClockStartsOn);
        Assert.Equal(statutory, request.StatutoryDueOn);
        Assert.Null(statement.DepositReceivedOn);
    }

    [Fact]
    public void After_a_ruling_was_requested_a_deposits_arrival_is_only_written_down()
    {
        var request = Request();
        var statement = SentInLetter(request, 2000);
        statement.AskForDeposit(request, 10000, Sent, true, Policy, [statement], Today, Clerk, Now);
        request.RecordRulingRequested(new DateOnly(2026, 6, 2), null, Policy, Today, Clerk, Now);
        var (statutory, submission) = (request.StatutoryDueOn, request.RulingSubmissionDueOn);

        statement.RecordDepositReceived(request, 100_00, new DateOnly(2026, 6, 8), Policy, Today, Clerk, Now);

        Assert.Equal(Received, request.ClockStartsOn);
        Assert.Equal(statutory, request.StatutoryDueOn);
        Assert.Equal(submission, request.RulingSubmissionDueOn);
        Assert.Equal(new DateOnly(2026, 6, 8), statement.DepositReceivedOn);
    }

    [Fact]
    public void A_deposit_that_never_came_leaves_no_later_dates_behind_after_a_ruling_was_requested()
    {
        var request = Request();
        var (statutory, submission) = (request.StatutoryDueOn, Policy.RulingSubmissionDueOn(Received));
        var statement = SentInLetter(request, 2000);
        statement.AskForDeposit(request, 100_00, Sent, true, Policy, [statement], Today, Clerk, Now);
        statement.RecordDepositReceived(request, 100_00, new DateOnly(2026, 6, 8), Policy, Today, Clerk, Now);
        request.RecordRulingRequested(new DateOnly(2026, 6, 9), null, Policy, Today, Clerk, Now);
        Assert.False(request.RulingRequestedLate);

        statement.ReverseDepositReceived(request, 100_00, "Another request's money.", Policy, Clerk, Now);

        Assert.Equal(statutory, request.StatutoryDueOn);
        Assert.Equal(submission, request.RulingSubmissionDueOn);
        Assert.True(request.RulingRequestedLate); // asked for on 9 June, after 4 June
    }

    [Fact]
    public void A_received_date_corrected_after_the_deposit_is_the_day_the_dates_go_back_to()
    {
        var request = Request();
        var statement = SentInLetter(request, 2000);
        statement.AskForDeposit(request, 100_00, Sent, true, Policy, [statement], Today, Clerk, Now);
        statement.RecordDepositReceived(request, 100_00, new DateOnly(2026, 6, 8), Policy, Today, Clerk, Now);
        void Correct(DateOnly receivedOn) => request.Correct(
            new ReleaseRequester("A. Requester", null, "a@example.org", ReleaseRequests.PublicRequester),
            new ReleaseReceipt(Now.AddDays(-68), receivedOn, ReleaseRequests.Email, null), "Offense report 26-000123", [], null, Policy, Today, Clerk, Now);
        var refused = Assert.Throws<DomainException>(() => Correct(new DateOnly(2026, 6, 9)));
        Assert.Contains("a clarification answer or a deposit", refused.Message);
        var corrected = new DateOnly(2026, 5, 13);
        Correct(corrected);
        Assert.Equal(new DateOnly(2026, 6, 8), request.ClockStartsOn);

        statement.ReverseDepositReceived(request, 100_00, "Another request's money.", Policy, Clerk, Now);
        Assert.Equal(corrected, request.ClockStartsOn);
        Assert.Equal(Policy.StatutoryDueOn(corrected), request.StatutoryDueOn);
    }

    [Fact]
    public void Deadlines_restarted_on_a_clarification_answer_are_what_a_reversed_deposit_goes_back_to()
    {
        var request = Request();
        request.RecordClarificationSent(new DateOnly(2026, 5, 22), ReleaseRequests.Email, true, null, Policy, Today, Clerk, Now);
        var answered = new DateOnly(2026, 5, 28);
        request.RecordClarificationAnswered(answered, restartClock: true, "Narrowed to one report.", Policy, Today, Clerk, Now);
        var statement = SentInLetter(request, 2000);
        statement.AskForDeposit(request, 100_00, Sent, true, Policy, [statement], Today, Clerk, Now);
        statement.RecordDepositReceived(request, 100_00, new DateOnly(2026, 6, 8), Policy, Today, Clerk, Now);
        statement.ReverseDepositReceived(request, 100_00, "Another request's money.", Policy, Clerk, Now);
        Assert.Equal(answered, request.ClockStartsOn);
    }

    [Fact]
    public void A_deposit_entered_again_after_a_typing_mistake_counts_again_though_a_ruling_was_requested_since()
    {
        var request = Request();
        var statement = SentInLetter(request, 2000);
        statement.AskForDeposit(request, 100_00, Sent, true, Policy, [statement], Today, Clerk, Now);
        var arrived = new DateOnly(2026, 6, 8);
        statement.RecordDepositReceived(request, 100_00, arrived, Policy, Today, Clerk, Now);
        request.RecordRulingRequested(new DateOnly(2026, 6, 9), null, Policy, Today, Clerk, Now);
        var (statutory, submission) = (request.StatutoryDueOn, request.RulingSubmissionDueOn);

        // Reversing it and writing it down again is how a wrong receipt number or method is put right.
        statement.ReverseDepositReceived(request, 100_00, "Wrong receipt number.", Policy, Clerk, Now);
        Assert.Equal(Received, request.ClockStartsOn);
        statement.RecordDepositReceived(request, 100_00, arrived, Policy, Today, Clerk, Now);

        Assert.Equal(arrived, request.ClockStartsOn);
        Assert.Equal(statutory, request.StatutoryDueOn);
        Assert.Equal(submission, request.RulingSubmissionDueOn);
        Assert.False(request.RulingRequestedLate);
    }

    [Theory]
    [InlineData(-1, true)] // the deposit arrived the day before the ruling was requested
    [InlineData(0, true)] // the same day
    [InlineData(1, false)] // the day after: only written down
    public void Whether_a_deposit_or_a_ruling_is_written_down_first_changes_no_date(int arrivedDaysAfter, bool moves)
    {
        var asked = new DateOnly(2026, 6, 9);
        var arrived = asked.AddDays(arrivedDaysAfter);
        ReleaseRequest Of(bool depositFirst)
        {
            var request = Request();
            var statement = SentInLetter(request, 2000);
            statement.AskForDeposit(request, 100_00, Sent, true, Policy, [statement], Today, Clerk, Now);
            void Deposit() => statement.RecordDepositReceived(request, 100_00, arrived, Policy, Today, Clerk, Now);
            if (depositFirst) Deposit();
            request.RecordRulingRequested(asked, "Exception 552.108.", Policy, Today, Clerk, Now);
            if (!depositFirst) Deposit();
            return request;
        }

        foreach (var request in new[] { Of(depositFirst: true), Of(depositFirst: false) })
        {
            var from = moves ? arrived : Received;
            Assert.Equal(from, request.ClockStartsOn);
            Assert.Equal(Policy.StatutoryDueOn(from), request.StatutoryDueOn);
            Assert.Equal(Policy.RulingSubmissionDueOn(from), request.RulingSubmissionDueOn);
            Assert.Equal(!moves, request.RulingRequestedLate);
        }
        var note = Of(depositFirst: true).Entries.Single(e => e.Kind == ReleaseRequests.RulingRequestedEntry).Note;
        Assert.Equal(moves ? "Exception 552.108." : "The deposit that arrived after this date moves no deadline. Exception 552.108.", note);
    }

    [Theory]
    [InlineData(8, 8, 8)] // answered on the deposit's own day
    [InlineData(5, 8, 5)] // answered before the deposit arrived, and written down after it
    [InlineData(10, 10, 10)] // answered after it
    public void A_clarification_answer_the_deadlines_were_restarted_on_outlives_the_deposit(int answeredDay, int withDeposit, int without)
    {
        static DateOnly June(int day) => new(2026, 6, day);
        var request = Request();
        request.RecordClarificationSent(new DateOnly(2026, 5, 22), ReleaseRequests.Email, true, null, Policy, Today, Clerk, Now);
        var statement = SentInLetter(request, 2000);
        statement.AskForDeposit(request, 100_00, Sent, true, Policy, [statement], Today, Clerk, Now);
        statement.RecordDepositReceived(request, 100_00, June(8), Policy, Today, Clerk, Now);
        request.RecordClarificationAnswered(June(answeredDay), restartClock: true, "Narrowed to one report.", Policy, Today, Clerk, Now);

        // The deposit that stands keeps its day: the request counts as received then (552.263(e)).
        Assert.Equal(June(withDeposit), request.ClockStartsOn);
        Assert.Equal(Policy.StatutoryDueOn(June(withDeposit)), request.StatutoryDueOn);
        var note = request.Entries.Single(e => e.Kind == ReleaseRequests.ClarificationAnswered).Note!;
        Assert.Equal(answeredDay < 8, note.Contains("They count from 06/08/2026 all the same", StringComparison.Ordinal));
        Assert.EndsWith("Narrowed to one report.", note);

        statement.ReverseDepositReceived(request, 100_00, "Another request's money.", Policy, Clerk, Now);
        Assert.Equal(June(without), request.ClockStartsOn);
        Assert.Equal(Policy.StatutoryDueOn(June(without)), request.StatutoryDueOn);
    }

    [Fact]
    public void A_received_date_corrected_past_the_restart_is_what_the_dates_go_back_to()
    {
        var request = Request();
        request.RecordClarificationSent(new DateOnly(2026, 5, 21), ReleaseRequests.Email, true, null, Policy, Today, Clerk, Now);
        request.RecordClarificationAnswered(new DateOnly(2026, 5, 22), restartClock: true, "Narrowed.", Policy, Today, Clerk, Now);
        var statement = SentInLetter(request, 2000);
        statement.AskForDeposit(request, 100_00, Sent, true, Policy, [statement], Today, Clerk, Now);
        statement.RecordDepositReceived(request, 100_00, new DateOnly(2026, 6, 8), Policy, Today, Clerk, Now);
        var corrected = new DateOnly(2026, 5, 27);
        request.Correct(new ReleaseRequester("A. Requester", null, "a@example.org", ReleaseRequests.PublicRequester),
            new ReleaseReceipt(Now.AddDays(-54), corrected, ReleaseRequests.Email, null), "Offense report 26-000123", [], null, Policy, Today, Clerk, Now);

        statement.ReverseDepositReceived(request, 100_00, "Another request's money.", Policy, Clerk, Now);
        Assert.Equal(corrected, request.ClockStartsOn); // never before the request was received
    }

    [Fact]
    public void A_long_note_on_a_restart_is_refused_and_not_cut_by_the_database()
    {
        var request = Request();
        request.RecordClarificationSent(new DateOnly(2026, 5, 22), ReleaseRequests.Email, true, null, Policy, Today, Clerk, Now);
        Assert.Equal("release.too-long", Code(() => request.RecordClarificationAnswered(new DateOnly(2026, 5, 28), restartClock: true,
            new string('n', ReleaseRequests.EntryNoteMaxLength), Policy, Today, Clerk, Now)));
    }

    [Fact]
    public void A_deposit_for_earlier_unpaid_amounts_needs_accepted_statements_and_over_a_hundred_dollars()
    {
        var request = Request();
        ReleaseFeeStatement Ask(long cents, bool accepted, StateProfile? state = null) => ReleaseFeeStatement.AskForEarlierUnpaid(
            request, 1, cents, "R-2026-000004 and R-2026-000007, unpaid.", accepted, state ?? Texas, Sent, Today, Clerk, Now);

        Assert.Equal("release.deposit.not-allowed", Code(() => Ask(50000, false))); // 70.7(f)(1)
        Assert.Equal("release.deposit.not-allowed", Code(() => Ask(10000, true))); // 552.263(c): "exceed $100"
        Assert.Equal("release.deposit.not-allowed", Code(() => Ask(50000, true, Oklahoma)));
        var statement = Ask(10001, true);

        Assert.Equal(10001, statement.DepositCents);
        Assert.Null(statement.DepositDueBefore); // 552.263(f) names deposits under (a) only
        Assert.Null(statement.DepositUnpaidSince(Today, false));
        Assert.Contains("552.263(c)", request.Entries.Single(e => e.Kind == ReleaseRequests.DepositRequested).Note);
    }

    [Fact]
    public void A_final_charge_above_what_the_statements_allow_is_refused_naming_the_statement()
    {
        var request = Request();
        var first = SentInLetter(request, 1000); // $100.00
        var limit = ReleaseFees.FinalChargeLimit(ReleaseFeeStatement.LimitingStatements([first]).FirstCents, null, Rules);
        Assert.Equal(11999, limit!.Value.MaxCents);

        var refused = Assert.Throws<DomainException>(() => Draft(request, Pages(1200), ReleaseFeeStatements.FinalCharge, 2, limit: limit));
        Assert.Equal("release.fees.over-limit", refused.Code);
        Assert.Contains("$100.00", refused.Message);

        // $119.90 is under 20 percent more. Told on 1 July: to be paid by the 60th day after, 30 August (552.221(e)).
        var final = Draft(request, Pages(1199), ReleaseFeeStatements.FinalCharge, 2, limit: limit);
        final.MarkSent(request, Policy, new DateOnly(2026, 7, 1), ReleaseLetters.Email, null, limit, [final], Today, Clerk, Now);
        Assert.Equal(new DateOnly(2026, 8, 30), final.PayByOn);
        Assert.Contains("$119.90", request.Entries.Single(e => e.Kind == ReleaseRequests.ChargeTold).Note);

        // An updated statement sets the limit instead.
        var updated = SentInLetter(request, 1500, 3, first, final);
        var (firstCents, updatedCents) = ReleaseFeeStatement.LimitingStatements([first, final, updated]);
        Assert.Equal((10000L, 15000L), (firstCents, updatedCents));

        // One worked out again for $35.00 needs no letter, and is what the requester was told last: it sets the limit too.
        var lower = Draft(request, Pages(350), sequence: 4);
        lower.MarkSent(request, Policy, Sent, ReleaseLetters.Email, null, null, [first, final, updated, lower], Today, Clerk, Now);
        Assert.Equal(updated.Id, lower.ReplacesStatementId);
        Assert.Equal((10000L, 3500L), ReleaseFeeStatement.LimitingStatements([first, final, updated, lower]));
    }

    [Fact]
    public void Which_estimate_a_letter_updates_is_settled_by_what_was_sent_and_not_by_when_it_was_drafted()
    {
        // C1's letter is ready and not sent, and C2 is drafted beside it; then C1 goes out.
        var request = Request();
        var (one, two) = (Draft(request, Pages(2000)), Draft(request, Pages(1100), sequence: 2));
        ReleaseFeeStatement[] all = [one, two];
        void Send(ReleaseFeeStatement s, DateOnly? on = null) =>
            s.MarkSent(request, Policy, on ?? Sent, ReleaseLetters.Email, "R-2026-000012-L1", null, all, Today, Clerk, Now);
        one.AttachLetter(Guid.NewGuid(), Rules, all);
        var early = Guid.NewGuid();
        two.AttachLetter(early, Rules, all); // C2's letter is started before C1 went out: it names none
        Assert.Null(two.ReplacesStatementId);
        Send(one);

        Assert.Equal("release.fees.letter-old", two.WhyLetterOld(request, all)?.Code);
        Assert.Equal("release.fees.letter-old", Code(() => Send(two)));
        two.DetachLetter(early);
        two.AttachLetter(Guid.NewGuid(), Rules, all);
        Assert.Null(two.WhyLetterOld(request, all));
        Assert.Equal("release.fees.before-earlier", Code(() => Send(two, Sent.AddDays(-1))));
        Send(two);
        Assert.Equal(one.Id, two.ReplacesStatementId);
        Assert.Equal((20000L, 11000L), ReleaseFeeStatement.LimitingStatements(all)); // $110.00 is the most now, not $239.99
        Assert.Contains("Updated estimate R-2026-000012-C2", request.Entries.Last(e => e.Kind == ReleaseRequests.FeeStatementSent).Note);
    }

    [Fact]
    public void A_draft_older_than_an_estimate_that_went_out_is_not_sent()
    {
        var request = Request();
        var (one, two, three) = (Draft(request, Pages(1000)), Draft(request, Pages(300), sequence: 2), Draft(request, Pages(1600), sequence: 3));
        ReleaseFeeStatement[] all = [one, two, three];
        var letter = Guid.NewGuid();
        one.AttachLetter(letter, Rules, all);
        three.AttachLetter(Guid.NewGuid(), Rules, all);
        three.MarkSent(request, Policy, Sent, ReleaseLetters.Email, "R-2026-000012-L2", null, all, Today, Clerk, Now);

        Assert.Equal("release.fees.replaced", one.WhyLetterOld(request, all)?.Code);
        Assert.Equal("release.fees.replaced", Code(() => one.MarkSent(request, Policy, Sent, ReleaseLetters.Email, "R-2026-000012-L1", null, all, Today, Clerk, Now)));
        Assert.Equal("release.fees.replaced", Code(() => two.MarkSent(request, Policy, Sent, ReleaseLetters.Email, null, null, all, Today, Clerk, Now)));
        one.DetachLetter(letter);
        Assert.Equal("release.fees.replaced", Code(() => one.AttachLetter(Guid.NewGuid(), Rules, all)));
        one.Discard(request, Clerk, Now);
    }

    [Fact]
    public void With_no_statement_sent_a_final_charge_over_forty_dollars_is_refused()
    {
        var request = Request();
        var notice = Draft(request, Pages(350));
        notice.MarkSent(request, Policy, Sent, ReleaseLetters.Email, null, null, [notice], Today, Clerk, Now);
        var (first, updated) = ReleaseFeeStatement.LimitingStatements([notice]); // a plain notice is not the itemized statement
        var limit = ReleaseFees.FinalChargeLimit(first, updated, Rules);

        Assert.Equal("release.fees.over-limit", Code(() => Draft(request, Pages(401), ReleaseFeeStatements.FinalCharge, 2, limit: limit)));
        Assert.Equal(4000, Draft(request, Pages(400), ReleaseFeeStatements.FinalCharge, 2, limit: limit).TotalCents);
    }

    [Fact]
    public void A_charge_is_waived_or_reduced_on_one_of_the_two_grounds_with_a_reason()
    {
        var request = Request();
        var final = Draft(request, Pages(300), ReleaseFeeStatements.FinalCharge);
        Assert.Equal("release.fees.waiver-ground", Code(() => final.Waive(request, "Friend", 0, "Asked nicely.", [], Today, Clerk, Now)));
        Assert.Equal("release.fees.reason", Code(() => final.Waive(request, ReleaseFeeStatements.PublicInterest, 0, " ", [], Today, Clerk, Now)));
        Assert.Equal("release.fees.waiver-amount", Code(() => final.Waive(request, ReleaseFeeStatements.PublicInterest, 3000, "No change.", [], Today, Clerk, Now)));

        final.Waive(request, ReleaseFeeStatements.PublicInterest, 1000, "A school's safety study.", [], Today, Clerk, Now);
        Assert.Equal(1000, final.DueCents);
        Assert.Contains("reduced to $10.00 from $30.00", request.Entries.Single(e => e.Kind == ReleaseRequests.ChargeWaived).Note);
        // Down only: what was taken off is not put back.
        Assert.Equal("release.fees.waiver-amount", Code(() => final.Waive(request, ReleaseFeeStatements.PublicInterest, 20_00, "Back up.", [], Today, Clerk, Now)));
        final.Waive(request, ReleaseFeeStatements.PublicInterest, 0, "All of it.", [], Today, Clerk, Now);
        Assert.Contains("waived from $10.00", request.Entries.Last(e => e.Kind == ReleaseRequests.ChargeWaived).Note);
        Assert.Contains("it was waived", Assert.Throws<DomainException>(() =>
            final.Waive(request, ReleaseFeeStatements.PublicInterest, 0, "Again.", [], Today, Clerk, Now)).Message);
        Assert.Equal("release.fees.waive", Code(() => Draft(request, Pages(300), sequence: 2).Waive(request, ReleaseFeeStatements.PublicInterest, 0, "x", [], Today, Clerk, Now)));
    }

    [Fact]
    public void Only_requests_of_the_same_requester_and_day_are_counted_together()
    {
        var request = Request();
        var (same, another) = (Guid.NewGuid(), Guid.NewGuid());
        var statement = ReleaseFeeStatement.Start(request, 1, ReleaseFeeStatements.Estimate, Clerk, Now);
        var edit = new ReleaseFeeEdit([new(ReleaseFees.StandardPage, 60)], false, null, [same, another]);

        Assert.Equal("release.fees.combined", Code(() => statement.SetLines(request, edit, Rules.StateRates, Texas, null, [same], Now)));
        statement.SetLines(request, edit with { CombinedRequestIds = [same, request.Id] }, Rules.StateRates, Texas, null, [same], Now);
        Assert.Equal([same], statement.CombinedWith);
    }

    [Fact]
    public void A_statement_keeps_its_rates_and_refuses_rates_above_the_ceiling()
    {
        var request = Request();
        var statement = ReleaseFeeStatement.Start(request, 1, ReleaseFeeStatements.Estimate, Clerk, Now);
        var high = new ReleaseFeeRates(ReleaseFees.Rated.ToDictionary(r => r.Code, r => r.Code == ReleaseFees.Labor ? 1876L : Rules.StateRates[r.Code]));
        Assert.Equal("release.fees.rates", Code(() => statement.SetLines(request, Pages(60), high, Texas, null, [], Now)));

        statement.SetLines(request, Pages(60, new ReleaseFeeLineInput(ReleaseFees.Labor, 4)), Rules.StateRates, Texas, null, [], Now);
        Assert.Equal(Rules.StateRates.ToString(), statement.Rates);
        Assert.Equal("TX", statement.RulesOfState);
        Assert.Equal([ReleaseFees.StandardPage, ReleaseFees.Labor, ReleaseFees.Overhead], statement.Lines.OrderBy(l => l.Position).Select(l => l.Kind));
        Assert.Equal(600 + 1500 + 300, statement.TotalCents);
        Assert.Equal(new ReleaseFeeLineInput(ReleaseFees.Labor, 4, null, ReleaseFees.LocateAndCopy), statement.Lines.Single(l => l.Kind == ReleaseFees.Labor).AsInput());
    }

    [Fact]
    public void Where_no_law_is_on_file_any_amount_is_a_plain_notice_and_no_deposit_is_asked_for()
    {
        var policy = PolicyOf(Oklahoma);
        var request = Request(Oklahoma);
        var rates = new ReleaseFeeRates(new Dictionary<string, long> { [ReleaseFees.StandardPage] = 25 });
        var statement = ReleaseFeeStatement.Start(request, 1, ReleaseFeeStatements.Estimate, Clerk, Now);
        statement.SetLines(request, Pages(1000), rates, Oklahoma, null, [], Now); // $250.00

        statement.MarkSent(request, policy, Sent, ReleaseLetters.Email, null, null, [statement], Today, Clerk, Now);
        Assert.Equal("", statement.RulesOfState);
        Assert.Null(statement.AnswerDueOn);
        Assert.Equal("release.deposit.not-allowed", Code(() => statement.AskForDeposit(request, 100, Sent, true, policy, [statement], Today, Clerk, Now)));
        Assert.DoesNotContain("552", request.Entries.Single(e => e.Kind == ReleaseRequests.FeeStatementSent).Note);
    }

    [Fact]
    public void A_payment_is_written_down_without_any_card_number_and_reversed_not_deleted()
    {
        var request = Request();
        ReleasePayment Pay(string kind = ReleasePayments.Payment, string? receipt = "884213", string? payer = null, string? note = null, Guid? statement = null) =>
            ReleasePayment.Record(request, 1, kind, statement, 2500, Sent, ReleasePayments.CardAtCounter, receipt, payer, note, Today, Clerk, Now);

        Assert.Equal("release.payment.card-number", Code(() => Pay(receipt: "4111 1111 1111 1111")));
        Assert.Equal("release.payment.card-number", Code(() => Pay(note: "Visa 4111111111111111")));
        Assert.Equal("release.payment.card-number", Code(() => Pay(payer: "J. Doe 4111-1111-1111-1111")));
        Assert.Equal("release.payment.kind", Code(() => Pay(ReleasePayments.Deposit)));
        Assert.Equal("release.payment.kind", Code(() => Pay(statement: Guid.NewGuid())));

        var payment = Pay(payer: "J. Doe");
        var refund = Pay(ReleasePayments.Refund);
        Assert.Equal(2500, payment.SignedCents);
        Assert.Equal(-2500, refund.SignedCents);
        Assert.Equal(2, request.Entries.Count(e => e.Kind == ReleaseRequests.PaymentRecorded));
        Assert.DoesNotContain(request.Entries, e => (e.Note ?? "").Contains("J. Doe")); // the payer's name stays on the payment

        Assert.Equal("release.fees.reason", Code(() => payment.Reverse(request, "", Today, Clerk, Now)));
        payment.Reverse(request, "Entered twice.", Today, Clerk, Now);
        Assert.Equal(0, payment.SignedCents);
        Assert.True(payment.IsReversed);
        Assert.Equal("release.payment.reversed", Code(() => payment.Reverse(request, "Again.", Today, Clerk, Now)));
    }

    [Fact]
    public void The_audit_trail_gets_the_amount_of_every_step_and_no_word_somebody_typed()
    {
        var request = Request();
        var estimate = SentInLetter(request, 2000); // $200.00
        estimate.RecordAnswer(request, ReleaseFeeStatements.Accepted, Sent, Policy, Today, Clerk, Now);
        estimate.AskForDeposit(request, 100_00, Sent, true, Policy, [estimate], Today, Clerk, Now);
        estimate.RecordDepositReceived(request, 120_00, Sent, Policy, Today, Clerk, Now);
        estimate.ReverseDepositReceived(request, 120_00, "Typed reason", Policy, Clerk, Now);
        var charge = Draft(request, Pages(1000), ReleaseFeeStatements.FinalCharge, sequence: 2);
        charge.MarkSent(request, Policy, Sent, ReleaseLetters.Email, null, null, [charge], Today, Clerk, Now);
        var payment = ReleasePayment.Record(request, 1, ReleasePayments.Payment, null, 60_00, Sent, ReleasePayments.Check, "TYPED-77", "Typed Payer", "Typed note", Today, Clerk, Now);
        payment.Reverse(request, "Typed reason", Today, Clerk, Now);
        ReleasePayment.Record(request, 2, ReleasePayments.Refund, null, 5_25, Sent, ReleasePayments.Cash, null, null, null, Today, Clerk, Now);
        charge.Waive(request, ReleaseFeeStatements.PublicInterest, 0, "Typed reason", [], Today, Clerk, Now);

        var audited = request.DomainEvents.OfType<ReleaseRequestChangedDomainEvent>().Select(e => e.What).ToList();
        Assert.Equal(
        [
            "cost statement sent: $200.00, statement C1",
            "cost statement answered: accepted the estimated charges, statement C1",
            "deposit asked for: $100.00, statement C1",
            "deposit received and deadlines restarted: $120.00, statement C1", // what arrived, not what was asked
            "deposit entry reversed and deadlines restored: $120.00, statement C1",
            "requester told the charge: $100.00, statement C2",
            "payment recorded: $60.00, check",
            "payment entry reversed: $60.00, check",
            "payment recorded: refund of $5.25, cash",
            "charge waived or reduced: $100.00 to $0.00, statement C2",
        ], audited);
        Assert.DoesNotContain(audited, w => w.Contains("Typed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Money_is_written_down_on_a_closed_request_and_no_new_statement_is()
    {
        var request = Request();
        request.Close(ReleaseRequests.Withdrawn, "No answer to the cost statement.", Clerk, Now);

        Assert.Equal("release.closed", Code(() => ReleaseFeeStatement.Start(request, 1, ReleaseFeeStatements.Estimate, Clerk, Now)));
        var payment = ReleasePayment.Record(request, 1, ReleasePayments.Payment, null, 500, Sent, ReleasePayments.Cash, null, null, null, Today, Clerk, Now);
        Assert.Equal(500, payment.SignedCents);
    }

    [Fact]
    public void The_statement_letter_says_everything_the_section_requires()
    {
        var body = string.Join('\n', ReleaseFees.StatementParagraphs(Rules, new ReleaseFeeStatementFacts(12345, "the records can be read at this office at no charge.")));
        Assert.Contains("$123.45", body);
        Assert.Contains("read at this office at no charge. If you wish, you may contact", body);

        var plain = string.Join('\n', ReleaseFees.StatementParagraphs(Rules, new ReleaseFeeStatementFacts(5000)));
        Assert.Contains("knows of no less costly or no-cost way", plain); // 70.7(a)(2): whether there is one, so also when there is none
        Assert.DoesNotContain("updated itemized statement. It replaces", plain);
        Assert.Contains("an amount that exceeds this estimate by 20 percent or more", plain); // 552.2615(d)(2)

        var updated = string.Join('\n', ReleaseFees.StatementParagraphs(Rules,
            new ReleaseFeeStatementFacts(15000, null, "R-2026-000012-C1", new DateOnly(2026, 6, 1), 10000)));
        Assert.Contains("It replaces estimate R-2026-000012-C1, provided to you on June 1, 2026, which estimated $100.00.", updated);
        Assert.Contains("552.2615(c)", updated);
        // 552.2615(d)(1): after an updated statement its own amount is the most, not 20 percent above it.
        Assert.DoesNotContain("an amount that exceeds this estimate", updated);
        Assert.All(ReleaseFees.TexasStatementRequirements, r => Assert.True(
            new[] { body, plain, updated }.Any(text => text.Contains(r.Phrase, StringComparison.Ordinal)), r.Phrase));
        // What every statement says, whichever it is.
        Assert.All(ReleaseFees.TexasStatementRequirements.Where(r => r.Statute is "552.2615(a)(1)" or "552.2615(a)(2)" or "552.2615(a)(3)" || r.Statute.StartsWith("552.2615(b)")),
            r => Assert.All([body, plain, updated], text => Assert.Contains(r.Phrase, text)));
    }

    [Fact]
    public void Deposits_reversed_in_any_order_leave_the_clock_where_the_ones_that_stand_put_it()
    {
        ReleaseFeeStatement Deposit(ReleaseRequest request, int sequence, DateOnly day)
        {
            var asked = ReleaseFeeStatement.AskForEarlierUnpaid(request, sequence, 150_00, "R-2026-000002", true, Texas, Sent, Today, Clerk, Now);
            asked.RecordDepositReceived(request, 150_00, day, Policy, Today, Clerk, Now);
            return asked;
        }
        var (early, late) = (Sent.AddDays(3), Sent.AddDays(9));
        foreach (var (first, second, reversedFirst) in new[]
                 {
                     (early, late, 0), (early, late, 1), (late, early, 0), (late, early, 1), (early, early, 0), (early, early, 1),
                 })
        {
            var request = Request();
            var due = request.StatutoryDueOn;
            ReleaseFeeStatement[] both = [Deposit(request, 1, first), Deposit(request, 2, second)];
            Assert.Equal(first > second ? first : second, request.ClockStartsOn);

            both[reversedFirst].ReverseDepositReceived(request, 150_00, "Wrong request.", Policy, Clerk, Now);
            Assert.Equal(reversedFirst == 0 ? second : first, request.ClockStartsOn);
            both[1 - reversedFirst].ReverseDepositReceived(request, 150_00, "Wrong request.", Policy, Clerk, Now);
            Assert.Equal(Received, request.ClockStartsOn);
            Assert.Equal(due, request.StatutoryDueOn);
        }
    }

    [Fact]
    public void A_deposit_on_an_updated_estimate_is_at_most_what_the_deposits_before_it_leave()
    {
        var request = Request();
        var first = SentInLetter(request, 1500);
        first.AskForDeposit(request, 150_00, Sent, true, Policy, [first], Today, Clerk, Now);
        first.RecordDepositReceived(request, 150_00, Sent, Policy, Today, Clerk, Now);
        var updated = SentInLetter(request, 2000, 2, first);
        ReleaseFeeStatement[] both = [first, updated];
        Assert.True(first.IsReplacedIn(both));
        Assert.Equal(50_00, updated.DepositMostIn(both));
        Assert.Equal("release.deposit.amount", Code(() => updated.AskForDeposit(request, 50_01, Sent, true, Policy, both, Today, Clerk, Now)));
        updated.AskForDeposit(request, 50_00, Sent, true, Policy, both, Today, Clerk, Now);
        Assert.NotNull(updated.DepositDueBefore);
    }

    [Fact]
    public void A_reduced_charge_is_held_to_the_limit_by_what_is_asked_of_the_requester()
    {
        var request = Request();
        var charge = Draft(request, Pages(390), ReleaseFeeStatements.FinalCharge);
        var limit = (35_00L, "At most $35.00.");
        Assert.Equal("release.fees.over-limit", Code(() => charge.MarkSent(request, Policy, Sent, ReleaseLetters.Email, null, limit, [charge], Today, Clerk, Now)));
        charge.Waive(request, ReleaseFeeStatements.PublicInterest, 35_00, "For a school.", [charge], Today, Clerk, Now);
        charge.MarkSent(request, Policy, Sent, ReleaseLetters.Email, null, limit, [charge], Today, Clerk, Now);
        Assert.True(charge.IsSent);
    }

    [Fact]
    public void The_statement_letter_is_started_from_an_estimate_of_its_own_request_and_only_where_the_state_has_the_rules()
    {
        var request = Request();
        var estimate = Draft(request, Pages(500));
        var letter = ReleaseLetter.StartCostStatement(request, 1, estimate, [estimate], Texas, Clerk, Now);
        Assert.Equal((ReleaseLetters.CostStatement, (Guid?)estimate.Id), (letter.Kind, letter.FeeStatementId));
        Assert.Equal(letter.Id, estimate.LetterId);

        var another = Request();
        Assert.Throws<ArgumentException>(() => ReleaseLetter.StartCostStatement(another, 1, Draft(request, Pages(500)), [], Texas, Clerk, Now));
        Assert.Equal("release.letter.kind",
            Code(() => ReleaseLetter.StartCostStatement(another, 1, Draft(another, Pages(500)), [], Oklahoma, Clerk, Now)));
    }

    [Fact]
    public void The_statement_letter_is_offered_in_Texas_and_never_among_the_letters_a_clerk_picks()
    {
        Assert.True(ReleaseLetters.IsOffered(ReleaseLetters.CostStatement, Texas));
        Assert.False(ReleaseLetters.IsOffered(ReleaseLetters.CostStatement, Oklahoma));
        Assert.DoesNotContain(ReleaseLetters.CostStatement, ReleaseLetters.KindsFor(Texas));
        Assert.All(ReleaseLetters.KindsFor(Texas), kind => Assert.True(ReleaseLetters.IsOffered(kind, Texas)));
    }
}
