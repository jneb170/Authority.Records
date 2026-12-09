using System.Text;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Modules.Records.Domain.Tests.Nibrs.Submission;

/// <summary>
/// <see cref="NibrsSubmission"/> (roadmap 1.15, D1, "The submission and its items"): every transition and refusal, the items'
/// shapes and lines, outcomes and closing, and the events, which carry ids, the month and counts only.
/// </summary>
public sealed class NibrsSubmissionTests
{
    private static readonly DateOnly Today = new(2026, 12, 8);
    private static readonly DateTime Now = new(2026, 12, 8, 15, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Agency = Guid.NewGuid();

    private static NibrsSubmission Preparing(bool cargoTheft = true, bool zeroReport = false) =>
        new NibrsSubmissionFactory().Prepare(Guid.NewGuid(), Agency, 2026, 11, 3, NibrsSubmissionFormat.TexasDpsFlatFile, " tx0000000 ",
            cargoTheft, zeroReport, Today, Clerk);

    private static NibrsIncidentReport Report(string number = "26-000100")
    {
        var incident = NibrsTestIncident.Create(incidentNum: number);
        incident.AddOffense("13A", NibrsTestIncident.Offense(weapons: ["12"]), NibrsTestIncident.Context);
        incident.AddOffender(NibrsTestIncident.Offender(), NibrsTestIncident.Context);
        incident.AddVictim(NibrsTestIncident.Person(["13A"], injuries: ["B"], circumstances: ["01"], relationships: [(1, "AQ")]), NibrsTestIncident.Context);
        return NibrsIncidentReport.Build(incident, NibrsCheckContext.ForTests(new DateOnly(2026, 11, 15), incidentHour: 22));
    }

    private static NibrsSubmissionEntry NewReport(int first, int last, Guid? source = null, string number = "26-000100") => new()
    {
        Action = NibrsSubmissionAction.Report,
        SourceKind = NibrsReportSourceKind.Incident,
        SourceId = source ?? Guid.NewGuid(),
        SourceRecordNumber = 100,
        Report = Report(number),
        ContributingRecords = [new NibrsContributingRecord(NibrsReportSourceKind.Arrest, Guid.NewGuid())],
        FirstLine = first,
        LastLine = last,
    };

    private static NibrsSubmissionEntry Replacement(int delete, int first, int last) => NewReport(first, last) with
    {
        Action = NibrsSubmissionAction.Replace,
        DeleteKeys = new NibrsReportKeys("TX0000000", "26-000100", new DateOnly(2026, 11, 15)),
        DeleteLine = delete,
    };

    private static NibrsSubmissionEntry Deletion(int line) => new()
    {
        Action = NibrsSubmissionAction.Delete,
        SourceKind = NibrsReportSourceKind.Arrest,
        SourceId = Guid.NewGuid(),
        SourceRecordNumber = 7,
        DeleteKeys = new NibrsReportKeys("TX0000000", "26A0007", new DateOnly(2026, 10, 2)),
        DeleteLine = line,
    };

    private static NibrsSubmissionEntry HeldReport(params string[] rules) => NewReport(1, 1) with
    {
        FirstLine = null,
        LastLine = null,
        HoldReasons = ["The NIBRS check finds errors in this report."],
        HeldRules = rules,
    };

    private static NibrsSubmissionFileContent File(int lines) =>
        new("TX0000000-202611-3.txt", Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("X\r\n", lines))), lines);

    /// <summary>A sent submission with a first report (lines 1 to 4) and a delete (line 5).</summary>
    private static (NibrsSubmission Submission, NibrsSubmissionItem Report, NibrsSubmissionItem Delete) Sent()
    {
        var submission = Preparing();
        var report = submission.AddItem(NewReport(1, 4));
        var delete = submission.AddItem(Deletion(5));
        submission.MarkPrepared(File(5), Now);
        submission.RecordSent(Today, Today, " DPS-77 ", Clerk, Now);
        submission.ClearDomainEvents();
        return (submission, report, delete);
    }

    // ---- Preparing ----

    [Fact]
    public void Preparing_starts_empty_with_the_month_the_format_and_the_ori_and_raises_an_event()
    {
        var submission = Preparing(zeroReport: true);

        Assert.Equal((NibrsSubmissionStatus.Preparing, 2026, 11, 3, "TX0000000"),
            (submission.Status, submission.ReportingYear, submission.ReportingMonth, submission.Sequence, submission.Ori));
        Assert.Equal((NibrsSubmissionFormat.TexasDpsFlatFile, true, true, Clerk),
            (submission.Format, submission.ReportsCargoTheft, submission.ZeroReportRequested, submission.PreparedByUserId));
        Assert.Empty(submission.Items);
        Assert.False(submission.HasFile);
        var requested = Assert.IsType<NibrsSubmissionRequestedDomainEvent>(Assert.Single(submission.DomainEvents));
        Assert.Equal((submission.Id, 2026, 11, 3, true), (requested.SubmissionId, requested.ReportingYear, requested.ReportingMonth, requested.Sequence, requested.ZeroReportRequested));
    }

    [Fact]
    public void The_clerks_additions_are_kept_with_the_request_each_once_and_named_by_kind_and_id()
    {
        var incident = new NibrsReportSource(NibrsReportSourceKind.Incident, Guid.NewGuid());
        var citation = new NibrsReportSource(NibrsReportSourceKind.Citation, Guid.NewGuid());
        var earlier = Guid.NewGuid();
        NibrsSubmission With(IReadOnlyCollection<NibrsReportSource>? include, Guid? from = null) => new NibrsSubmissionFactory().Prepare(
            Guid.NewGuid(), Agency, 2026, 11, 1, NibrsSubmissionFormat.FbiFlatFile, "TX0000000", false, false, Today, Clerk, include, from);

        var kept = With([incident, citation, incident], earlier);
        Assert.Equal([incident, citation], kept.IncludedReportList);
        Assert.Equal(earlier, kept.IncludeRejectedFrom);
        Assert.Equal(kept.IncludedReportList, NibrsReportSource.Split(kept.IncludedReports));
        Assert.Null(With(null).IncludedReports);
        Assert.Null(With([]).IncludeRejectedFrom);

        Assert.Throws<ArgumentException>(() => With([new NibrsReportSource(NibrsReportSourceKind.Arrest, Guid.Empty)]));
        Assert.Throws<ArgumentException>(() => With([null!]));
        Assert.Throws<ArgumentException>(() => With([], Guid.Empty));
        var tooMany = Enumerable.Range(0, NibrsSubmission.MaxIncludedReports + 1)
            .Select(_ => new NibrsReportSource(NibrsReportSourceKind.Incident, Guid.NewGuid())).ToList();
        Assert.Equal("nibrs.submission.too-many-included", Assert.Throws<DomainException>(() => With(tooMany)).Code);
        // A part the stored form cannot read is skipped, never guessed.
        Assert.Equal([incident], NibrsReportSource.Split($"Nothing:{Guid.NewGuid():D} Incident:{incident.Id:D} Arrest:not-an-id"));
    }

    [Theory]
    [InlineData(null, 2026, 11, "nibrs.submission.ori-required")]
    [InlineData("TX00", 2026, 11, "nibrs.submission.ori-required")]
    [InlineData("TX0000000", 2027, 1, "nibrs.submission.future-month")]
    [InlineData("TX0000000", 1990, 12, "nibrs.submission.month-out-of-range")]
    [InlineData("TX0000000", 2026, 13, "nibrs.submission.month-out-of-range")]
    [InlineData("TX0000000", 10000, 1, "nibrs.submission.month-out-of-range")]
    public void Preparing_is_refused_without_an_ori_or_for_a_month_out_of_range(string? ori, int year, int month, string code)
    {
        var refusal = Assert.Throws<DomainException>(() => new NibrsSubmissionFactory().Prepare(
            Guid.NewGuid(), Agency, year, month, 1, NibrsSubmissionFormat.FbiFlatFile, ori, false, false, Today, Clerk));
        Assert.Equal(code, refusal.Code);
    }

    [Fact]
    public void The_current_month_can_be_prepared_but_not_an_unknown_format_or_sequence()
    {
        var factory = new NibrsSubmissionFactory();
        Assert.Equal(12, factory.Prepare(Guid.NewGuid(), Agency, 2026, 12, 1, NibrsSubmissionFormat.FbiFlatFile, "TX0000000", false, false, Today, Clerk).ReportingMonth);
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Prepare(Guid.NewGuid(), Agency, 2026, 11, 1, (NibrsSubmissionFormat)99, "TX0000000", false, false, Today, Clerk));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Prepare(Guid.NewGuid(), Agency, 2026, 11, 0, NibrsSubmissionFormat.FbiFlatFile, "TX0000000", false, false, Today, Clerk));
    }

    // ---- Items ----

    [Fact]
    public void A_written_report_keeps_the_report_as_written_its_lines_and_its_contributing_records()
    {
        var submission = Preparing();
        var entry = NewReport(1, 4);

        var item = submission.AddItem(entry);

        Assert.Equal((NibrsSubmissionAction.Report, NibrsReportType.GroupAIncident, false, NibrsSubmissionOutcome.None),
            (item.Action, item.ReportType, item.Held, item.Outcome));
        Assert.Equal((1, 4, (int?)null), (item.FirstLine, item.LastLine, item.DeleteLine));
        Assert.Equal(NibrsReportFingerprint.Of(entry.Report!), item.Fingerprint);
        Assert.Equal(NibrsReportFingerprint.Of(entry.Report!), NibrsReportFingerprint.Of(item.ReadReport()!));
        Assert.Equal("26-000100", item.ReportNumber);
        Assert.Equal(entry.ContributingRecords, item.ContributingRecordList);
        Assert.Equal((Agency, submission.Id), (item.AgencyId, item.SubmissionId));
    }

    [Fact]
    public void A_replacement_names_the_accepted_keys_and_its_d_line_comes_first()
    {
        var submission = Preparing();

        var item = submission.AddItem(Replacement(delete: 1, first: 2, last: 5));

        Assert.Equal(("TX0000000", "26-000100", new DateOnly(2026, 11, 15), 1), (item.DeleteOri, item.DeleteNumber, item.DeleteDate, item.DeleteLine));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(Replacement(delete: 6, first: 2, last: 5)));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(Replacement(1, 2, 5) with { DeleteKeys = null }));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(Replacement(1, 2, 5) with { DeleteLine = null }));
    }

    [Fact]
    public void A_delete_carries_keys_and_one_d_line_and_no_report()
    {
        var item = Preparing().AddItem(Deletion(3));

        Assert.Equal((NibrsReportType.GroupBArrest, (int?)3, (int?)null, (string?)null), (item.ReportType, item.DeleteLine, item.FirstLine, item.Projection));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(Deletion(3) with { Report = Report() }));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(Deletion(3) with { FirstLine = 4, LastLine = 4 }));
    }

    [Fact]
    public void A_held_report_has_no_line_and_keeps_its_reasons_and_twenty_rules_with_the_count()
    {
        var rules = Enumerable.Range(1, 25).Select(n => (100 + n).ToString()).Append("T-840").ToArray();

        var item = Preparing().AddItem(HeldReport(rules));

        Assert.True(item.Held);
        Assert.Equal("The NIBRS check finds errors in this report.", item.HoldReasons);
        Assert.Equal(26, item.HeldRuleCount);
        Assert.Equal(rules.Take(20), item.HeldRuleList);
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(HeldReport("101") with { FirstLine = 1, LastLine = 1 }));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(NewReport(1, 1) with { HeldRules = ["101"] }));
    }

    [Fact]
    public void A_report_appears_once_the_zero_report_once_and_items_are_added_only_while_preparing()
    {
        var submission = Preparing(zeroReport: true);
        var source = Guid.NewGuid();
        submission.AddItem(NewReport(1, 4, source));
        Assert.Throws<ArgumentException>(() => submission.AddItem(NewReport(5, 8, source)));

        var zero = submission.AddItem(new NibrsSubmissionEntry { Action = NibrsSubmissionAction.ZeroReport, FirstLine = 5, LastLine = 5 });
        Assert.Null(zero.SourceKind);
        Assert.Throws<ArgumentException>(() => submission.AddItem(new NibrsSubmissionEntry { Action = NibrsSubmissionAction.ZeroReport, FirstLine = 6, LastLine = 6 }));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(new NibrsSubmissionEntry
        {
            Action = NibrsSubmissionAction.ZeroReport, SourceKind = NibrsReportSourceKind.Incident, SourceId = Guid.NewGuid(), FirstLine = 1, LastLine = 1,
        }));

        submission.MarkPrepared(File(5), Now);
        Assert.Equal("nibrs.submission.wrong-status", Assert.Throws<DomainException>(() => submission.AddItem(NewReport(6, 6))).Code);
    }

    [Fact]
    public void A_written_report_needs_its_report_and_lines_and_contributing_records_are_arrests_and_citations()
    {
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(NewReport(1, 1) with { Report = null }));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(NewReport(1, 1) with { FirstLine = null }));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(NewReport(3, 2)));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(NewReport(1, 1) with { SourceKind = NibrsReportSourceKind.Arrest }));
        Assert.Throws<ArgumentException>(() => Preparing().AddItem(NewReport(1, 1) with
        {
            ContributingRecords = [new NibrsContributingRecord(NibrsReportSourceKind.Incident, Guid.NewGuid())],
        }));
        // A held report the preparation never built is listed with its reasons alone.
        Assert.Null(Preparing().AddItem(HeldReport("101") with { Report = null }).Projection);
    }

    // ---- Prepared, failed, discarded ----

    [Fact]
    public void Prepared_stores_the_file_counts_the_items_and_raises_an_event()
    {
        var submission = Preparing();
        submission.AddItem(Replacement(1, 2, 5));
        submission.AddItem(NewReport(6, 9));
        submission.AddItem(Deletion(10));
        submission.AddItem(HeldReport("101"));
        var content = File(10);

        var file = submission.MarkPrepared(content, Now);

        Assert.NotNull(file);
        Assert.Equal((NibrsSubmissionStatus.Prepared, Now, 10), (submission.Status, submission.PreparedAtUtc, submission.FileLineCount));
        Assert.Equal(file.Sha256, submission.FileSha256);
        Assert.Equal((content.FileName, content.Content.Length, 10, submission.Id, Agency), (file.FileName, file.Length, file.LineCount, file.SubmissionId, file.AgencyId));
        Assert.Equal((1, 1, 1, 1), (submission.NewReportCount, submission.ReplacementCount, submission.DeleteCount, submission.HeldCount));
        var prepared = Assert.IsType<NibrsSubmissionPreparedDomainEvent>(submission.DomainEvents.Last());
        Assert.Equal((1, 1, 1, 1, 10), (prepared.NewReports, prepared.Replacements, prepared.Deletes, prepared.Held, prepared.LineCount));
    }

    [Fact]
    public void Prepared_refuses_lines_that_overlap_or_lie_outside_the_file_and_a_file_that_does_not_fit_the_items()
    {
        var overlap = Preparing();
        overlap.AddItem(NewReport(1, 4));
        overlap.AddItem(Deletion(4));
        Assert.Throws<ArgumentException>(() => overlap.MarkPrepared(File(5), Now));

        var outside = Preparing();
        outside.AddItem(NewReport(1, 4));
        Assert.Throws<ArgumentException>(() => outside.MarkPrepared(File(3), Now));
        Assert.Throws<ArgumentException>(() => outside.MarkPrepared(null, Now));

        var allHeld = Preparing();
        allHeld.AddItem(HeldReport("101"));
        Assert.Throws<ArgumentException>(() => allHeld.MarkPrepared(File(1), Now));
        Assert.Null(allHeld.MarkPrepared(null, Now));
        Assert.False(allHeld.HasFile);
        Assert.Equal("nibrs.submission.no-file", Assert.Throws<DomainException>(() => allHeld.RecordFileDownloaded(Now)).Code);
        Assert.Equal("nibrs.submission.nothing-to-send", Assert.Throws<DomainException>(() => allHeld.RecordSent(Today, Today, null, Clerk, Now)).Code);
    }

    [Theory]
    [InlineData("../x.txt")]
    [InlineData("a\\b.txt")]
    [InlineData("eds\r\nSet-Cookie: x.txt")]
    [InlineData("say \"hi\".txt")]
    public void A_file_name_names_no_folder_and_carries_no_quote_or_control_character(string name)
    {
        var submission = Preparing();
        submission.AddItem(NewReport(1, 1));
        Assert.Equal("nibrs.submission.file-name", Assert.Throws<DomainException>(() =>
            submission.MarkPrepared(new NibrsSubmissionFileContent(name, [1], 1), Now)).Code);
    }

    [Fact]
    public void Only_a_file_with_a_group_a_report_keeps_the_long_administrative_segment()
    {
        // Group B reports and a zero report carry no Level 1, so such a file binds nothing to 0088 (D8).
        var groupB = Preparing(cargoTheft: true, zeroReport: true);
        groupB.AddItem(Deletion(1));
        groupB.AddItem(new NibrsSubmissionEntry { Action = NibrsSubmissionAction.ZeroReport, FirstLine = 2, LastLine = 2 });
        groupB.MarkPrepared(File(2), Now);
        Assert.False(groupB.ReportsCargoTheft);

        var groupA = Preparing(cargoTheft: true);
        groupA.AddItem(NewReport(1, 4));
        groupA.AddItem(HeldReport("101"));
        groupA.MarkPrepared(File(4), Now);
        Assert.True(groupA.ReportsCargoTheft);
    }

    [Fact]
    public void A_failed_build_keeps_a_neutral_reason_drops_its_items_and_is_prepared_again_or_discarded()
    {
        var submission = Preparing();
        submission.AddItem(NewReport(1, 4));

        submission.MarkFailed(new string('x', 600), Now);

        Assert.Equal(NibrsSubmissionStatus.Failed, submission.Status);
        Assert.Equal(NibrsSubmission.FailureReasonMaxLength, submission.FailureReason!.Length);
        Assert.Empty(submission.Items);
        Assert.IsType<NibrsSubmissionFailedDomainEvent>(submission.DomainEvents.Last());

        var other = Guid.NewGuid();
        submission.PrepareAgain(other);
        Assert.Equal((NibrsSubmissionStatus.Preparing, (string?)null, other), (submission.Status, submission.FailureReason, submission.PreparedByUserId));
        submission.MarkFailed("The build stopped.", Now);
        submission.Discard(Clerk, confirmedNotUploaded: false, Now);
        Assert.Equal((NibrsSubmissionStatus.Discarded, Now, Clerk), (submission.Status, submission.DiscardedAtUtc, submission.DiscardedByUserId));
    }

    [Fact]
    public void A_restarted_preparation_starts_again_from_nothing()
    {
        var submission = Preparing();
        submission.AddItem(NewReport(1, 4));

        submission.RestartPreparation();

        Assert.Empty(submission.Items);
        Assert.Equal(NibrsSubmissionStatus.Preparing, submission.Status);
    }

    [Fact]
    public void A_prepared_submission_whose_file_was_downloaded_is_discarded_only_when_confirmed_not_uploaded()
    {
        var submission = Preparing();
        submission.AddItem(NewReport(1, 4));
        submission.MarkPrepared(File(4), Now);

        Assert.True(submission.RecordFileDownloaded(Now));
        Assert.False(submission.RecordFileDownloaded(Now.AddHours(1)));
        Assert.Equal(Now, submission.FileDownloadedAtUtc);
        Assert.Equal("nibrs.submission.unsent-file-downloaded",
            Assert.Throws<DomainException>(() => submission.Discard(Clerk, confirmedNotUploaded: false, Now)).Code);

        submission.Discard(Clerk, confirmedNotUploaded: true, Now);

        var discarded = Assert.IsType<NibrsSubmissionDiscardedDomainEvent>(submission.DomainEvents.Last());
        Assert.True(discarded.FileWasDownloaded);
        Assert.Equal("nibrs.submission.wrong-status", Assert.Throws<DomainException>(() => submission.RecordFileDownloaded(Now)).Code);
    }

    [Fact]
    public void A_prepared_submission_never_downloaded_is_discarded_without_confirmation_but_a_sent_one_never()
    {
        var submission = Preparing();
        submission.AddItem(NewReport(1, 4));
        submission.MarkPrepared(File(4), Now);
        submission.Discard(Clerk, confirmedNotUploaded: false, Now);
        Assert.Equal(NibrsSubmissionStatus.Discarded, submission.Status);

        var (sent, _, _) = Sent();
        Assert.Equal("nibrs.submission.wrong-status", Assert.Throws<DomainException>(() => sent.Discard(Clerk, true, Now)).Code);
    }

    // ---- Sent and withdrawn ----

    [Fact]
    public void Sent_records_the_date_and_reference_and_every_written_item_waits_for_its_outcome()
    {
        var submission = Preparing();
        var written = submission.AddItem(NewReport(1, 4));
        var held = submission.AddItem(HeldReport("101"));
        submission.MarkPrepared(File(4), Now);

        submission.RecordSent(Today, Today, " DPS-77 ", Clerk, Now);

        Assert.Equal((NibrsSubmissionStatus.Sent, (DateOnly?)Today, "DPS-77", (Guid?)Clerk),
            (submission.Status, submission.SentOn, submission.StateReference, submission.SentByUserId));
        Assert.Equal((NibrsSubmissionOutcome.Pending, NibrsSubmissionOutcome.None), (written.Outcome, held.Outcome));
        Assert.Equal(1, submission.PendingCount);
        var sent = Assert.IsType<NibrsSubmissionSentDomainEvent>(submission.DomainEvents.Last());
        Assert.Equal((1, "DPS-77"), (sent.Items, sent.StateReference));
    }

    [Fact]
    public void Sent_is_refused_for_a_future_date_a_date_before_the_month_a_long_reference_or_twice()
    {
        NibrsSubmission Prepared()
        {
            var s = Preparing();
            s.AddItem(NewReport(1, 4));
            s.MarkPrepared(File(4), Now);
            return s;
        }

        Assert.Equal("nibrs.submission.sent-future", Assert.Throws<DomainException>(() => Prepared().RecordSent(Today.AddDays(1), Today, null, Clerk, Now)).Code);
        Assert.Equal("nibrs.submission.sent-before-month", Assert.Throws<DomainException>(() => Prepared().RecordSent(new DateOnly(2026, 10, 31), Today, null, Clerk, Now)).Code);
        // Prepared on 8 December (15:00 UTC): not sent on 1 November, nor on the 7th anywhere; the 8th is fine.
        Assert.Equal("nibrs.submission.sent-before-prepared", Assert.Throws<DomainException>(() => Prepared().RecordSent(new DateOnly(2026, 11, 1), Today, null, Clerk, Now)).Code);
        Assert.Equal("nibrs.submission.sent-before-prepared", Assert.Throws<DomainException>(() => Prepared().RecordSent(Today.AddDays(-1), Today, null, Clerk, Now)).Code);
        Assert.Equal("nibrs.submission.reference-too-long", Assert.Throws<DomainException>(() => Prepared().RecordSent(Today, Today, new string('R', 51), Clerk, Now)).Code);
        var (sent, _, _) = Sent();
        Assert.Equal("nibrs.submission.wrong-status", Assert.Throws<DomainException>(() => sent.RecordSent(Today, Today, null, Clerk, Now)).Code);
        Assert.Equal("nibrs.submission.wrong-status", Assert.Throws<DomainException>(() => Preparing().RecordSent(Today, Today, null, Clerk, Now)).Code);
    }

    [Fact]
    public void A_sent_submission_with_no_answer_is_withdrawn_and_its_reports_are_due_again()
    {
        var (submission, report, delete) = Sent();

        submission.Withdraw(Clerk, Now);

        Assert.Equal((NibrsSubmissionStatus.Withdrawn, (DateTime?)Now, (Guid?)Clerk), (submission.Status, submission.WithdrawnAtUtc, submission.WithdrawnByUserId));
        Assert.All(new[] { report, delete }, i => Assert.Equal(NibrsSubmissionOutcome.Withdrawn, i.Outcome));
        Assert.Equal(2, Assert.IsType<NibrsSubmissionWithdrawnDomainEvent>(Assert.Single(submission.DomainEvents)).Items);
        Assert.Equal("nibrs.submission.wrong-status", Assert.Throws<DomainException>(() => submission.Withdraw(Clerk, Now)).Code);
        Assert.True(submission.RecordFileDownloaded(Now));
    }

    [Fact]
    public void A_submission_the_state_answered_is_not_withdrawn()
    {
        // An outcome the clerk recorded by hand alone does not stop it (D16); one recorded on a report state does.
        var (byHand, handReport, _) = Sent();
        byHand.RecordOutcome(handReport.Id, NibrsSubmissionOutcome.Rejected, null, Now);
        byHand.Withdraw(Clerk, Now);
        Assert.Equal((NibrsSubmissionOutcome.Withdrawn, NibrsSubmissionStatus.Withdrawn), (handReport.Outcome, byHand.Status));

        var (afterOutcome, report, _) = Sent();
        afterOutcome.RecordOutcome(report.Id, NibrsSubmissionOutcome.Accepted, null, Now);
        afterOutcome.MarkReportStateUpdated(report.Id, Now);
        Assert.Equal("nibrs.submission.has-outcomes", Assert.Throws<DomainException>(() => afterOutcome.Withdraw(Clerk, Now)).Code);

        var (afterResponse, _, _) = Sent();
        afterResponse.RecordResponse(File(1), NibrsSubmissionResponseKind.WarningDataSet, false, 0, 1, Clerk, Now);
        Assert.Equal("nibrs.submission.has-outcomes", Assert.Throws<DomainException>(() => afterResponse.Withdraw(Clerk, Now)).Code);
    }

    // ---- Outcomes, responses and closing ----

    [Fact]
    public void Outcomes_count_and_the_submission_closes_once_every_written_item_has_one()
    {
        var (submission, report, delete) = Sent();
        var response = submission.RecordResponse(File(2), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);

        Assert.True(submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, response, Now));
        Assert.Equal(NibrsSubmissionStatus.Sent, submission.Status);
        Assert.True(submission.RecordOutcome(delete.Id, NibrsSubmissionOutcome.AcceptedWithWarnings, null, Now));

        Assert.Equal((NibrsSubmissionStatus.Closed, (DateTime?)Now), (submission.Status, submission.ClosedAtUtc));
        Assert.Equal((0, 1, 1, 0), (submission.AcceptedCount, submission.AcceptedWithWarningsCount, submission.RejectedCount, submission.PendingCount));
        Assert.Equal((NibrsOutcomeSource.Response, (Guid?)response.Id), (report.OutcomeSource, report.OutcomeResponseId));
        var outcome = submission.DomainEvents.OfType<NibrsSubmissionItemOutcomeDomainEvent>().First();
        Assert.Equal((report.Id, NibrsSubmissionOutcome.Pending, NibrsSubmissionOutcome.Rejected, (long?)100),
            (outcome.ItemId, outcome.PreviousOutcome, outcome.Outcome, outcome.SourceRecordNumber));
        var closed = Assert.IsType<NibrsSubmissionClosedDomainEvent>(submission.DomainEvents.Last());
        Assert.Equal((0, 1, 1), (closed.Accepted, closed.AcceptedWithWarnings, closed.Rejected));
    }

    [Fact]
    public void The_same_outcome_again_changes_nothing_and_a_rejection_is_not_turned_into_an_acceptance()
    {
        var (submission, report, _) = Sent();
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, null, Now);

        Assert.False(submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, null, Now));
        Assert.Equal("nibrs.submission.outcome-recorded", Assert.Throws<DomainException>(() =>
            submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Accepted, null, Now)).Code);
    }

    [Fact]
    public void An_error_after_the_state_accepted_a_report_rejects_the_item_after_acceptance_and_the_clerk_can_resolve_it()
    {
        var (submission, report, delete) = Sent();
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Accepted, null, Now);
        submission.RecordOutcome(delete.Id, NibrsSubmissionOutcome.Accepted, null, Now);
        Assert.Equal(NibrsSubmissionStatus.Closed, submission.Status);

        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, null, Now);

        Assert.True(report.RejectedAfterAcceptance);
        Assert.Equal(NibrsSubmissionStatus.Closed, submission.Status);
        Assert.Equal((1, 1), (submission.AcceptedCount, submission.RejectedCount));

        submission.ResolveRejection(report.Id, Now);
        Assert.Equal((NibrsSubmissionOutcome.Resolved, true), (report.Outcome, report.RejectedAfterAcceptance));
        Assert.Equal("nibrs.submission.not-rejected", Assert.Throws<DomainException>(() => submission.ResolveRejection(delete.Id, Now)).Code);
    }

    [Fact]
    public void Outcomes_are_refused_for_a_held_or_unknown_item_an_unsent_submission_and_a_wrong_source()
    {
        var submission = Preparing();
        submission.AddItem(NewReport(1, 4));
        var held = submission.AddItem(HeldReport("101"));
        submission.MarkPrepared(File(4), Now);
        Assert.Equal("nibrs.submission.wrong-status", Assert.Throws<DomainException>(() =>
            submission.RecordOutcome(held.Id, NibrsSubmissionOutcome.Accepted, null, Now)).Code);
        submission.RecordSent(Today, Today, null, Clerk, Now);

        Assert.Equal("nibrs.submission.item-held", Assert.Throws<DomainException>(() =>
            submission.RecordOutcome(held.Id, NibrsSubmissionOutcome.Accepted, null, Now)).Code);
        Assert.Equal("nibrs.submission.item-not-found", Assert.Throws<DomainException>(() =>
            submission.RecordOutcome(Guid.NewGuid(), NibrsSubmissionOutcome.Accepted, null, Now)).Code);
        var item = submission.Items[0];
        // A response of another submission, or one removed, sets nothing.
        var (other, _, _) = Sent();
        Assert.Throws<ArgumentException>(() => submission.RecordOutcome(item.Id, NibrsSubmissionOutcome.Accepted,
            other.RecordResponse(File(1), NibrsSubmissionResponseKind.Other, false, 0, 1, Clerk, Now), Now));
        var removed = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.Other, false, 0, 1, Clerk, Now);
        submission.RemoveResponse(removed, Clerk, Now);
        Assert.Equal("nibrs.submission.response-removed", Assert.Throws<DomainException>(() =>
            submission.RecordOutcome(item.Id, NibrsSubmissionOutcome.Accepted, removed, Now)).Code);
        Assert.Equal("nibrs.submission.response-removed", Assert.Throws<DomainException>(() => NibrsSubmissionResult.Returned(
            submission, removed, item, NibrsSubmissionResultKind.Error, "072", null, null, null, null, null, null, null, Now)).Code);
        Assert.Throws<ArgumentOutOfRangeException>(() => submission.RecordOutcome(item.Id, NibrsSubmissionOutcome.Resolved, null, Now));
        Assert.Equal("nibrs.submission.no-outcome", Assert.Throws<DomainException>(() => submission.MarkReportStateUpdated(item.Id, Now)).Code);
    }

    [Fact]
    public void A_response_is_kept_as_received_and_removing_it_puts_its_outcomes_back_and_opens_a_closed_submission()
    {
        var (submission, report, delete) = Sent();
        var content = File(3);
        var response = submission.RecordResponse(content, NibrsSubmissionResponseKind.ErrorDataSet, true, 2, 1, Clerk, Now);
        Assert.Equal((1, content.Content.Length, 3, submission.Id), (submission.ResponseCount, response.Length, response.LineCount, response.SubmissionId));
        Assert.Equal(64, response.Sha256.Length);
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, response, Now);
        submission.RecordOutcome(delete.Id, NibrsSubmissionOutcome.Accepted, null, Now);
        Assert.Equal(NibrsSubmissionStatus.Closed, submission.Status);

        submission.RemoveResponse(response, Clerk, Now);

        Assert.Equal((NibrsSubmissionStatus.Sent, (DateTime?)null, 0), (submission.Status, submission.ClosedAtUtc, submission.ResponseCount));
        Assert.Equal((NibrsSubmissionOutcome.Pending, (Guid?)null), (report.Outcome, report.OutcomeResponseId));
        Assert.Equal(NibrsSubmissionOutcome.Accepted, delete.Outcome);
        Assert.Equal((DateTime?)Now, response.RemovedAtUtc);
        Assert.Equal(1, Assert.IsType<NibrsSubmissionResponseRemovedDomainEvent>(submission.DomainEvents.Last()).OutcomesReset);
        Assert.Equal("nibrs.submission.response-removed", Assert.Throws<DomainException>(() => submission.RemoveResponse(response, Clerk, Now)).Code);
    }

    [Fact]
    public void Removing_a_response_puts_back_a_rejection_from_it_that_the_clerk_marked_resolved()
    {
        var (submission, report, _) = Sent();
        var response = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, response, Now);
        submission.ResolveRejection(report.Id, Now);
        Assert.Equal((NibrsSubmissionOutcome.Resolved, (Guid?)response.Id), (report.Outcome, report.OutcomeResponseId));

        submission.RemoveResponse(response, Clerk, Now);

        Assert.Equal((NibrsSubmissionOutcome.Pending, (Guid?)null), (report.Outcome, report.OutcomeResponseId));
        Assert.Equal(0, submission.RejectedCount);
    }

    [Fact]
    public void Removing_a_response_that_rejected_an_accepted_report_gives_the_acceptance_back()
    {
        // D15: a later FBI error after the state's acceptance. The rejection never reached the report state, so removing the
        // response it came from (loaded by mistake) gives back the acceptance, even one already recorded on the report.
        var (submission, report, delete) = Sent();
        var eds = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 0, 0, Clerk, Now);
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Accepted, eds, Now);
        submission.RecordOutcome(delete.Id, NibrsSubmissionOutcome.Accepted, null, Now);
        submission.MarkReportStateUpdated(report.Id, Now);
        var later = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now.AddDays(3));
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, later, Now.AddDays(3));
        Assert.Equal((NibrsSubmissionOutcome.Rejected, true, (NibrsSubmissionOutcome?)NibrsSubmissionOutcome.Accepted),
            (report.Outcome, report.RejectedAfterAcceptance, report.PriorOutcome));
        // Responses go latest first: the earlier one is not removed while the later one, which changed what it set, stays.
        Assert.Equal("nibrs.submission.response-not-latest", Assert.Throws<DomainException>(() => submission.RemoveResponse(eds, Clerk, Now)).Code);

        submission.RemoveResponse(later, Clerk, Now.AddDays(4));

        var removed = Assert.IsType<NibrsSubmissionResponseRemovedDomainEvent>(submission.DomainEvents.Last());
        Assert.Equal((0, 1), (removed.OutcomesReset, removed.AcceptancesRestored));
        Assert.Equal((NibrsSubmissionOutcome.Accepted, false, (Guid?)eds.Id, (NibrsSubmissionOutcome?)null),
            (report.Outcome, report.RejectedAfterAcceptance, report.OutcomeResponseId, report.PriorOutcome));
        Assert.Equal((NibrsSubmissionStatus.Closed, 2, 0), (submission.Status, submission.AcceptedCount, submission.RejectedCount));
        // The acceptance stays recorded on the report, so its own response is not removed.
        Assert.Equal("nibrs.submission.response-reached-reports", Assert.Throws<DomainException>(() => submission.RemoveResponse(eds, Clerk, Now)).Code);
    }

    [Fact]
    public void Removing_a_response_whose_acceptance_a_hand_rejection_replaced_drops_it_unless_it_reached_the_report()
    {
        // Not recorded on the report: removing the response drops the acceptance, and the clerk's rejection stands alone.
        var (submission, report, _) = Sent();
        var eds = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Accepted, eds, Now);
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, null, Now);
        submission.RemoveResponse(eds, Clerk, Now);
        Assert.Equal((NibrsSubmissionOutcome.Rejected, false, (NibrsSubmissionOutcome?)null, (Guid?)null),
            (report.Outcome, report.RejectedAfterAcceptance, report.PriorOutcome, report.PriorOutcomeResponseId));

        // Recorded on the report: the response is not removed, so the report state never keeps an acceptance from nothing.
        var (reached, reachedReport, _) = Sent();
        var accepted = reached.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);
        reached.RecordOutcome(reachedReport.Id, NibrsSubmissionOutcome.Accepted, accepted, Now);
        reached.MarkReportStateUpdated(reachedReport.Id, Now);
        reached.RecordOutcome(reachedReport.Id, NibrsSubmissionOutcome.Rejected, null, Now);
        Assert.Equal("nibrs.submission.response-reached-reports", Assert.Throws<DomainException>(() => reached.RemoveResponse(accepted, Clerk, Now)).Code);
    }

    [Fact]
    public void A_response_loaded_twice_keeps_its_outcome_when_the_copy_is_removed()
    {
        // The same error file loaded twice: the second repeats the first's rejection, which the item keeps from the first.
        // Removing latest first takes the copy away and leaves the rejection the first response still makes.
        var (submission, report, _) = Sent();
        var first = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, first, Now);
        var copy = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);
        Assert.False(submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, copy, Now));
        Assert.Equal((1, 2), (first.Sequence, copy.Sequence));

        Assert.Equal("nibrs.submission.response-not-latest", Assert.Throws<DomainException>(() => submission.RemoveResponse(first, Clerk, Now)).Code);
        submission.RemoveResponse(copy, Clerk, Now);

        Assert.Equal((NibrsSubmissionOutcome.Rejected, (Guid?)first.Id, 1), (report.Outcome, report.OutcomeResponseId, submission.ResponseCount));
        // A response loaded after a removal takes the next place.
        Assert.Equal(2, submission.RecordResponse(File(1), NibrsSubmissionResponseKind.WarningDataSet, false, 0, 0, Clerk, Now).Sequence);
    }

    [Fact]
    public void Another_error_on_a_rejection_the_clerk_resolved_changes_nothing()
    {
        var (submission, report, _) = Sent();
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, null, Now);
        submission.ResolveRejection(report.Id, Now);
        var later = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);

        Assert.False(submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Rejected, later, Now));
        Assert.Equal(NibrsSubmissionOutcome.Resolved, report.Outcome);
    }

    [Fact]
    public void A_response_whose_outcome_reached_a_report_state_is_not_removed()
    {
        var (submission, report, _) = Sent();
        var response = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);
        submission.RecordOutcome(report.Id, NibrsSubmissionOutcome.Accepted, response, Now);

        var changes = submission.ItemChanges;

        submission.MarkReportStateUpdated(report.Id, Now);
        submission.MarkReportStateUpdated(report.Id, Now.AddMinutes(1));

        Assert.Equal((DateTime?)Now, report.ReportStateUpdatedAtUtc);
        // An item's change alone moves the submission's row, so its concurrency token guards it (once, not twice).
        Assert.Equal(changes + 1, submission.ItemChanges);
        Assert.Equal("nibrs.submission.response-reached-reports", Assert.Throws<DomainException>(() => submission.RemoveResponse(response, Clerk, Now)).Code);
        Assert.Throws<ArgumentException>(() => Sent().Submission.RemoveResponse(response, Clerk, Now));
    }

    [Fact]
    public void Responses_are_loaded_only_against_a_sent_submission_and_only_an_eds_has_an_ending_record()
    {
        var prepared = Preparing();
        prepared.AddItem(NewReport(1, 4));
        prepared.MarkPrepared(File(4), Now);
        Assert.Equal("nibrs.submission.wrong-status", Assert.Throws<DomainException>(() =>
            prepared.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 0, 0, Clerk, Now)).Code);

        var (sent, _, _) = Sent();
        Assert.Throws<ArgumentException>(() => sent.RecordResponse(File(1), NibrsSubmissionResponseKind.WarningDataSet, true, 0, 0, Clerk, Now));
        Assert.Equal("nibrs.submission.response-empty", Assert.Throws<DomainException>(() =>
            sent.RecordResponse(new NibrsSubmissionFileContent("eds.txt", [], 0), NibrsSubmissionResponseKind.Other, false, 0, 0, Clerk, Now)).Code);
    }

    [Fact]
    public void A_result_line_belongs_to_its_submission_and_keeps_what_the_state_returned_within_its_fields()
    {
        var (submission, report, _) = Sent();
        var response = submission.RecordResponse(File(1), NibrsSubmissionResponseKind.ErrorDataSet, true, 1, 0, Clerk, Now);

        var result = NibrsSubmissionResult.Returned(submission, response, report, NibrsSubmissionResultKind.Error, " 072 ", "1", "6",
            "VALUE-THAT-IS-TOO-LONG", new string('m', 300), 3, "26-000100", 1, Now);

        Assert.Equal(("072", "VALUE-THAT-I", 200, (Guid?)report.Id, (Guid?)response.Id),
            (result.Number, result.ValueInError, result.Message!.Length, result.ItemId, result.ResponseId));
        Assert.Throws<ArgumentException>(() => NibrsSubmissionResult.Returned(Sent().Submission, response, null,
            NibrsSubmissionResultKind.Error, "072", null, null, null, null, null, null, null, Now));
    }

    [Fact]
    public void No_submission_event_carries_a_value_from_a_report()
    {
        // Events hold ids, months, counts, codes and the state's reference: no string property but those.
        var allowed = new HashSet<string>(StringComparer.Ordinal) { "Reason", "StateReference" };
        foreach (var type in typeof(NibrsSubmissionRequestedDomainEvent).Assembly.GetTypes()
                     .Where(t => t.Namespace == typeof(NibrsSubmissionRequestedDomainEvent).Namespace && t.Name.StartsWith("NibrsSubmission", StringComparison.Ordinal)))
        {
            foreach (var property in type.GetProperties().Where(p => p.PropertyType == typeof(string)))
                Assert.Contains(property.Name, allowed);
        }
    }
}
