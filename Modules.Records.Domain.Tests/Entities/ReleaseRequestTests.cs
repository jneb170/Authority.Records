using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>The public information request log (roadmap 1.19): deadlines, steps and statuses.</summary>
public sealed class ReleaseRequestTests
{
    private static readonly Guid Jurisdiction = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 25, 16, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Wednesday = new(2026, 11, 25); // the day before Thanksgiving
    private static readonly DateOnly Today = new(2026, 12, 4);

    private static ReleaseDeadlinePolicy TexasPolicy(int days = 10, string kind = ReleaseRequests.BusinessDays) =>
        new(StateProfile.Texas, new PublicRecordsCalendar(StateProfile.Texas), days, kind);

    private static ReleaseDeadlinePolicy OklahomaPolicy(int days = 0) =>
        new(new StateProfile("OK"), new PublicRecordsCalendar(new StateProfile("OK")), days, ReleaseRequests.BusinessDays);

    private static readonly ReleaseRequester Requester = new("A. Requester", "The Daily Example", "news@example.test", ReleaseRequests.Media);

    private static ReleaseRequest Log(
        ReleaseDeadlinePolicy? policy = null, DateOnly? receivedOn = null, string via = ReleaseRequests.Email,
        DateOnly? postmark = null, DateOnly? dueByHand = null) =>
        ReleaseRequest.Log(Jurisdiction, Agency, 2026, 12, Requester,
            new ReleaseReceipt(Now, receivedOn ?? Wednesday, via, postmark), "Offense report 26-000123",
            [(ReleaseCopies.IncidentRecord, Guid.NewGuid())], dueByHand, policy ?? TexasPolicy(), Today, Clerk, Now);

    [Fact]
    public void A_texas_request_is_due_on_the_tenth_business_day_after_receipt_and_the_event_carries_no_requester_detail()
    {
        var request = Log();

        Assert.Equal("R-2026-000012", request.DisplayNumber);
        Assert.Equal(new DateOnly(2026, 12, 11), request.StatutoryDueOn);
        Assert.Equal(new DateOnly(2026, 12, 11), request.DueOn);
        Assert.Equal(ReleaseRequests.Open, request.Status);
        Assert.NotEqual(Guid.Empty, request.ContentVersion);

        var logged = Assert.IsType<ReleaseRequestLoggedDomainEvent>(Assert.Single(request.DomainEvents));
        Assert.Equal(Wednesday, logged.ReceivedOn);
        Assert.DoesNotContain(typeof(ReleaseRequestLoggedDomainEvent).GetProperties(), p => p.Name.Contains("Requester"));
    }

    [Fact]
    public void The_agencys_target_can_be_earlier_than_the_law_but_never_later()
    {
        Assert.Equal(new DateOnly(2026, 12, 4), Log(TexasPolicy(5)).DueOn);
        Assert.Equal(new DateOnly(2026, 12, 2), Log(TexasPolicy(7, ReleaseRequests.CalendarDays)).DueOn);

        // A target longer than the statutory days still yields the statutory date.
        var lenient = Log(TexasPolicy(30));
        Assert.Equal(lenient.StatutoryDueOn, lenient.DueOn);
    }

    [Fact]
    public void A_due_date_set_by_hand_may_be_earlier_but_not_after_the_statutory_date()
    {
        Assert.Equal(new DateOnly(2026, 12, 1), Log(dueByHand: new DateOnly(2026, 12, 1)).DueOn);

        var ex = Assert.Throws<DomainException>(() => Log(dueByHand: new DateOnly(2026, 12, 14)));
        Assert.Equal("release.due.after-statutory", ex.Code);
    }

    [Fact]
    public void A_mailed_request_with_no_receipt_date_counts_from_the_third_business_day_after_the_postmark()
    {
        // Postmarked Monday 23 November 2026: the third business day after is Monday 30 (26 and 27 are holidays). Found in
        // the mail room and recorded on 3 December, after the deemed date.
        var request = Log(via: ReleaseRequests.Mail, postmark: new DateOnly(2026, 11, 23), receivedOn: new DateOnly(2026, 12, 3));

        Assert.Equal(new DateOnly(2026, 11, 30), request.ReceivedOn);
        Assert.Equal(new DateOnly(2026, 11, 23), request.PostmarkedOn);
        Assert.Equal(new DateOnly(2026, 12, 14), request.StatutoryDueOn);
        // 552.301(a-1) is for the ruling dates only; the production date counts from the postmark, the earliest receipt.
        Assert.Equal(new DateOnly(2026, 12, 9), request.ProductionDueOn);
        Assert.Equal(new DateOnly(2026, 12, 9), request.DueOn);
    }

    [Fact]
    public void Only_a_mailed_request_has_a_postmark_and_none_is_received_in_the_future()
    {
        Assert.Equal("release.postmark", Assert.Throws<DomainException>(() => Log(postmark: new DateOnly(2026, 11, 23))).Code);
        Assert.Equal("release.date.future", Assert.Throws<DomainException>(() => Log(receivedOn: Today.AddDays(1))).Code);
    }

    [Fact]
    public void Outside_texas_there_is_no_statutory_date_and_the_target_or_the_clerks_date_applies()
    {
        var none = Log(OklahomaPolicy());
        Assert.Null(none.StatutoryDueOn);
        Assert.Null(none.DueOn);

        Assert.Equal(new DateOnly(2026, 11, 30), Log(OklahomaPolicy(3)).DueOn); // weekends only: Thu 26, Fri 27, Mon 30
        Assert.Equal(new DateOnly(2027, 1, 15), Log(OklahomaPolicy(), dueByHand: new DateOnly(2027, 1, 15)).DueOn);
    }

    [Fact]
    public void A_clarification_keeps_the_original_dates_and_shows_the_withdrawal_day()
    {
        var request = Log();
        request.RecordClarificationSent(new DateOnly(2026, 11, 30), ReleaseRequests.EmailToRequester, consequenceStated: true, null, TexasPolicy(), Today, Clerk, Now);

        Assert.Equal(ReleaseRequests.AwaitingClarification, request.Status);
        Assert.Equal(new DateOnly(2027, 1, 30), request.ClarificationWithdrawalOn); // 61 days after (552.222(d))
        Assert.Equal(new DateOnly(2026, 12, 11), request.DueOn);

        request.RecordClarificationAnswered(new DateOnly(2026, 12, 3), restartClock: false, null, TexasPolicy(), Today, Clerk, Now);
        Assert.Equal(ReleaseRequests.Open, request.Status);
        Assert.Equal(new DateOnly(2026, 12, 11), request.DueOn);
        Assert.Null(request.ClarificationWithdrawalOn);
    }

    [Fact]
    public void Restarting_the_clock_on_a_clarification_answer_needs_a_note_and_counts_from_the_answer()
    {
        var request = Log();
        request.RecordClarificationSent(new DateOnly(2026, 11, 30), ReleaseRequests.CertifiedMailToRequester, consequenceStated: true, null, TexasPolicy(), Today, Clerk, Now);

        Assert.Equal("release.clarification.restart-note", Assert.Throws<DomainException>(() =>
            request.RecordClarificationAnswered(new DateOnly(2026, 12, 3), restartClock: true, " ", TexasPolicy(), Today, Clerk, Now)).Code);

        request.RecordClarificationAnswered(new DateOnly(2026, 12, 3), restartClock: true, "Narrowed to the offense report only.", TexasPolicy(), Today, Clerk, Now);
        Assert.Equal(new DateOnly(2026, 12, 3), request.ClockStartsOn);
        Assert.Equal(new DateOnly(2026, 12, 17), request.StatutoryDueOn);
        // The original date is kept, and the production date still counts from the receipt, so the request stays due then.
        Assert.Equal(new DateOnly(2026, 12, 11), request.OriginalStatutoryDueOn);
        Assert.Equal(new DateOnly(2026, 12, 11), request.DueOn);
        Assert.Contains(request.Entries, e => e.Kind == ReleaseRequests.ClarificationAnswered && e.Note!.StartsWith("Deadlines restarted"));
    }

    [Theory]
    [InlineData(ReleaseRequests.OtherClarificationMethod, true)]
    [InlineData(ReleaseRequests.EmailToRequester, false)]
    public void A_clarification_has_no_withdrawal_date_unless_its_method_and_wording_qualify(string method, bool consequenceStated)
    {
        var request = Log();
        request.RecordClarificationSent(new DateOnly(2026, 11, 30), method, consequenceStated, null, TexasPolicy(), Today, Clerk, Now);

        Assert.Null(request.ClarificationWithdrawalOn);
    }

    [Fact]
    public void A_certified_production_date_is_tracked_and_a_previous_determination_must_be_named()
    {
        var request = Log();
        request.RecordStep(ReleaseRequests.ProductionDateCertified, new DateOnly(2026, 12, 21), "10 a.m. at the records counter.", Today, Clerk, Now);
        Assert.Equal(new DateOnly(2026, 12, 21), request.ProductionPromisedOn);

        Assert.Equal("release.entry.note", Assert.Throws<DomainException>(() =>
            request.RecordStep(ReleaseRequests.PreviousDetermination, new DateOnly(2026, 12, 2), null, Today, Clerk, Now)).Code);
    }

    [Fact]
    public void Requesting_a_ruling_sets_the_fifteenth_business_day()
    {
        var request = Log();
        request.RecordRulingRequested(new DateOnly(2026, 12, 4), null, TexasPolicy(), Today, Clerk, Now);

        Assert.Equal(ReleaseRequests.RulingRequested, request.Status);
        Assert.Equal(new DateOnly(2026, 12, 18), request.RulingSubmissionDueOn);
    }

    [Fact]
    public void Closing_needs_a_disposition_and_a_summary_and_reopening_needs_a_reason()
    {
        var request = Log();
        Assert.Equal("release.summary", Assert.Throws<DomainException>(() =>
            request.Close(ReleaseRequests.ReleasedInPart, "  ", Clerk, Now)).Code);

        request.Close(ReleaseRequests.ReleasedInPart, "Basic information released; the narrative withheld under 552.108(a)(1).", Clerk, Now);
        Assert.True(request.IsClosed);
        Assert.Equal("release.closed", Assert.Throws<DomainException>(() => request.Assign(Clerk, Clerk, Now)).Code);

        request.Reopen("Closed on the wrong request.", Clerk, Now);
        Assert.Equal(ReleaseRequests.Open, request.Status);
        Assert.Null(request.Disposition);
    }

    [Fact]
    public void Correcting_the_received_date_recomputes_the_deadlines()
    {
        var request = Log();
        var before = request.ContentVersion;

        request.Correct(Requester, new ReleaseReceipt(Now, new DateOnly(2026, 11, 30), ReleaseRequests.Email, null),
            "Offense report 26-000123", [], null, TexasPolicy(), Today, Clerk, Now);

        Assert.Equal(new DateOnly(2026, 12, 14), request.StatutoryDueOn);
        Assert.NotEqual(before, request.ContentVersion);
        Assert.Contains(request.DomainEvents.OfType<ReleaseRequestChangedDomainEvent>(), e => e.What.Contains("received date corrected"));
    }

    [Fact]
    public void Correcting_a_detail_moves_no_stored_date_when_the_calendar_changed_since_logging()
    {
        var request = Log();
        request.RecordRulingRequested(new DateOnly(2026, 12, 4), null, TexasPolicy(), Today, Clerk, Now);
        var (statutory, due, ruling) = (request.StatutoryDueOn, request.DueOn, request.RulingSubmissionDueOn);

        // The agency designates nonbusiness days inside the window after the request was logged.
        var changed = new ReleaseDeadlinePolicy(StateProfile.Texas,
            new PublicRecordsCalendar(StateProfile.Texas, designatedNonBusinessDays: [new DateOnly(2026, 12, 7), new DateOnly(2026, 12, 8)]),
            10, ReleaseRequests.BusinessDays);
        request.Correct(Requester with { Name = "A. Requester Jr." }, new ReleaseReceipt(Now, Wednesday, ReleaseRequests.Email, null),
            "Offense report 26-000123", [], null, changed, Today, Clerk, Now);

        Assert.Equal(statutory, request.StatutoryDueOn);
        Assert.Equal(due, request.DueOn);
        Assert.Equal(ruling, request.RulingSubmissionDueOn);
    }

    [Fact]
    public void Correcting_a_mailed_request_keeps_a_clock_restarted_on_a_clarification_answer()
    {
        var request = Log(via: ReleaseRequests.Mail, postmark: new DateOnly(2026, 11, 23));
        request.RecordClarificationSent(new DateOnly(2026, 12, 1), ReleaseRequests.EmailToRequester, consequenceStated: true, null, TexasPolicy(), Today, Clerk, Now);
        request.RecordClarificationAnswered(new DateOnly(2026, 12, 3), restartClock: true, "Narrowed to the offense report.", TexasPolicy(), Today, Clerk, Now);

        // The screen sends back the receipt as it was logged: the instant's own date, not the deemed date.
        request.Correct(Requester with { Organization = null }, new ReleaseReceipt(Now, Wednesday, ReleaseRequests.Mail, new DateOnly(2026, 11, 23)),
            "Offense report 26-000123", [], null, TexasPolicy(), Today, Clerk, Now);

        Assert.Equal(new DateOnly(2026, 12, 3), request.ClockStartsOn);
        // Recorded in hand on Wednesday 25 November, before the deemed 30th, so it counts from the 25th; the correction
        // repeated the postmark, so nothing was worked out again.
        Assert.Equal(new DateOnly(2026, 11, 25), request.ReceivedOn);
        Assert.Equal(new DateOnly(2026, 12, 11), request.OriginalStatutoryDueOn);
    }

    [Fact]
    public void Correcting_a_detail_of_a_mailed_request_days_later_moves_none_of_its_dates()
    {
        // Postmarked Tuesday 1 December and logged on the 2nd, before its deemed date (the 4th): it counts from the 2nd.
        var request = ReleaseRequest.Log(Jurisdiction, Agency, 2026, 1, Requester,
            new ReleaseReceipt(Now, new DateOnly(2026, 12, 2), ReleaseRequests.Mail, new DateOnly(2026, 12, 1)), "x", [], null,
            TexasPolicy(), new DateOnly(2026, 12, 2), Clerk, Now);
        var (received, statutory, target) = (request.ReceivedOn, request.StatutoryDueOn, request.TargetDueOn);

        // On the 7th the clerk corrects the organisation; the screen sends the same receipt back.
        request.Correct(Requester with { Organization = "Another paper" },
            new ReleaseReceipt(Now, new DateOnly(2026, 12, 2), ReleaseRequests.Mail, new DateOnly(2026, 12, 1)), "x", [], null,
            TexasPolicy(), new DateOnly(2026, 12, 7), Clerk, Now);

        Assert.Equal(received, request.ReceivedOn);
        Assert.Equal(statutory, request.StatutoryDueOn);
        Assert.Equal(target, request.TargetDueOn);
    }

    [Fact]
    public void A_corrected_channel_takes_away_an_emailed_clarifications_withdrawal_date()
    {
        var request = Log(via: ReleaseRequests.Email);
        request.RecordClarificationSent(new DateOnly(2026, 11, 30), ReleaseRequests.EmailToRequester, consequenceStated: true, null, TexasPolicy(), Today, Clerk, Now);
        Assert.NotNull(request.ClarificationWithdrawalOn);

        request.Correct(Requester, new ReleaseReceipt(Now, Wednesday, ReleaseRequests.Portal, null), "Offense report 26-000123", [], null,
            TexasPolicy(), Today, Clerk, Now);

        Assert.Null(request.ClarificationWithdrawalOn); // 552.222(g): the request did not come by e-mail
    }

    [Fact]
    public void A_mailed_request_in_hand_today_is_never_deemed_received_after_today()
    {
        // Postmarked Tuesday 1 December, logged Wednesday 2 December: the third business day after the postmark is the
        // 4th, but the agency holds the request on the 2nd.
        var request = ReleaseRequest.Log(Jurisdiction, Agency, 2026, 1, Requester,
            new ReleaseReceipt(Now, new DateOnly(2026, 12, 2), ReleaseRequests.Mail, new DateOnly(2026, 12, 1)), "x", [], null,
            TexasPolicy(), new DateOnly(2026, 12, 2), Clerk, Now);

        Assert.Equal(new DateOnly(2026, 12, 2), request.ReceivedOn);
        Assert.Equal(new DateOnly(2026, 12, 16), request.StatutoryDueOn);
    }

    [Fact]
    public void A_closed_request_takes_a_note_but_no_other_step_until_reopened()
    {
        var request = Log();
        request.Close(ReleaseRequests.ReleasedInFull, "Report released.", Clerk, Now);

        request.RecordStep(ReleaseRequests.Note, null, "Requester called to say thanks.", Today, Clerk, Now);
        Assert.Equal("release.closed", Assert.Throws<DomainException>(() =>
            request.RecordStep(ReleaseRequests.ProductionDateCertified, new DateOnly(2026, 12, 21), null, Today, Clerk, Now)).Code);
        Assert.Null(request.ProductionPromisedOn);
    }

    [Fact]
    public void A_clerk_records_the_statutory_steps_and_a_certified_production_date_needs_its_date()
    {
        var request = Log();
        request.RecordStep(ReleaseRequests.NoRecordsNotice, new DateOnly(2026, 12, 2), "Letter by e-mail.", Today, Clerk, Now);
        Assert.Equal("release.entry.date", Assert.Throws<DomainException>(() =>
            request.RecordStep(ReleaseRequests.ProductionDateCertified, null, null, Today, Clerk, Now)).Code);
        Assert.Equal("release.entry.kind", Assert.Throws<DomainException>(() =>
            request.RecordStep(ReleaseRequests.CopyIssued, null, null, Today, Clerk, Now)).Code);

        // A certified production date lies in the future, which is allowed.
        request.RecordStep(ReleaseRequests.ProductionDateCertified, new DateOnly(2026, 12, 21), null, Today, Clerk, Now);
        Assert.Equal(2, request.Entries.Count(e => e.Kind is ReleaseRequests.NoRecordsNotice or ReleaseRequests.ProductionDateCertified));
    }

    [Fact]
    public void Requester_details_are_required_and_bounded()
    {
        Assert.Equal("release.requester", Assert.Throws<DomainException>(() =>
            ReleaseRequest.Log(Jurisdiction, Agency, 2026, 1, Requester with { Name = " " },
                new ReleaseReceipt(Now, Wednesday, ReleaseRequests.Email, null), "x", [], null, TexasPolicy(), Today, Clerk, Now)).Code);
        Assert.Equal("release.requester.kind", Assert.Throws<DomainException>(() =>
            ReleaseRequest.Log(Jurisdiction, Agency, 2026, 1, Requester with { Kind = "Celebrity" },
                new ReleaseReceipt(Now, Wednesday, ReleaseRequests.Email, null), "x", [], null, TexasPolicy(), Today, Clerk, Now)).Code);
    }

    [Fact]
    public void Correcting_only_the_details_keeps_the_target_worked_out_when_the_request_was_logged()
    {
        var request = Log(TexasPolicy(5));
        Assert.Equal(new DateOnly(2026, 12, 4), request.DueOn);

        // The target was lengthened, and a nonbusiness day designated inside the window, after logging.
        var changed = new ReleaseDeadlinePolicy(StateProfile.Texas,
            new PublicRecordsCalendar(StateProfile.Texas, designatedNonBusinessDays: [new DateOnly(2026, 12, 1)]), 10, ReleaseRequests.BusinessDays);
        request.Correct(Requester with { Name = "A. Requester Jr." }, new ReleaseReceipt(Now, Wednesday, ReleaseRequests.Email, null),
            "Offense report 26-000123", [], null, changed, Today, Clerk, Now);

        Assert.Equal(new DateOnly(2026, 12, 4), request.TargetDueOn);
        Assert.Equal(new DateOnly(2026, 12, 4), request.DueOn);
    }

    [Fact]
    public void A_new_channel_or_time_of_day_on_the_same_date_moves_no_date_and_keeps_a_restarted_clock()
    {
        var request = Log();
        request.RecordClarificationSent(new DateOnly(2026, 11, 30), ReleaseRequests.CertifiedMailToRequester, consequenceStated: true, null, TexasPolicy(), Today, Clerk, Now);
        request.RecordClarificationAnswered(new DateOnly(2026, 12, 3), restartClock: true, "Narrowed to the offense report.", TexasPolicy(), Today, Clerk, Now);

        // A client that round-trips the instant to the minute, and corrects the channel.
        request.Correct(Requester, new ReleaseReceipt(Now.AddTicks(-3), Wednesday, ReleaseRequests.Portal, null),
            "Offense report 26-000123", [], null, TexasPolicy(), Today, Clerk, Now);

        Assert.Equal(ReleaseRequests.Portal, request.ReceivedVia);
        Assert.Equal(new DateOnly(2026, 12, 3), request.ClockStartsOn);
        Assert.Equal(new DateOnly(2026, 12, 17), request.StatutoryDueOn);
        Assert.Equal(new DateOnly(2026, 12, 11), request.OriginalStatutoryDueOn);
    }

    [Fact]
    public void Correcting_the_received_date_after_a_restart_keeps_the_restart_and_cannot_move_receipt_past_it()
    {
        var request = Log();
        request.RecordClarificationSent(new DateOnly(2026, 11, 30), ReleaseRequests.CertifiedMailToRequester, consequenceStated: true, null, TexasPolicy(), Today, Clerk, Now);
        request.RecordClarificationAnswered(new DateOnly(2026, 12, 3), restartClock: true, "Narrowed to the offense report.", TexasPolicy(), Today, Clerk, Now);

        request.Correct(Requester, new ReleaseReceipt(Now, new DateOnly(2026, 11, 24), ReleaseRequests.Email, null),
            "Offense report 26-000123", [], null, TexasPolicy(), Today, Clerk, Now);

        Assert.Equal(new DateOnly(2026, 11, 24), request.ReceivedOn);
        Assert.Equal(new DateOnly(2026, 12, 3), request.ClockStartsOn);
        Assert.Equal(new DateOnly(2026, 12, 10), request.OriginalStatutoryDueOn);
        Assert.Equal(new DateOnly(2026, 12, 10), request.DueOn); // the production date, from the corrected receipt

        Assert.Equal("release.received.after-restart", Assert.Throws<DomainException>(() =>
            request.Correct(Requester, new ReleaseReceipt(Now, Today, ReleaseRequests.Email, null),
                "Offense report 26-000123", [], null, TexasPolicy(), Today, Clerk, Now)).Code);
    }

    [Theory]
    [InlineData(ReleaseRequests.Email, true)]
    [InlineData(ReleaseRequests.Mail, false)]
    [InlineData(ReleaseRequests.InPerson, false)]
    public void An_emailed_clarification_counts_toward_withdrawal_only_when_the_request_came_by_email(string via, bool withdrawalDate)
    {
        var request = Log(via: via);
        request.RecordClarificationSent(new DateOnly(2026, 11, 30), ReleaseRequests.EmailToRequester, consequenceStated: true, null, TexasPolicy(), Today, Clerk, Now);

        Assert.Equal(withdrawalDate ? new DateOnly(2027, 1, 30) : null, request.ClarificationWithdrawalOn); // 552.222(g)
    }

    [Fact]
    public void Outside_texas_a_reopened_request_still_waits_on_its_ruling_and_takes_no_second_request()
    {
        var request = Log(OklahomaPolicy(), dueByHand: new DateOnly(2026, 12, 9));
        request.RecordRulingRequested(new DateOnly(2026, 12, 1), null, OklahomaPolicy(), Today, Clerk, Now);
        request.Close(ReleaseRequests.Withdrawn, "Closed in error.", Clerk, Now);
        request.Reopen("Closed the wrong request.", Clerk, Now);

        Assert.Equal(ReleaseRequests.RulingRequested, request.Status);
        Assert.Equal("release.ruling.pending", Assert.Throws<DomainException>(() =>
            request.RecordRulingRequested(new DateOnly(2026, 12, 2), null, OklahomaPolicy(), Today, Clerk, Now)).Code);
    }

    [Fact]
    public void A_request_closed_while_awaiting_clarification_reopens_awaiting_it()
    {
        var request = Log();
        request.RecordClarificationSent(new DateOnly(2026, 11, 30), ReleaseRequests.CertifiedMailToRequester, consequenceStated: true, null, TexasPolicy(), Today, Clerk, Now);
        request.Close(ReleaseRequests.Withdrawn, "No answer.", Clerk, Now);
        request.Reopen("The answer was in the mail room.", Clerk, Now);

        Assert.Equal(ReleaseRequests.AwaitingClarification, request.Status);
        request.RecordClarificationAnswered(new DateOnly(2026, 12, 3), restartClock: false, null, TexasPolicy(), Today, Clerk, Now);
        Assert.Equal(ReleaseRequests.Open, request.Status);
    }

    [Fact]
    public void A_certified_production_date_is_after_receipt_and_within_a_year_and_no_request_arrives_in_the_future()
    {
        var request = Log();
        Assert.Equal("release.entry.date", Assert.Throws<DomainException>(() =>
            request.RecordStep(ReleaseRequests.ProductionDateCertified, new DateOnly(2026, 11, 20), null, Today, Clerk, Now)).Code);
        Assert.Equal("release.entry.date", Assert.Throws<DomainException>(() =>
            request.RecordStep(ReleaseRequests.ProductionDateCertified, Today.AddDays(400), null, Today, Clerk, Now)).Code);

        Assert.Equal("release.date.future", Assert.Throws<DomainException>(() =>
            ReleaseRequest.Log(Jurisdiction, Agency, 2026, 13, Requester,
                new ReleaseReceipt(Now.AddHours(1), Wednesday, ReleaseRequests.Mail, new DateOnly(2026, 11, 20)), "x", [], null,
                TexasPolicy(), Today, Clerk, Now)).Code);
    }

    [Fact]
    public void Closing_with_withholding_that_needs_a_ruling_waits_for_the_ruling_request_or_a_previous_determination()
    {
        var request = Log();
        var facts = new ReleaseClosingFacts(CopiesWithholdUnderRuling: true, CopiesWithholdAnything: true, RulingRequiredToWithhold: true);

        Assert.Equal("release.ruling.needed", Assert.Throws<DomainException>(() =>
            request.Close(ReleaseRequests.ReleasedInPart, "Narrative withheld.", Clerk, Now, facts)).Code);
        Assert.Equal("release.ruling.needed", Assert.Throws<DomainException>(() =>
            request.Close(ReleaseRequests.OtherDisposition, "Referred.", Clerk, Now, facts)).Code);
        Assert.Equal("release.disposition.withheld", Assert.Throws<DomainException>(() =>
            request.Close(ReleaseRequests.ReleasedInFull, "All of it.", Clerk, Now, facts)).Code);
        Assert.True(request.RulingOutstanding(true));

        request.RecordStep(ReleaseRequests.PreviousDetermination, new DateOnly(2026, 12, 1), "Open Records Decision No. 684 (2009).", Today, Clerk, Now);
        Assert.False(request.RulingOutstanding(true));
        request.Close(ReleaseRequests.ReleasedInPart, "Narrative withheld.", Clerk, Now, facts);
        Assert.True(request.IsClosed);
    }

    [Fact]
    public void Withholding_a_whole_record_needs_a_ruling_on_record_where_the_law_asks_for_one_and_a_withdrawal_needs_none()
    {
        var texas = new ReleaseClosingFacts(false, false, RulingRequiredToWithhold: true);
        Assert.Equal("release.ruling.needed", Assert.Throws<DomainException>(() =>
            Log().Close(ReleaseRequests.Withheld, "All withheld.", Clerk, Now, texas)).Code);
        Log().Close(ReleaseRequests.Withdrawn, "Withdrawn by phone.", Clerk, Now,
            new ReleaseClosingFacts(CopiesWithholdUnderRuling: true, CopiesWithholdAnything: true, RulingRequiredToWithhold: true));
        Log().Close(ReleaseRequests.Withheld, "All withheld.", Clerk, Now, new ReleaseClosingFacts(false, false, RulingRequiredToWithhold: false));
    }

    [Fact]
    public void A_ruling_requested_after_the_tenth_business_day_is_marked_late()
    {
        var request = Log();
        request.RecordRulingRequested(new DateOnly(2026, 12, 14), null, TexasPolicy(), new DateOnly(2026, 12, 14), Clerk, Now);

        Assert.True(request.RulingRequestedLate); // due 11 December
    }
}
