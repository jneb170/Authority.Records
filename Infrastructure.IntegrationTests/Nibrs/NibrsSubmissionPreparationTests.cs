using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Application.Nibrs.Arrestees;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// A month's NIBRS submission prepared over a seeded agency (roadmap 1.15, PR 4; "What a month's submission carries"): what
/// is due by date (D3), replacements and deletes (D4), each hold (D5, D10, D12, D21), what is left out while at the state
/// (D16) and listed for the clerk to add (D3 (f)), the live re-evaluation of recent accepted reports (D19), the zero report
/// (D20), the file stored with each item's lines (D11, D24), and the format the state profile chooses (D7). Through the
/// preparation as the worker runs it, on SQLite.
/// </summary>
public sealed class NibrsSubmissionPreparationTests : NibrsSubmissionHarness
{
    [Fact]
    public async Task New_reports_are_taken_by_date_from_the_start_month_to_the_month_and_written_in_the_file()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var inMonth = await RobberyAsync(At(Day(10)), "26-M0001");
        var inStartMonth = await RobberyAsync(At(Month.AddMonths(-1).AddDays(4)), "26-S0001");
        var afterMonth = await RobberyAsync(At(MonthEnd.AddDays(5)), "26-A0001");
        var beforeStart = await RobberyAsync(At(Month.AddMonths(-2).AddDays(4)), "26-B0001");
        var voided = await RobberyAsync(At(Day(11)), "26-V0001");
        await Send(new VoidIncidentCommand(voided, "Entered twice."));
        var draft = await CreateIncidentAsync(open: false);

        var submission = await PrepareAsync();

        Assert.Equal(NibrsSubmissionStatus.Prepared, submission.Status);
        Assert.Equal(2, submission.Items.Count);
        foreach (var id in new[] { inMonth, inStartMonth })
        {
            var item = ItemOf(submission, id);
            Assert.Equal(NibrsSubmissionAction.Report, item.Action);
            Assert.False(item.Held, $"{item.HoldReasons} [{item.HeldRules}]");
            Assert.NotNull(item.FirstLine);
            Assert.NotNull(item.Fingerprint);
            Assert.Null(item.DeleteLine);
        }
        Assert.False(Carries(submission, afterMonth));   // dated after the month: due in a later one
        Assert.False(Carries(submission, beforeStart));  // D21
        Assert.False(Carries(submission, voided));
        Assert.False(Carries(submission, draft));

        Assert.Equal(2, submission.NewReportCount);
        Assert.Equal(0, submission.HeldCount);
        Assert.True(submission.HasFile);
        var lines = await FileLinesAsync(submission.Id);
        Assert.Equal(submission.FileLineCount, lines.Length);
        Assert.All(lines, l => Assert.Equal(Ori, l.Substring(16, 9)));
        Assert.Equal(lines.Length, submission.Items.Max(i => i.LastLine));
        Assert.StartsWith("26-M0001", lines[ItemOf(submission, inMonth).FirstLine!.Value - 1].Substring(25).TrimStart());
    }

    /// <summary>
    /// Roadmap 1.20, D29 (PR 4c): a record a court order removed and a restored backup brought back is told to nobody, the state
    /// included, while it waits for somebody to deal with it.
    /// </summary>
    [Fact]
    public async Task A_record_held_for_a_court_order_is_neither_due_nor_sent()
    {
        await SetUpAgencyAsync(startMonth: Month);
        var incident = await RobberyAsync(At(Day(10)), "26-M0001");
        var changed = await RobberyAsync(At(Day(11)), "26-C0001");
        await AcceptIncidentAsync(changed);
        await SetVictimAgeAsync(changed, "44");
        var arrest = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-0012");
        var before = await PrepareAsync();
        Assert.All([incident, changed, arrest], id => Assert.True(Carries(before, id)));
        await DiscardAsync(before.Id);
        var dueBefore = await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month));
        Assert.Equal((1, 1), (dueBefore.NewGroupA, dueBefore.NewGroupB));

        await HoldForCourtOrderAsync(RestrictableRecordTypes.Incident, incident);
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Incident, changed);
        await HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, arrest);

        var due = await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month));
        Assert.Equal((0, 0, 0), (due.NewGroupA, due.NewGroupB, due.Changed));
        var submission = await PrepareAsync();
        Assert.Empty(submission.Items);
    }

    [Fact]
    public async Task Group_B_reports_are_taken_in_their_window_and_Group_A_reports_whatever_their_age()
    {
        var old = new DateOnly(DateTime.UtcNow.Year - 3, 6, 10); // before the previous calendar year
        await SetUpAgencyAsync(startMonth: old.AddMonths(-1));
        var arrest = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-0012");
        var oldArrest = await DisorderlyConductArrestAsync(old.ToDateTime(new TimeOnly(10, 0)), "AR-23-0001",
            await CreateNameAsync("Okafor", "Ben", new DateTime(1985, 3, 3)));
        var oldRobbery = await RobberyAsync(At(old), "23-H0001");

        var submission = await PrepareAsync();

        var groupB = ItemOf(submission, arrest);
        Assert.Equal((NibrsReportSourceKind.Arrest, NibrsReportType.GroupBArrest, NibrsSubmissionAction.Report),
            (groupB.SourceKind!.Value, groupB.ReportType!.Value, groupB.Action));
        Assert.False(groupB.Held, groupB.HoldReasons);
        var lines = await FileLinesAsync(submission.Id);
        Assert.Equal("7A", lines[groupB.FirstLine!.Value - 1].Substring(4, 2));

        // D3 (b): an arrest dated before the previous calendar year is not classified, so not taken; D3 (a) has no window.
        Assert.False(Carries(submission, oldArrest));
        Assert.Equal(NibrsSubmissionAction.Report, ItemOf(submission, oldRobbery).Action);
        Assert.False(ItemOf(submission, oldRobbery).Held);
    }

    [Fact]
    public async Task A_changed_report_is_replaced_and_a_voided_one_deleted_with_the_keys_the_state_accepted()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var changed = await RobberyAsync(At(Day(5)), "26-C0001");
        var voided = await RobberyAsync(At(Day(6)), "26-D0001");
        var arrest = await DisorderlyConductArrestAsync(Day(7).ToDateTime(new TimeOnly(10, 0)), "AR-26-0007");
        await AcceptIncidentAsync(changed);
        await AcceptIncidentAsync(voided);
        await AcceptArrestAsync(arrest);

        await SetVictimAgeAsync(changed, "41");
        await Send(new VoidIncidentCommand(voided, "Entered twice."));
        await Send(new Modules.Records.Application.Nibrs.Arrestees.UpdateArrestNibrsCommand(arrest, new NibrsArresteeDetails
        {
            TypeOfArrest = "O", ArrestOffenseCode = "90C", ArmedWith = [new NibrsWeapon("01")], Age = "37", Sex = "M", Race = "W",
        }));

        var submission = await PrepareAsync();
        var lines = await FileLinesAsync(submission.Id);

        // D4: the D with the accepted ORI, DE 2 and DE 3, then the whole report, in one file.
        var replacement = ItemOf(submission, changed);
        Assert.Equal(NibrsSubmissionAction.Replace, replacement.Action);
        Assert.False(replacement.Held, replacement.HoldReasons);
        Assert.Equal((Ori, "26-C0001", Day(5)), (replacement.DeleteOri, replacement.DeleteNumber, replacement.DeleteDate));
        Assert.Equal(replacement.DeleteLine + 1, replacement.FirstLine);
        Assert.Equal("1D", lines[replacement.DeleteLine!.Value - 1].Substring(4, 2));
        Assert.Equal("1I", lines[replacement.FirstLine!.Value - 1].Substring(4, 2));
        Assert.NotNull(replacement.Projection);

        // A delete alone: its D line, no report.
        var delete = ItemOf(submission, voided);
        Assert.Equal(NibrsSubmissionAction.Delete, delete.Action);
        Assert.False(delete.Held, delete.HoldReasons);
        Assert.Null(delete.FirstLine);
        Assert.Null(delete.Projection);
        Assert.Equal("1D", lines[delete.DeleteLine!.Value - 1].Substring(4, 2));

        // A Group B replacement: a Level 7 D (DE 40 blank, so the whole transaction goes), then A.
        var groupB = ItemOf(submission, arrest);
        Assert.Equal(NibrsSubmissionAction.Replace, groupB.Action);
        Assert.Equal("7D", lines[groupB.DeleteLine!.Value - 1].Substring(4, 2));
        Assert.Equal("7A", lines[groupB.FirstLine!.Value - 1].Substring(4, 2));

        Assert.Equal((0, 2, 1, 0), (submission.NewReportCount, submission.ReplacementCount, submission.DeleteCount, submission.HeldCount));
    }

    [Fact]
    public async Task A_report_with_errors_is_held_while_the_agency_holds_them_and_written_when_it_does_not()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), holdErrors: true);
        var faulty = await RobberyAsync(At(Day(8)), "26-E0001", victim: Victim("40") with { Injuries = [] }); // DE 33 missing

        var held = await PrepareAsync();
        var item = ItemOf(held, faulty);
        Assert.True(item.Held);
        Assert.Contains("NIBRS check finds", item.HoldReasons);
        Assert.NotEmpty(item.HeldRuleList);
        Assert.Null(item.FirstLine);
        Assert.Null(item.Projection);
        Assert.False(held.HasFile);
        Assert.Equal(1, held.HeldCount);

        await DiscardAsync(held.Id);
        await SetAsync(ConfigurationKeys.NibrsHoldReportsWithErrors, NibrsSettings.No);
        var sent = await PrepareAsync();
        Assert.False(ItemOf(sent, faulty).Held, ItemOf(sent, faulty).HoldReasons);
        Assert.NotNull(ItemOf(sent, faulty).FirstLine);
    }

    [Fact]
    public async Task An_incident_awaiting_approval_is_held_and_a_report_the_writer_refuses_is_held_whatever_the_setting()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), holdErrors: false);
        var awaiting = await RobberyAsync(At(Day(9)), "26-R0001");
        await using (var db = CreateDb())
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == awaiting);
            db.Entry(incident).Property(nameof(Incident.ReviewStatus)).CurrentValue = ReviewStatuses.Pending;
            await db.SaveChangesAsync();
        }
        var tooLong = await RobberyAsync(At(Day(10)), "26-H000000001"); // DE 2 over 12 characters (RMS-001)

        var submission = await PrepareAsync();

        var review = ItemOf(submission, awaiting);
        Assert.True(review.Held);
        Assert.Equal(NibrsHoldReasons.AwaitsApproval, review.HoldReasons);
        Assert.Empty(review.HeldRuleList);

        var refused = ItemOf(submission, tooLong);
        Assert.True(refused.Held);
        Assert.Contains("RMS-001", refused.HeldRuleList);
        Assert.Null(refused.FirstLine);
        Assert.False(submission.HasFile);
    }

    [Fact]
    public async Task A_replacement_now_dated_after_the_month_and_a_delete_under_an_earlier_ori_are_held()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var moved = await RobberyAsync(At(Day(12)), "26-L0001");
        var underOldOri = await RobberyAsync(At(Day(13)), "26-O0001");
        await AcceptIncidentAsync(moved);
        await AcceptIncidentAsync(underOldOri);
        await MoveIncidentAsync(moved, At(MonthEnd.AddDays(3)));
        await Send(new VoidIncidentCommand(underOldOri, "Referred to the sheriff."));
        await SetAsync(ConfigurationKeys.AgencyOri, "TX0000001");

        var submission = await PrepareAsync(ori: "TX0000001");

        // Both halves or neither (D4): the state keeps the accepted version until the report can be written.
        var replacement = ItemOf(submission, moved);
        Assert.Equal(NibrsSubmissionAction.Replace, replacement.Action);
        Assert.True(replacement.Held);
        Assert.Contains("170", replacement.HeldRuleList);
        Assert.Null(replacement.DeleteLine);

        var delete = ItemOf(submission, underOldOri);
        Assert.Equal(NibrsSubmissionAction.Delete, delete.Action);
        Assert.True(delete.Held);
        Assert.Contains("Administrative: The ORI changed", delete.HoldReasons); // the writer's refusal, held with its segment
    }

    [Fact]
    public async Task A_change_to_a_report_dated_before_the_start_month_is_listed_not_sent()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var early = await RobberyAsync(At(Month.AddMonths(-3).AddDays(9)), "26-X0001");
        await AcceptIncidentAsync(early);
        await SetVictimAgeAsync(early, "41");

        var submission = await PrepareAsync();

        var item = ItemOf(submission, early);
        Assert.Equal(NibrsSubmissionAction.Replace, item.Action);
        Assert.True(item.Held);
        Assert.Equal(NibrsHoldReasons.BeforeStartMonth, item.HoldReasons);
        Assert.Empty(item.HeldRuleList);
    }

    [Fact]
    public async Task A_report_at_the_state_waits_for_its_outcome_and_a_rejected_unchanged_one_is_listed_until_added()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var first = await RobberyAsync(At(Day(3)), "26-P0001");
        var second = await RobberyAsync(At(Day(4)), "26-P0002");
        var sent = await PrepareAsync();
        Assert.All(sent.Items, i => Assert.False(i.Held, i.HoldReasons));
        await RecordSentAsync(sent.Id);

        // D16: while the state has not answered, neither is prepared again.
        var meanwhile = await PrepareAsync();
        Assert.False(Carries(meanwhile, first));
        Assert.False(Carries(meanwhile, second));
        await DiscardAsync(meanwhile.Id);

        // Rejected and unchanged: listed, not taken, since resending gets the same error.
        await RecordOutcomeAsync(sent.Id, first, NibrsSubmissionOutcome.Rejected);
        await RecordOutcomeAsync(sent.Id, second, NibrsSubmissionOutcome.Rejected);
        var listed = await PrepareAsync();
        Assert.All(new[] { first, second }, id =>
        {
            Assert.True(ItemOf(listed, id).Held);
            Assert.Equal(NibrsHoldReasons.RejectedUnchanged, ItemOf(listed, id).HoldReasons);
        });
        await DiscardAsync(listed.Id);

        // The clerk adds one: it is sent as it is.
        var added = await PrepareAsync(inputs: new NibrsPreparationInputs([new NibrsReportSource(NibrsReportSourceKind.Incident, first)], null));
        Assert.False(ItemOf(added, first).Held, ItemOf(added, first).HoldReasons);
        Assert.True(ItemOf(added, second).Held);
        await DiscardAsync(added.Id);

        // Corrected since: taken without being added.
        await SetVictimAgeAsync(second, "42");
        var corrected = await PrepareAsync();
        Assert.False(ItemOf(corrected, second).Held, ItemOf(corrected, second).HoldReasons);
        Assert.True(ItemOf(corrected, first).Held);
        await DiscardAsync(corrected.Id);

        // Every rejected item of the earlier submission added back (a file refused for a reason outside the records).
        var all = await PrepareAsync(inputs: new NibrsPreparationInputs([], sent.Id));
        Assert.All(new[] { first, second }, id => Assert.False(ItemOf(all, id).Held, ItemOf(all, id).HoldReasons));
    }

    [Fact]
    public async Task A_referred_incident_deleted_at_the_state_is_listed_and_once_added_is_reported_anew()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var referred = await RobberyAsync(At(Day(14)), "26-F0001");
        await AcceptIncidentAsync(referred);
        await Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, referred, AcceptedOn.AddDays(1)));

        var listed = await PrepareAsync(zeroReport: true);
        var item = ItemOf(listed, referred);
        Assert.Equal(NibrsSubmissionAction.Report, item.Action);
        Assert.True(item.Held);
        Assert.Equal(NibrsHoldReasons.DeletedAtState, item.HoldReasons);
        // The referral is another agency's to report: nothing happened here this month, so the zero report goes.
        Assert.Contains(listed.Items, i => i.Action == NibrsSubmissionAction.ZeroReport);
        await DiscardAsync(listed.Id);

        var added = await PrepareAsync(zeroReport: true,
            inputs: new NibrsPreparationInputs([new NibrsReportSource(NibrsReportSourceKind.Incident, referred)], null));
        var report = ItemOf(added, referred);
        Assert.Equal(NibrsSubmissionAction.Report, report.Action);
        Assert.False(report.Held, report.HoldReasons);
        Assert.Null(report.DeleteLine); // the state holds nothing to delete
        Assert.DoesNotContain(added.Items, i => i.Action == NibrsSubmissionAction.ZeroReport); // added, it is reported here
    }

    [Fact]
    public async Task A_replacement_whose_report_the_state_refused_after_deleting_it_is_sent_again_once_corrected_with_no_delete()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(15)), "26-H0001");
        await AcceptIncidentAsync(robbery);
        await SetVictimAgeAsync(robbery, "41");
        var replaced = await PrepareAsync();
        Assert.Equal(NibrsSubmissionAction.Replace, ItemOf(replaced, robbery).Action);
        await RecordSentAsync(replaced.Id);

        // PR 5's halves: the delete went through, the report was refused, so the state holds nothing and its deletion is recorded.
        await RecordOutcomeAsync(replaced.Id, robbery, NibrsSubmissionOutcome.Rejected);
        await Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, robbery, AcceptedOn.AddDays(1)));

        // Not a referral: listed because the report is the one refused, not because the state deleted it.
        var unchanged = await PrepareAsync();
        Assert.Equal(NibrsSubmissionAction.Report, ItemOf(unchanged, robbery).Action);
        Assert.Equal(NibrsHoldReasons.RejectedUnchanged, ItemOf(unchanged, robbery).HoldReasons);
        await DiscardAsync(unchanged.Id);

        await SetVictimAgeAsync(robbery, "42");
        var corrected = await PrepareAsync();
        var item = ItemOf(corrected, robbery);
        Assert.Equal(NibrsSubmissionAction.Report, item.Action);
        Assert.False(item.Held, item.HoldReasons);
        Assert.Null(item.DeleteLine);
    }

    [Fact]
    public async Task After_a_056_the_states_copy_is_replaced_not_listed_as_rejected()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var arrest = await DisorderlyConductArrestAsync(Day(16).ToDateTime(new TimeOnly(10, 0)), "AR-26-6001");
        var sent = await PrepareAsync();
        var first = ItemOf(sent, arrest);
        Assert.Equal(NibrsSubmissionAction.Report, first.Action);
        await RecordSentAsync(sent.Id);
        await RecordOutcomeAsync(sent.Id, arrest, NibrsSubmissionOutcome.Rejected);

        // 056: the state holds a copy the agency never recorded, recorded now (PR 5's command does this from the item).
        await using (var db = CreateDb())
        {
            var today = (await Modules.Records.Application.Configurations.AgencyNibrsSettings.GetAsync(db, AgencyA, CancellationToken.None))
                .Today(DateTime.UtcNow);
            var keys = (await LoadAsync(sent.Id)).Items.Single(i => i.SourceId == arrest).ReadReport()!.Keys;
            db.NibrsReportStates.Add(new NibrsReportStateFactory().RecordStateCopy(JurisdictionId, AgencyA, NibrsReportSourceKind.Arrest, arrest,
                first.SourceRecordNumber!.Value, keys, today, today, sent.Id, UserA, DateTime.UtcNow));
            await db.SaveChangesAsync();
        }

        // The same report again, but after a delete that clears the state's copy: not the file the state refused.
        var replaced = await PrepareAsync();
        var item = ItemOf(replaced, arrest);
        Assert.Equal(NibrsSubmissionAction.Replace, item.Action);
        Assert.False(item.Held, item.HoldReasons);
        var lines = await FileLinesAsync(replaced.Id);
        Assert.Equal("7D", lines[item.DeleteLine!.Value - 1].Substring(4, 2));
        Assert.Equal("7A", lines[item.FirstLine!.Value - 1].Substring(4, 2));
    }

    [Fact]
    public async Task Accepted_reports_of_the_current_and_previous_year_are_re_evaluated_live_and_older_ones_keep_their_stored_status()
    {
        var old = new DateOnly(DateTime.UtcNow.Year - 3, 6, 10);
        await SetUpAgencyAsync(startMonth: old.AddMonths(-1));
        var recent = await RobberyAsync(At(Day(15)), "26-W0001");
        var older = await RobberyAsync(At(old), "23-W0001");
        await AcceptIncidentAsync(recent);
        await AcceptIncidentAsync(older);

        // Both change, and the tracker misses it (a lost event): their stored status still says accepted.
        await SetVictimAgeAsync(recent, "41");
        await SetVictimAgeAsync(older, "41");
        foreach (var id in new[] { recent, older })
        {
            await using var db = CreateDb();
            var row = await db.NibrsReportStates.SingleAsync(s => s.SourceId == id);
            db.Entry(row).Property(nameof(NibrsReportState.Status)).CurrentValue = NibrsReportStatus.Accepted;
            db.Entry(row).Property(nameof(NibrsReportState.ChangeSummary)).CurrentValue = null;
            await db.SaveChangesAsync();
        }

        var submission = await PrepareAsync();

        Assert.Equal(NibrsSubmissionAction.Replace, ItemOf(submission, recent).Action);
        Assert.Equal(NibrsReportStatus.ChangedSinceAcceptance, (await StoredAsync(NibrsReportSourceKind.Incident, recent))!.Status);
        Assert.False(Carries(submission, older));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, older))!.Status);
    }

    [Fact]
    public async Task A_zero_report_is_written_for_an_empty_month_and_refused_beside_anything_dated_or_recovered_in_it()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-2));

        var empty = await PrepareAsync(zeroReport: true);
        var zero = Assert.Single(empty.Items);
        Assert.Equal(NibrsSubmissionAction.ZeroReport, zero.Action);
        Assert.Equal((1, 1), (zero.FirstLine, zero.LastLine));
        Assert.Equal("0A", Assert.Single(await FileLinesAsync(empty.Id)).Substring(4, 2));
        await DiscardAsync(empty.Id);

        // Due and dated in the month (028): the report is written, the zero report is not.
        var robbery = await RobberyAsync(At(Day(16)), "26-Z0001");
        var busy = await PrepareAsync(zeroReport: true);
        Assert.DoesNotContain(busy.Items, i => i.Action == NibrsSubmissionAction.ZeroReport);
        Assert.False(ItemOf(busy, robbery).Held);
        await DiscardAsync(busy.Id);

        // Accepted already, so nothing is due: the state holds an incident dated in the month.
        await AcceptIncidentAsync(robbery);
        var accepted = await PrepareAsync(zeroReport: true);
        Assert.Empty(accepted.Items);
        Assert.False(accepted.HasFile);
        await DiscardAsync(accepted.Id);

        // An accepted report of an earlier month whose stored projection recovered property in this month (D20, 1.10N;
        // owner ruling 4 on #625): read from the projection, though no report is due.
        await using (var db = CreateDb())
        {
            var row = await db.NibrsReportStates.SingleAsync(s => s.SourceId == robbery);
            var projection = (NibrsIncidentReport)NibrsReportJson.TryRead(row.AcceptedProjection)!;
            var recovered = projection with
            {
                Administrative = projection.Administrative with { IncidentDate = Month.AddMonths(-1).AddDays(2) },
                Property = [new NibrsPropertySegment("5", [new NibrsPropertyDescription("20", 120, Day(20))], null, null, [])],
            };
            db.Entry(row).Property(nameof(NibrsReportState.AcceptedProjection)).CurrentValue = NibrsReportJson.Serialize(recovered);
            db.Entry(row).Property(nameof(NibrsReportState.AcceptedDate)).CurrentValue = Month.AddMonths(-1).AddDays(2);
            await db.SaveChangesAsync();
        }
        Assert.Equal(ZeroReportRefusals.RecoveryInMonth,
            await NibrsDueReports.ZeroReportConflictAtStateAsync(CreateDb(), JurisdictionId, AgencyA, Month, MonthEnd, CancellationToken.None));
        var recoveredIn = await PrepareAsync(zeroReport: true);
        Assert.DoesNotContain(recoveredIn.Items, i => i.Action == NibrsSubmissionAction.ZeroReport);
    }

    [Fact]
    public async Task The_file_format_follows_the_state_profile()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), ori: "OK0000000");
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        var robbery = await RobberyAsync(At(Day(17)), "26-K0001");

        var submission = await PrepareAsync(format: NibrsSubmissionFormat.FbiFlatFile, ori: "OK0000000");

        Assert.Equal(NibrsSubmissionFormat.FbiFlatFile, submission.Format);
        Assert.False(ItemOf(submission, robbery).Held, ItemOf(submission, robbery).HoldReasons);
        Assert.All(await FileLinesAsync(submission.Id), l => Assert.DoesNotContain(l[4], "89"));

        // A submission asked for in another format than the state's now is refused whole, naming no record.
        await DiscardAsync(submission.Id);
        var wrong = await RequestAsync(format: NibrsSubmissionFormat.TexasDpsFlatFile, ori: "OK0000000");
        var refused = await Assert.ThrowsAsync<NibrsPreparationRefusedException>(() => RunPreparationAsync(wrong));
        Assert.Contains("file format", refused.Message);
    }

    [Fact]
    public async Task A_preparation_is_refused_without_a_start_month_or_for_a_month_before_it()
    {
        await Send(new Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration.SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, Ori));
        var unset = await RequestAsync();
        Assert.Contains("NibrsSubmissionStartMonth", (await Assert.ThrowsAsync<NibrsPreparationRefusedException>(() => RunPreparationAsync(unset))).Message);
        Assert.Equal(NibrsSubmissionStatus.Preparing, (await LoadAsync(unset)).Status); // the worker marks it failed

        await SetAsync(ConfigurationKeys.NibrsSubmissionStartMonth, StartMonth(MonthEnd.AddDays(1)));
        Assert.Contains("before the agency's first NIBRS month",
            (await Assert.ThrowsAsync<NibrsPreparationRefusedException>(() => RunPreparationAsync(unset))).Message);
    }

    [Fact]
    public async Task With_no_start_month_no_month_is_past_due_and_the_due_day_is_the_default()
    {
        await Send(new Modules.Records.Application.Configurations.Commands.SetAgencyConfiguration.SetAgencyConfigurationCommand(ConfigurationKeys.AgencyOri, Ori));
        var counts = await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month));
        var next = Month.AddMonths(1);
        Assert.Null(counts.StartMonth);
        Assert.Empty(counts.PastDueMonths);
        Assert.Equal(new DateOnly(next.Year, next.Month, ConfigurationKeys.DefaultNibrsSubmissionDueDay), counts.DueOn);
    }

    [Fact]
    public async Task The_due_counts_name_the_due_day_and_the_months_past_due_with_nothing_sent()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        await SetAsync(ConfigurationKeys.NibrsSubmissionDueDay, "1");
        var robbery = await RobberyAsync(At(Day(3)), "26-P0001");
        var next = Month.AddMonths(1);

        // Both months from the start month were due on the first of the month after them, weeks ago; the month before the
        // start month and the agency's current month are not past due.
        var counts = await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month));
        Assert.Equal(new DateOnly(next.Year, next.Month, 1), counts.DueOn);
        Assert.Contains(StartMonth(Month), counts.PastDueMonths);
        Assert.Contains(StartMonth(Month.AddMonths(-1)), counts.PastDueMonths);
        Assert.DoesNotContain(StartMonth(Month.AddMonths(-2)), counts.PastDueMonths);
        Assert.DoesNotContain(counts.CurrentMonth, counts.PastDueMonths);
        await using (var db = CreateDb())
        {
            var today = (await Modules.Records.Application.Configurations.AgencyNibrsSettings.GetAsync(db, AgencyA, CancellationToken.None))
                .Today(DateTime.UtcNow);
            Assert.Equal(StartMonth(today), counts.CurrentMonth);
        }
        Assert.Equal(counts.PastDueMonths.OrderDescending(StringComparer.Ordinal), counts.PastDueMonths);

        // A prepared submission is not a sent one; once sent, its month is no longer past due, and the other month still is.
        var submission = await PrepareAsync();
        Assert.Contains(StartMonth(Month), (await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month))).PastDueMonths);
        await RecordSentAsync(submission.Id);
        var afterSending = await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month));
        Assert.DoesNotContain(StartMonth(Month), afterSending.PastDueMonths);
        Assert.Contains(StartMonth(Month.AddMonths(-1)), afterSending.PastDueMonths);

        // Answered and closed, it stays sent: its month is not past due again.
        await RecordOutcomeAsync(submission.Id, robbery, NibrsSubmissionOutcome.Accepted);
        Assert.Equal(NibrsSubmissionStatus.Closed, (await LoadAsync(submission.Id)).Status);
        Assert.DoesNotContain(StartMonth(Month), (await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month))).PastDueMonths);

        // A withdrawn submission never reached the state: its month is past due again.
        var zero = await PrepareAsync(zeroReport: true, month: Month.AddMonths(-1));
        await RecordSentAsync(zero.Id);
        Assert.DoesNotContain(StartMonth(Month.AddMonths(-1)), (await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month))).PastDueMonths);
        await using (var db = CreateDb())
        {
            var sent = await db.NibrsSubmissions.SingleAsync(s => s.Id == zero.Id);
            sent.Withdraw(UserA, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        Assert.Contains(StartMonth(Month.AddMonths(-1)), (await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month))).PastDueMonths);

        // The due day is the agency's setting.
        await SetAsync(ConfigurationKeys.NibrsSubmissionDueDay, "15");
        Assert.Equal(new DateOnly(next.Year, next.Month, 15), (await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month))).DueOn);
    }

    [Fact]
    public async Task The_due_counts_count_by_query_only_what_the_caller_may_read()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        await RobberyAsync(At(Day(3)), "26-U0001");                                    // new, in the month
        var sensitive = await RobberyAsync(At(Day(4)), "26-U0005");                    // new, restricted Sensitive
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive });
        await Send(new Modules.Records.Application.Restrictions.RestrictRecordCommand(
            RestrictableRecordTypes.Incident, sensitive, Modules.Records.Application.Restrictions.RestrictionCategories.Sensitive, "Informant."));
        ActWith(null);
        await RobberyAsync(At(Month.AddMonths(-3).AddDays(2)), "26-U0002");            // before the start month
        await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-3001"); // a new Group B report
        var changed = await RobberyAsync(At(Day(5)), "26-U0003");
        var voided = await RobberyAsync(At(Day(6)), "26-U0004");
        await AcceptIncidentAsync(changed);
        await AcceptIncidentAsync(voided);
        await SetVictimAgeAsync(changed, "41");
        await Send(new VoidIncidentCommand(voided, "Entered twice."));

        var counts = await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month));
        Assert.Equal(StartMonth(Month.AddMonths(-1)), counts.StartMonth);
        Assert.Equal((2, 1, 1, 1, 1), (counts.NewGroupA, counts.NewGroupB, counts.Changed, counts.DeletionNeeded, counts.BeforeStartMonth));

        // A reader who may not read arrests is told of no Group B report, as the work queue tells them of none, and one who
        // does not qualify for Sensitive records is not told of the restricted robbery.
        // Another user: the robberies' author keeps a grant to them.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.NibrsReport, Permissions.IncidentRead, Permissions.CitationRead });
        var narrower = await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month));
        Assert.Equal((1, 0, 1, 1, 1), (narrower.NewGroupA, narrower.NewGroupB, narrower.Changed, narrower.DeletionNeeded, narrower.BeforeStartMonth));
        ActWith(null);
        ActAs(UserA, AgencyA);

        // A report awaiting its outcome at the state is not due (D16).
        var submission = await PrepareAsync();
        await RecordSentAsync(submission.Id);
        var afterSending = await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month));
        Assert.Equal((0, 0, 0, 0, 1), (afterSending.NewGroupA, afterSending.NewGroupB, afterSending.Changed, afterSending.DeletionNeeded, afterSending.BeforeStartMonth));
    }

    [Fact]
    public async Task The_month_and_the_start_month_are_the_agencys_days_not_utcs()
    {
        await SetUpAgencyAsync(startMonth: Month);
        // Late on the month's last day in Chicago is the next day in UTC; early on the first day of the next month is too.
        var lastEvening = await RobberyAsync(AtLocal(MonthEnd, new TimeOnly(23, 30)), "26-T0001");
        var nextMorning = await RobberyAsync(AtLocal(MonthEnd.AddDays(1), new TimeOnly(0, 30)), "26-T0002");
        // The evening before the start month is before it; that month's first morning is in it.
        var beforeStart = await RobberyAsync(AtLocal(Month.AddDays(-1), new TimeOnly(23, 30)), "26-T0003");
        var firstMorning = await RobberyAsync(AtLocal(Month, new TimeOnly(0, 30)), "26-T0004");
        // DE 42 is the arrest's own local date, as entered.
        var lateArrest = await DisorderlyConductArrestAsync(MonthEnd.ToDateTime(new TimeOnly(23, 30)), "AR-26-4001");
        var earlyArrest = await DisorderlyConductArrestAsync(MonthEnd.AddDays(1).ToDateTime(new TimeOnly(0, 30)), "AR-26-4002",
            await CreateNameAsync("Lund", "Eva", new DateTime(1979, 2, 2)));

        var counts = await Send(new GetNibrsDueCountsQuery(Month.Year, Month.Month));
        Assert.Equal((2, 1, 1), (counts.NewGroupA, counts.NewGroupB, counts.BeforeStartMonth));

        var submission = await PrepareAsync();
        Assert.True(Carries(submission, lastEvening));
        Assert.True(Carries(submission, firstMorning));
        Assert.True(Carries(submission, lateArrest));
        Assert.False(Carries(submission, nextMorning));
        Assert.False(Carries(submission, beforeStart));
        Assert.False(Carries(submission, earlyArrest));
    }

    [Fact]
    public async Task Approval_holds_a_report_while_the_agency_requires_it_and_never_a_voided_incidents_delete()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var returned = await RobberyAsync(At(Day(3)), "26-J0001");
        var pending = await RobberyAsync(At(Day(4)), "26-J0002");
        var voided = await RobberyAsync(At(Day(5)), "26-J0003");
        await AcceptIncidentAsync(voided);
        await Send(new VoidIncidentCommand(voided, "Entered twice."));
        await SetReviewStatusAsync(returned, ReviewStatuses.Returned);
        await SetReviewStatusAsync(pending, ReviewStatuses.Pending);
        await SetReviewStatusAsync(voided, ReviewStatuses.Reopened);

        // The harness's agency requires no approval: a returned report is no longer waiting for anyone; a pending review is.
        var free = await PrepareAsync();
        Assert.False(ItemOf(free, returned).Held, ItemOf(free, returned).HoldReasons);
        Assert.Equal(NibrsHoldReasons.AwaitsApproval, ItemOf(free, pending).HoldReasons);
        Assert.False(ItemOf(free, voided).Held, ItemOf(free, voided).HoldReasons);
        Assert.Equal(NibrsSubmissionAction.Delete, ItemOf(free, voided).Action);
        await DiscardAsync(free.Id);

        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident);
        var required = await PrepareAsync();
        Assert.Equal(NibrsHoldReasons.AwaitsApproval, ItemOf(required, returned).HoldReasons);
        Assert.Equal(NibrsHoldReasons.AwaitsApproval, ItemOf(required, pending).HoldReasons);
        Assert.False(ItemOf(required, voided).Held, ItemOf(required, voided).HoldReasons); // nobody reviews a voided record
    }

    [Fact]
    public async Task A_report_that_cannot_be_built_is_held_and_one_the_state_holds_unread_or_as_a_standalone_segment_9_is_not_guessed()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var broken = await RobberyAsync(At(Day(6)), "26-K0001");
        var unreadable = await RobberyAsync(At(Day(7)), "26-K0002");
        var standalone = await RobberyAsync(At(Day(8)), "26-K0003");
        foreach (var id in new[] { broken, unreadable, standalone })
            await AcceptIncidentAsync(id);

        await using (var db = CreateDb())
        {
            // A time no date can hold once its offset is added: the build throws. Marked changed by hand, as no event moved it.
            var incident = await db.Incidents.SingleAsync(i => i.Id == broken);
            db.Entry(incident).Property(nameof(Incident.OccurredOn)).CurrentValue = DateTime.MaxValue.AddMinutes(-30);
            db.Entry(incident).Property(nameof(Incident.OccurredOnOffsetMinutes)).CurrentValue = (short)600;
            var row = await db.NibrsReportStates.SingleAsync(s => s.SourceId == broken);
            db.Entry(row).Property(nameof(NibrsReportState.Status)).CurrentValue = NibrsReportStatus.ChangedSinceAcceptance;

            // A projection that can't be read in any version, voided since: a Texas Group A delete can't say what the state holds.
            var noProjection = await db.NibrsReportStates.SingleAsync(s => s.SourceId == unreadable);
            db.Entry(noProjection).Property(nameof(NibrsReportState.AcceptedProjection)).CurrentValue = "{\"Version\":1,\"ReportType\":";

            // Accepted as a standalone Texas Segment 9 (no Level 1 to delete, D12).
            var asSegment9 = await db.NibrsReportStates.SingleAsync(s => s.SourceId == standalone);
            var accepted = (NibrsIncidentReport)NibrsReportJson.TryRead(asSegment9.AcceptedProjection)!;
            db.Entry(asSegment9).Property(nameof(NibrsReportState.AcceptedProjection)).CurrentValue = NibrsReportJson.Serialize(accepted with
            {
                Offenses = [],
                TexasSexualAssault = [new TexasSexualAssaultSegment(1, 1, ["02"], null, null, null)],
            });
            await db.SaveChangesAsync();
        }
        await Send(new VoidIncidentCommand(unreadable, "Entered twice."));
        await SetVictimAgeAsync(standalone, "41");

        var submission = await PrepareAsync(zeroReport: true);

        var notBuilt = ItemOf(submission, broken);
        Assert.Equal(NibrsSubmissionAction.Replace, notBuilt.Action);
        Assert.Equal(NibrsHoldReasons.NotBuilt, notBuilt.HoldReasons);
        Assert.Equal(NibrsHoldReasons.AcceptedUnreadable, ItemOf(submission, unreadable).HoldReasons);
        Assert.Equal(NibrsSubmissionAction.Delete, ItemOf(submission, unreadable).Action);
        Assert.Contains(NibrsSegments.Report + ": The state holds this report as a standalone Texas Segment 9", ItemOf(submission, standalone).HoldReasons);
        Assert.Contains("key the change in DPS's portal", ItemOf(submission, standalone).HoldReasons);
        Assert.Null(ItemOf(submission, standalone).DeleteLine);
        // The unbuilt report's date is unknown, so the month is not known to be empty.
        Assert.DoesNotContain(submission.Items, i => i.Action == NibrsSubmissionAction.ZeroReport);
    }

    [Fact]
    public async Task A_zero_report_is_refused_beside_a_report_awaiting_its_outcome_or_a_group_b_report_the_state_holds()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(9)), "26-I0001");
        var arrest = await DisorderlyConductArrestAsync(Day(9).ToDateTime(new TimeOnly(10, 0)), "AR-26-5001");
        var sent = await PrepareAsync();
        Assert.All(sent.Items, i => Assert.False(i.Held, i.HoldReasons));
        await RecordSentAsync(sent.Id);

        // Both at the state with no answer (D16, a Group B report too): nothing is due, but the month is not empty.
        var waiting = await PrepareAsync(zeroReport: true);
        Assert.False(Carries(waiting, robbery));
        Assert.False(Carries(waiting, arrest));
        Assert.Empty(waiting.Items);
        await DiscardAsync(waiting.Id);

        // The state accepted the arrest only: a Group B report dated in the month (029).
        await RecordOutcomeAsync(sent.Id, robbery, NibrsSubmissionOutcome.Rejected);
        await RecordOutcomeAsync(sent.Id, arrest, NibrsSubmissionOutcome.Rejected);
        await AcceptArrestAsync(arrest);
        await DiscardAsync((await PrepareAsync()).Id); // nothing new: the robbery is listed, rejected and unchanged
        Assert.Equal(ZeroReportRefusals.ArrestInMonth,
            await NibrsDueReports.ZeroReportConflictAtStateAsync(CreateDb(), JurisdictionId, AgencyA, Month, MonthEnd, CancellationToken.None));
    }

    private async Task SetReviewStatusAsync(Guid incidentId, string status)
    {
        await using var db = CreateDb();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);
        db.Entry(incident).Property(nameof(Incident.ReviewStatus)).CurrentValue = status;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_texas_incidents_state_copy_is_held_not_guessed_and_a_report_accepted_under_another_version_is_replaced()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var copied = await RobberyAsync(At(Day(17)), "26-Q0101");
        var older = await RobberyAsync(At(Day(18)), "26-Q0102");
        var sent = await PrepareAsync();
        await RecordSentAsync(sent.Id);
        await RecordOutcomeAsync(sent.Id, copied, NibrsSubmissionOutcome.Rejected);
        await RecordOutcomeAsync(sent.Id, older, NibrsSubmissionOutcome.Accepted);
        await AcceptIncidentAsync(older);

        await using (var db = CreateDb())
        {
            // 056 on the first: the state holds a copy, with keys and no projection, so its shape is not known.
            var today = (await Modules.Records.Application.Configurations.AgencyNibrsSettings.GetAsync(db, AgencyA, CancellationToken.None))
                .Today(DateTime.UtcNow);
            var keys = (await LoadAsync(sent.Id)).Items.Single(i => i.SourceId == copied).ReadReport()!.Keys;
            db.NibrsReportStates.Add(new NibrsReportStateFactory().RecordStateCopy(JurisdictionId, AgencyA, NibrsReportSourceKind.Incident, copied,
                ItemOf(sent, copied).SourceRecordNumber!.Value, keys, today, today, sent.Id, UserA, DateTime.UtcNow));

            // The second accepted under an earlier projection version: unreadable as this version's, its shape the same.
            var row = await db.NibrsReportStates.SingleAsync(s => s.SourceId == older);
            var json = row.AcceptedProjection;
            var at = json.IndexOf("\"Version\":1", StringComparison.Ordinal);
            Assert.Equal(1, at); // the envelope's own version comes first
            db.Entry(row).Property(nameof(NibrsReportState.AcceptedProjection)).CurrentValue = json[..at] + "\"Version\":0" + json[(at + 11)..];
            await db.SaveChangesAsync();
        }
        Assert.Null(NibrsReportJson.TryRead((await StoredAsync(NibrsReportSourceKind.Incident, older))!.AcceptedProjection));
        await SetVictimAgeAsync(older, "41");

        var submission = await PrepareAsync();

        var copy = ItemOf(submission, copied);
        Assert.Equal(NibrsSubmissionAction.Replace, copy.Action);
        Assert.Equal(NibrsHoldReasons.StateCopyShapeUnknown, copy.HoldReasons);
        var replaced = ItemOf(submission, older);
        Assert.Equal(NibrsSubmissionAction.Replace, replaced.Action);
        Assert.False(replaced.Held, replaced.HoldReasons);
        Assert.NotNull(replaced.DeleteLine);
    }

    [Fact]
    public async Task A_withdrawn_submission_leaves_the_earlier_rejection_standing()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(19)), "26-Q0201");
        var first = await PrepareAsync();
        await RecordSentAsync(first.Id);
        await RecordOutcomeAsync(first.Id, robbery, NibrsSubmissionOutcome.Rejected);

        // Added and sent as it is, then withdrawn: the state never received it.
        var again = await PrepareAsync(inputs: new NibrsPreparationInputs([new NibrsReportSource(NibrsReportSourceKind.Incident, robbery)], null));
        Assert.False(ItemOf(again, robbery).Held, ItemOf(again, robbery).HoldReasons);
        await RecordSentAsync(again.Id);
        await using (var db = CreateDb())
        {
            (await db.NibrsSubmissions.SingleAsync(s => s.Id == again.Id)).Withdraw(UserA, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        var next = await PrepareAsync();
        Assert.Equal(NibrsHoldReasons.RejectedUnchanged, ItemOf(next, robbery).HoldReasons);
    }
}
