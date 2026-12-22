using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Nibrs.Arrestees;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// Sending a month's NIBRS submission and recording the state's outcomes by hand (roadmap 1.15 PR 5b, "Sending"; D13 to D16,
/// D23): the file downloaded and audited as an export naming every record it draws from; recorded as sent and withdrawn; each
/// outcome by hand on the report state, a change made between preparing and the answer showing at once (D14); a rejection
/// after acceptance (D15); the state's copy on a 056; and 1.2's manual acceptance and deletion refused while a report waits
/// at the state (D16). Through the MediatR pipeline on SQLite, as a records clerk (<c>nibrs.submit</c>).
/// </summary>
public sealed class NibrsSubmissionSendingTests : NibrsSubmissionHarness
{
    private static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    /// <summary>The agency's date now: for some hours after UTC midnight the agency is still on the day before.</summary>
    private async Task<DateOnly> AgencyTodayAsync()
    {
        await using var db = CreateDb();
        return (await AgencyNibrsSettings.GetAsync(db, AgencyA, CancellationToken.None)).Today(DateTime.UtcNow);
    }

    private async Task<string> FingerprintShownAsync(Guid incidentId) =>
        (await Send(new GetIncidentNibrsQuery(incidentId))).ReportStatus!.CurrentFingerprint!;

    private Task<NibrsSubmissionItemOutcomeDto> OutcomeAsync(
        NibrsSubmission submission, Guid sourceId, NibrsSubmissionOutcome outcome, IReadOnlyList<string>? errors = null, DateOnly? on = null) =>
        Send(new RecordNibrsSubmissionOutcomeCommand(submission.Id, ItemOf(submission, sourceId).Id, outcome, errors, on));

    [Fact]
    public async Task Sent_makes_every_written_report_wait_for_its_outcome_and_withdrawn_makes_them_due_again()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(5)), "26-S0001");
        var submission = await PrepareAsync();
        var today = await AgencyTodayAsync();

        // Restricted access, held by the records clerk: the administrator may not send the agency's file (D23).
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetNibrsSubmissionFileQuery(submission.Id)));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new RecordNibrsSubmissionSentCommand(submission.Id, today)));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new WithdrawNibrsSubmissionCommand(submission.Id)));
        ActInRole(RoleNames.Records);

        // Prepared and not yet sent: 1.2's manual acceptance already waits for the state's answer (D16).
        var fingerprint = await FingerprintShownAsync(robbery);
        Assert.Equal("nibrs.report.pending-at-state", await RefusedAsync(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, robbery, fingerprint, today, null))));

        // The date it was sent: not after today, not before the month, not before it was prepared.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new RecordNibrsSubmissionSentCommand(submission.Id, today.AddDays(1))));
        Assert.Equal("nibrs.submission.sent-before-month", await RefusedAsync(() =>
            Send(new RecordNibrsSubmissionSentCommand(submission.Id, Month.AddDays(-1)))));
        Assert.Equal("nibrs.submission.sent-before-prepared", await RefusedAsync(() =>
            Send(new RecordNibrsSubmissionSentCommand(submission.Id, Month))));

        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, today, " DPS-B-0001 "));
        var sent = await LoadAsync(submission.Id);
        Assert.Equal((NibrsSubmissionStatus.Sent, today, "DPS-B-0001", 1), (sent.Status, sent.SentOn, sent.StateReference, sent.PendingCount));
        Assert.Equal(NibrsSubmissionOutcome.Pending, ItemOf(sent, robbery).Outcome);
        Assert.Equal("nibrs.submission.wrong-status", await RefusedAsync(() => Send(new RecordNibrsSubmissionSentCommand(submission.Id, today))));
        Assert.Equal("nibrs.report.pending-at-state", await RefusedAsync(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, robbery, fingerprint, today, null))));

        // The state never received it: withdrawn, the report is due again and the next preparation takes it.
        await Send(new WithdrawNibrsSubmissionCommand(submission.Id));
        var withdrawn = await LoadAsync(submission.Id);
        Assert.Equal((NibrsSubmissionStatus.Withdrawn, NibrsSubmissionOutcome.Withdrawn), (withdrawn.Status, ItemOf(withdrawn, robbery).Outcome));
        Assert.Equal("nibrs.submission.wrong-status", await RefusedAsync(() => Send(new WithdrawNibrsSubmissionCommand(submission.Id))));
        var next = await PrepareAsync();
        Assert.Equal(NibrsSubmissionAction.Report, ItemOf(next, robbery).Action);
        Assert.False(ItemOf(next, robbery).Held);

        // Another agency's submission is not found.
        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Records);
        Assert.Equal(NibrsSubmissionCommandSupport.NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new WithdrawNibrsSubmissionCommand(next.Id)))).Message);
        Assert.Equal(NibrsSubmissionCommandSupport.NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetNibrsSubmissionFileQuery(next.Id)))).Message);
    }

    [Fact]
    public async Task The_download_is_the_stored_file_audited_as_an_export_naming_every_source_and_contributing_arrest()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), holdErrors: false);
        var person = await CreateNameAsync("Moreno", "Ana", new DateTime(1988, 4, 4));
        var robbery = await RobberyAsync(At(Day(8)), "26-S0101");
        var arrestee = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-S101", person);
        await Send(new LinkArrestToIncidentCommand(arrestee, robbery));
        var groupB = await DisorderlyConductArrestAsync(Day(20).ToDateTime(new TimeOnly(10, 0)), "AR-26-S102");
        // The arrestee's arrest is sensitive: the file still draws on it (D18), and its download is a restricted open.
        ActWith(new HashSet<string> { Permissions.ArrestRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive });
        await Send(new Modules.Records.Application.Restrictions.RestrictRecordCommand(
            RestrictableRecordTypes.Arrest, arrestee, Modules.Records.Application.Restrictions.RestrictionCategories.Sensitive, "Informant."));
        ActWith(null);
        var submission = await PrepareAsync();
        Assert.Contains(ItemOf(submission, robbery).ContributingRecordList, r => r.Id == arrestee);
        Assert.False(ItemOf(submission, groupB).Held, ItemOf(submission, groupB).HoldReasons);
        ActInRole(RoleNames.Records);

        var file = await Send(new GetNibrsSubmissionFileQuery(submission.Id));
        Assert.True(file.FirstDownload);
        Assert.Equal(await FileLinesAsync(submission.Id), Encoding.ASCII.GetString(file.Content).Split("\r\n", StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal((submission.FileSha256, submission.FileLineCount), (file.Sha256, file.LineCount));
        var downloaded = (await LoadAsync(submission.Id)).FileDownloadedAtUtc;
        Assert.NotNull(downloaded);

        // A second download is a second export, and keeps the first download's time (D17).
        Assert.False((await Send(new GetNibrsSubmissionFileQuery(submission.Id))).FirstDownload);
        Assert.Equal(downloaded, (await LoadAsync(submission.Id)).FileDownloadedAtUtc);

        await using var db = CreateDb();
        var exports = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Category == nameof(AuditKind.Export) && a.RequestName == nameof(GetNibrsSubmissionFileQuery)
                        && a.EventType != IRestrictedRecordAccessLog.Opened)
            .ToListAsync();
        Assert.Equal(2, exports.Count);
        Assert.All(exports, e => Assert.Equal(AuditOutcomes.Succeeded, e.Outcome));
        var first = exports.MinBy(e => e.OccurredOnUtc)!;
        var named = await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(x => x.AuditEntryId == first.Id).ToListAsync();
        Assert.Contains(named, x => x.RecordType == AuditSubjects.NibrsSubmission && x.RecordId == submission.Id);
        Assert.Contains(named, x => x.RecordType == AuditSubjects.Incident && x.RecordId == robbery && x.RecordNumber == ItemOf(submission, robbery).SourceRecordNumber);
        Assert.Contains(named, x => x.RecordType == AuditSubjects.Arrest && x.RecordId == arrestee);
        Assert.Contains(named, x => x.RecordType == AuditSubjects.Arrest && x.RecordId == groupB);
        Assert.Equal(4, named.Count);
        // The file's text never reaches the trail.
        Assert.DoesNotContain(Ori, first.Payload);

        // Each download opened the sensitive arrest: a restricted-open row of its own names it (roadmap 1.3, D22; D23).
        var opened = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EventType == IRestrictedRecordAccessLog.Opened && a.RequestName == nameof(GetNibrsSubmissionFileQuery))
            .ToListAsync();
        Assert.Equal(2, opened.Count);
        Assert.All(opened, o => Assert.Equal((nameof(AuditKind.Export), arrestee), (o.Category, o.AggregateId)));
    }

    [Fact]
    public async Task An_acceptance_by_hand_records_the_report_as_sent_so_a_change_made_since_shows_at_once()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(6)), "26-S0201");
        var submission = await PrepareAsync();
        ActInRole(RoleNames.Records);
        var today = await AgencyTodayAsync();
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, today, "DPS-B-0002"));

        // Changed after preparing, before the state's answer: what the state holds is what was sent.
        ActWith(null);
        await SetVictimAgeAsync(robbery, "41");
        ActInRole(RoleNames.Records);

        // The answer is dated on or after the file was sent.
        Assert.Equal("nibrs.submission.answered-before-sent", await RefusedAsync(() =>
            OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Accepted, on: today.AddDays(-1))));

        var recorded = await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Accepted);
        Assert.Equal((NibrsSubmissionOutcome.Accepted, true, NibrsSubmissionStatus.Closed), (recorded.Outcome, recorded.ReportStateUpdated, recorded.SubmissionStatus));
        Assert.Equal(robbery, recorded.SourceId);

        var stored = (await StoredAsync(NibrsReportSourceKind.Incident, robbery))!;
        Assert.Equal(ItemOf(submission, robbery).Fingerprint, stored.AcceptedFingerprint);
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, today, "DPS-B-0002"), (stored.Status, stored.AcceptedOn, stored.AcceptedReference));
        Assert.Contains("Victim", stored.ChangeSummary);
        Assert.NotEqual(stored.AcceptedFingerprint, stored.CurrentFingerprint);

        // The same outcome again changes nothing (D16); answered in full, the submission is closed and can't be withdrawn.
        var again = await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Accepted);
        Assert.True(again.ReportStateUpdated);
        var unchanged = (await StoredAsync(NibrsReportSourceKind.Incident, robbery))!;
        Assert.Equal(stored.AcceptedAtUtc, unchanged.AcceptedAtUtc);
        Assert.Equal(stored.RowVersion, unchanged.RowVersion);
        Assert.Equal("nibrs.submission.wrong-status", await RefusedAsync(() => Send(new WithdrawNibrsSubmissionCommand(submission.Id))));

        // No longer at the state: 1.2's manual acceptance of the record as it stands now is allowed.
        var fingerprint = await FingerprintShownAsync(robbery);
        await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, robbery, fingerprint, today, null));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, robbery))!.Status);
    }

    [Fact]
    public async Task A_rejection_by_hand_leaves_the_report_state_and_one_after_acceptance_keeps_it_accepted()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var changed = await RobberyAsync(At(Day(3)), "26-S0301");
        var fresh = await RobberyAsync(At(Day(4)), "26-S0302");
        await AcceptIncidentAsync(changed);
        await SetVictimAgeAsync(changed, "41");
        var submission = await PrepareAsync();
        Assert.Equal(NibrsSubmissionAction.Replace, ItemOf(submission, changed).Action);
        ActInRole(RoleNames.Records);
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, await AgencyTodayAsync()));

        // A rejection carries the state's numbers, and only a rejection does.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => OutcomeAsync(submission, fresh, NibrsSubmissionOutcome.Rejected));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            OutcomeAsync(submission, fresh, NibrsSubmissionOutcome.Accepted, ["101"]));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            OutcomeAsync(submission, fresh, NibrsSubmissionOutcome.Rejected, ["1 01"]));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            OutcomeAsync(submission, fresh, NibrsSubmissionOutcome.Withdrawn));

        var rejected = await OutcomeAsync(submission, fresh, NibrsSubmissionOutcome.Rejected, ["101", "t-840", "101"]);
        Assert.Equal((NibrsSubmissionOutcome.Rejected, false), (rejected.Outcome, rejected.ReportStateUpdated));
        Assert.Null(await StoredAsync(NibrsReportSourceKind.Incident, fresh));
        await using (var db = CreateDb())
        {
            var numbers = await db.NibrsSubmissionResults.AsNoTracking()
                .Where(r => r.ItemId == ItemOf(submission, fresh).Id).Select(r => r.Number).ToListAsync();
            Assert.Equal(["101", "T-840"], numbers.Order());
        }

        // The replacement accepted (both halves): the state holds what was sent, which is the record as it stands.
        await OutcomeAsync(submission, changed, NibrsSubmissionOutcome.AcceptedWithWarnings);
        var accepted = (await StoredAsync(NibrsReportSourceKind.Incident, changed))!;
        Assert.Equal((NibrsReportStatus.Accepted, ItemOf(submission, changed).Fingerprint), (accepted.Status, accepted.AcceptedFingerprint));
        Assert.Equal(NibrsSubmissionStatus.Closed, (await LoadAsync(submission.Id)).Status);
        // Only a rejection is resolved.
        Assert.Equal("nibrs.submission.not-rejected", await RefusedAsync(() => OutcomeAsync(submission, changed, NibrsSubmissionOutcome.Resolved)));

        // D15: an FBI error after the state accepted it: the item is rejected, the report state stays accepted.
        var afterAcceptance = await OutcomeAsync(submission, changed, NibrsSubmissionOutcome.Rejected, ["640", "056"]);
        Assert.Equal((NibrsSubmissionOutcome.Rejected, true), (afterAcceptance.Outcome, afterAcceptance.RejectedAfterAcceptance));
        var kept = (await StoredAsync(NibrsReportSourceKind.Incident, changed))!;
        Assert.Equal((NibrsReportStatus.Accepted, accepted.AcceptedFingerprint, accepted.AcceptedAtUtc), (kept.Status, kept.AcceptedFingerprint, kept.AcceptedAtUtc));

        // Even with a 056, a replacement is no first report the state could hold apart: no copy to record.
        Assert.Equal("nibrs.submission.not-duplicate", await RefusedAsync(() =>
            Send(new RecordNibrsStateCopyCommand(submission.Id, ItemOf(submission, changed).Id))));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, changed))!.Status);

        // Needing no change, the clerk marks it resolved; resolved again changes nothing.
        Assert.Equal(NibrsSubmissionOutcome.Resolved, (await OutcomeAsync(submission, changed, NibrsSubmissionOutcome.Resolved)).Outcome);
        Assert.Equal(NibrsSubmissionOutcome.Resolved, (await OutcomeAsync(submission, changed, NibrsSubmissionOutcome.Resolved)).Outcome);
        // A rejected report can't then be recorded accepted by hand.
        Assert.Equal("nibrs.submission.outcome-recorded", await RefusedAsync(() => OutcomeAsync(submission, fresh, NibrsSubmissionOutcome.Accepted)));
    }

    [Fact]
    public async Task A_delete_accepted_records_the_deletion_and_a_056_records_the_copy_the_state_holds()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var voided = await RobberyAsync(At(Day(3)), "26-S0401");
        var duplicate = await RobberyAsync(At(Day(4)), "26-S0402");
        var refused = await RobberyAsync(At(Day(5)), "26-S0403");
        await AcceptIncidentAsync(voided);
        await Send(new VoidIncidentCommand(voided, "Entered twice."));
        var submission = await PrepareAsync();
        Assert.Equal(NibrsSubmissionAction.Delete, ItemOf(submission, voided).Action);
        ActInRole(RoleNames.Records);
        var today = await AgencyTodayAsync();

        // Prepared, the delete waits at the state: 1.2's manual deletion is refused (D16).
        Assert.Equal("nibrs.report.pending-at-state", await RefusedAsync(() =>
            Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, voided, today))));
        // No outcome before it is sent.
        Assert.Equal("nibrs.submission.wrong-status", await RefusedAsync(() => OutcomeAsync(submission, voided, NibrsSubmissionOutcome.Accepted)));
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, today));
        // Sent, it still waits for the state's answer.
        Assert.Equal("nibrs.report.pending-at-state", await RefusedAsync(() =>
            Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, voided, today))));

        // The delete accepted: the state deleted its copy.
        await OutcomeAsync(submission, voided, NibrsSubmissionOutcome.Accepted);
        var deleted = (await StoredAsync(NibrsReportSourceKind.Incident, voided))!;
        Assert.Equal((NibrsReportStatus.Deleted, today), (deleted.Status, deleted.DeletedOn));
        // An outcome reached a report state: the submission can no longer be withdrawn (D16), though others still wait.
        Assert.Equal("nibrs.submission.has-outcomes", await RefusedAsync(() => Send(new WithdrawNibrsSubmissionCommand(submission.Id))));

        // A 056: the state holds a report under this number the agency never recorded.
        Assert.Equal("nibrs.submission.not-duplicate", await RefusedAsync(() =>
            Send(new RecordNibrsStateCopyCommand(submission.Id, ItemOf(submission, duplicate).Id))));
        await OutcomeAsync(submission, duplicate, NibrsSubmissionOutcome.Rejected, ["056"]);
        var copy = await Send(new RecordNibrsStateCopyCommand(submission.Id, ItemOf(submission, duplicate).Id));
        Assert.True(copy.ReportStateUpdated);
        var held = (await StoredAsync(NibrsReportSourceKind.Incident, duplicate))!;
        Assert.True(held.HoldsUnrecordedStateCopy);
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, Ori, ItemOf(submission, duplicate).ReportNumber, today),
            (held.Status, held.AcceptedOri, held.AcceptedNumber, held.AcceptedOn));
        Assert.Contains("The state holds a copy", held.ChangeSummary);

        // Again, nothing changes (D16).
        await Send(new RecordNibrsStateCopyCommand(submission.Id, ItemOf(submission, duplicate).Id));
        Assert.Equal(held.RowVersion, (await StoredAsync(NibrsReportSourceKind.Incident, duplicate))!.RowVersion);

        // Rejected for another reason, or a delete: no copy to record.
        await OutcomeAsync(submission, refused, NibrsSubmissionOutcome.Rejected, ["101"]);
        Assert.Equal("nibrs.submission.not-duplicate", await RefusedAsync(() =>
            Send(new RecordNibrsStateCopyCommand(submission.Id, ItemOf(submission, refused).Id))));
        Assert.Equal("nibrs.submission.not-duplicate", await RefusedAsync(() =>
            Send(new RecordNibrsStateCopyCommand(submission.Id, ItemOf(submission, voided).Id))));
        Assert.Null(await StoredAsync(NibrsReportSourceKind.Incident, refused));
        Assert.Equal("nibrs.submission.item-not-found", await RefusedAsync(() =>
            Send(new RecordNibrsStateCopyCommand(submission.Id, Guid.NewGuid()))));
        Assert.Equal(NibrsSubmissionStatus.Closed, (await LoadAsync(submission.Id)).Status);
    }

    [Fact]
    public async Task A_rejection_recorded_again_keeps_the_numbers_added_and_a_resolved_056_still_records_the_copy()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(7)), "26-S0501");
        var submission = await PrepareAsync();
        ActInRole(RoleNames.Records);
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, await AgencyTodayAsync()));

        // The 056 entered on a second try is kept beside the first number; the same numbers again add nothing.
        await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Rejected, ["101"]);
        var again = await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Rejected, ["101", "056"]);
        Assert.Equal(NibrsSubmissionOutcome.Rejected, again.Outcome);
        await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Rejected, ["056"]);
        await using (var db = CreateDb())
        {
            var numbers = await db.NibrsSubmissionResults.AsNoTracking()
                .Where(r => r.ItemId == ItemOf(submission, robbery).Id).Select(r => r.Number).ToListAsync();
            Assert.Equal(["056", "101"], numbers.Order());
        }

        // Marked resolved, it is still a rejection as a duplicate: the state's copy can be recorded.
        await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Resolved);
        Assert.True((await Send(new RecordNibrsStateCopyCommand(submission.Id, ItemOf(submission, robbery).Id))).ReportStateUpdated);
        Assert.True((await StoredAsync(NibrsReportSourceKind.Incident, robbery))!.HoldsUnrecordedStateCopy);
    }

    [Fact]
    public async Task Manual_acceptance_waits_while_a_month_is_being_prepared_and_a_withdrawal_takes_the_numbers_recorded_by_hand()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(9)), "26-S0601");
        await RobberyAsync(At(Day(10)), "26-S0602"); // still pending when the other is rejected, so the submission stays sent
        var today = await AgencyTodayAsync();
        var fingerprint = await FingerprintShownAsync(robbery);

        // Asked for and not yet built: what the preparation reads must not change under it, so 1.2's commands wait (D16).
        var id = await RequestAsync();
        Assert.Equal("nibrs.report.pending-at-state", await RefusedAsync(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, robbery, fingerprint, today, null))));
        Assert.Equal(NibrsPreparationOutcome.Prepared, (await RunPreparationAsync(id)).Outcome);
        var submission = await LoadAsync(id);

        // Sent, rejected by hand with a number, then withdrawn: the number goes with the outcome.
        ActInRole(RoleNames.Records);
        await Send(new RecordNibrsSubmissionSentCommand(id, today));
        await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Rejected, ["101"]);
        await Send(new WithdrawNibrsSubmissionCommand(id));
        await using (var db = CreateDb())
            Assert.False(await db.NibrsSubmissionResults.AsNoTracking().AnyAsync(r => r.SubmissionId == id));
        Assert.Equal(NibrsSubmissionOutcome.Withdrawn, ItemOf(await LoadAsync(id), robbery).Outcome);

        // Nothing at the state and nothing preparing: the manual acceptance is allowed.
        await Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, robbery, fingerprint, today, null));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, robbery))!.Status);
    }

    [Fact]
    public async Task A_group_b_report_and_a_zero_report_take_their_outcome_by_hand_and_another_agency_reaches_none()
    {
        // A zero report for the month before, with nothing in it; and a Group B arrest in the month.
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var zeroMonth = Month.AddMonths(-1);
        var zero = await PrepareAsync(zeroReport: true, month: zeroMonth);
        var zeroItem = Assert.Single(zero.Items);
        Assert.Equal(NibrsSubmissionAction.ZeroReport, zeroItem.Action);
        var arrest = await DisorderlyConductArrestAsync(Day(14).ToDateTime(new TimeOnly(10, 0)), "AR-26-S701");
        ActInRole(RoleNames.Records);
        var today = await AgencyTodayAsync();
        await Send(new RecordNibrsSubmissionSentCommand(zero.Id, today));

        // The zero report accepted is kept on its item: no report state, and the submission closes.
        var zeroOutcome = await Send(new RecordNibrsSubmissionOutcomeCommand(zero.Id, zeroItem.Id, NibrsSubmissionOutcome.Accepted));
        Assert.Equal((NibrsSubmissionOutcome.Accepted, false, NibrsSubmissionStatus.Closed),
            (zeroOutcome.Outcome, zeroOutcome.ReportStateUpdated, zeroOutcome.SubmissionStatus));

        ActWith(null);
        var submission = await PrepareAsync();
        Assert.Equal(NibrsReportType.GroupBArrest, ItemOf(submission, arrest).ReportType);
        ActInRole(RoleNames.Records);
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, today));

        // 1.2's manual acceptance of the Group B report waits for the state's answer (D16), but only once the caller may read
        // the record: one without arrest.read is told it is not found, never that it waits at the state.
        ActWith(null);
        var shown = (await Send(new GetArrestNibrsQuery(arrest))).ReportStatus!.CurrentFingerprint!;
        Assert.Equal("nibrs.report.pending-at-state", await RefusedAsync(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Arrest, arrest, shown, today, null))));
        ActWith(new HashSet<string> { Permissions.NibrsReport, Permissions.IncidentRead });
        Assert.Equal("Arrest not found.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Arrest, arrest, shown, today, null)))).Message);
        ActInRole(RoleNames.Records);

        // Another agency reaches none of it: sent, outcome, copy.
        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Records);
        var itemId = ItemOf(submission, arrest).Id;
        foreach (var act in new Func<Task>[]
                 {
                     () => Send(new RecordNibrsSubmissionSentCommand(submission.Id, today)),
                     () => Send(new RecordNibrsSubmissionOutcomeCommand(submission.Id, itemId, NibrsSubmissionOutcome.Accepted)),
                     () => Send(new RecordNibrsStateCopyCommand(submission.Id, itemId)),
                 })
        {
            Assert.Equal(NibrsSubmissionCommandSupport.NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(act)).Message);
        }
        ActAs(UserA, AgencyA);
        ActInRole(RoleNames.Records);
        Assert.Null(await StoredAsync(NibrsReportSourceKind.Arrest, arrest));

        // The Group B report accepted by hand: recorded as sent, built in system mode, so it is Accepted as it stands.
        await Send(new RecordNibrsSubmissionOutcomeCommand(submission.Id, itemId, NibrsSubmissionOutcome.Accepted));
        var stored = (await StoredAsync(NibrsReportSourceKind.Arrest, arrest))!;
        Assert.Equal((NibrsReportType.GroupBArrest, NibrsReportStatus.Accepted, ItemOf(submission, arrest).Fingerprint),
            (stored.ReportType, stored.Status, stored.AcceptedFingerprint));

        // D15 with a 759: the copy the state holds is the one this agency recorded accepted, so none is recorded over it.
        await Send(new RecordNibrsSubmissionOutcomeCommand(submission.Id, itemId, NibrsSubmissionOutcome.Rejected, ["759"]));
        Assert.Equal("nibrs.report.copy-on-file", await RefusedAsync(() => Send(new RecordNibrsStateCopyCommand(submission.Id, itemId))));
        var kept = (await StoredAsync(NibrsReportSourceKind.Arrest, arrest))!;
        Assert.Equal((NibrsReportStatus.Accepted, stored.AcceptedFingerprint), (kept.Status, kept.AcceptedFingerprint));
    }

    [Fact]
    public async Task Error_numbers_past_twenty_for_one_report_are_refused_not_dropped()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(11)), "26-S0801");
        var submission = await PrepareAsync();
        ActInRole(RoleNames.Records);
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, await AgencyTodayAsync()));

        var first = Enumerable.Range(101, 15).Select(n => n.ToString()).ToList();
        await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Rejected, first);
        var more = Enumerable.Range(201, 6).Select(n => n.ToString()).Append("056").ToList();
        Assert.Equal("nibrs.submission.too-many-errors", await RefusedAsync(() =>
            OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Rejected, more)));
        await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Rejected, ["056", "101"]);
        await using var db = CreateDb();
        var numbers = await db.NibrsSubmissionResults.AsNoTracking().Where(r => r.ItemId == ItemOf(submission, robbery).Id).Select(r => r.Number).ToListAsync();
        Assert.Equal(16, numbers.Count);
        Assert.Contains("056", numbers);
    }

    [Fact]
    public async Task An_acceptance_by_hand_builds_the_report_as_the_agencys_whoever_records_it()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), holdErrors: false);
        var person = await CreateNameAsync("Moreno", "Ana", new DateTime(1988, 4, 4));
        var robbery = await RobberyAsync(At(Day(8)), "26-S0901");
        var arrestee = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-S901", person);
        await Send(new LinkArrestToIncidentCommand(arrestee, robbery));
        ActWith(new HashSet<string> { Permissions.ArrestRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive });
        await Send(new Modules.Records.Application.Restrictions.RestrictRecordCommand(
            RestrictableRecordTypes.Arrest, arrestee, Modules.Records.Application.Restrictions.RestrictionCategories.Sensitive, "Informant."));
        ActWith(null);
        var submission = await PrepareAsync();
        Assert.Contains(ItemOf(submission, robbery).ContributingRecordList, r => r.Id == arrestee);

        // Another clerk, who did not write the records and may not see the sensitive arrest: the report recorded and the
        // record's report now are both built from every record, so nothing reads as changed (D18).
        ActAs(Guid.NewGuid(), AgencyA);
        ActInRole(RoleNames.Records, new HashSet<string>(RolePermissions.For(RoleNames.Records).Except([Permissions.RestrictedSensitive])));
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, await AgencyTodayAsync()));
        await OutcomeAsync(submission, robbery, NibrsSubmissionOutcome.Accepted);
        var stored = (await StoredAsync(NibrsReportSourceKind.Incident, robbery))!;
        Assert.Equal((NibrsReportStatus.Accepted, ItemOf(submission, robbery).Fingerprint, ItemOf(submission, robbery).Fingerprint),
            (stored.Status, stored.AcceptedFingerprint, stored.CurrentFingerprint));
        Assert.Null(stored.ChangeSummary);
    }

    [Fact]
    public async Task A_rejected_replacements_halves_are_recorded_apart_and_nothing_else_records_a_deletion()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var reportHeld = await RobberyAsync(At(Day(3)), "26-S1001");
        var deleteHeld = await RobberyAsync(At(Day(4)), "26-S1002");
        var voided = await RobberyAsync(At(Day(5)), "26-S1003");
        foreach (var incident in new[] { reportHeld, deleteHeld, voided })
            await AcceptIncidentAsync(incident);
        await SetVictimAgeAsync(reportHeld, "41");
        await SetVictimAgeAsync(deleteHeld, "42");
        await Send(new VoidIncidentCommand(voided, "Entered twice."));
        var prepared = await PrepareAsync();
        Assert.Equal(NibrsSubmissionAction.Replace, ItemOf(prepared, reportHeld).Action);
        Assert.Equal(NibrsSubmissionAction.Delete, ItemOf(prepared, voided).Action);
        ActInRole(RoleNames.Records);
        var today = await AgencyTodayAsync();
        await Send(new RecordNibrsSubmissionSentCommand(prepared.Id, today));
        foreach (var incident in new[] { reportHeld, deleteHeld, voided })
            await OutcomeAsync(prepared, incident, NibrsSubmissionOutcome.Rejected, ["101"]);

        // What PR 5c's response loading calls for each half of a replacement it can tell apart ("Responses" 4).
        await using (var db = CreateDb())
        {
            var submission = await db.NibrsSubmissions.SingleAsync(s => s.Id == prepared.Id);
            var now = DateTime.UtcNow;
            // An error on the D only: the state holds what was sent.
            var held = await NibrsSubmissionOutcomes.RecordReplacementReportAcceptedAsync(
                db, submission, ItemOf(prepared, reportHeld).Id, today, today, UserA, now, CancellationToken.None);
            Assert.True(held.Changed);
            // An error on the report only: the state deleted its copy.
            var deleted = await NibrsSubmissionOutcomes.RecordDeletionAsync(
                db, submission, ItemOf(prepared, deleteHeld).Id, today, today, UserA, now, CancellationToken.None);
            Assert.True(deleted.Changed);
            // A rejected delete never records a deletion, an accepted replacement's half is the acceptance's, and a rejected
            // item records no acceptance.
            await Assert.ThrowsAsync<InvalidOperationException>(() => NibrsSubmissionOutcomes.RecordDeletionAsync(
                db, submission, ItemOf(prepared, voided).Id, today, today, UserA, now, CancellationToken.None));
            await Assert.ThrowsAsync<InvalidOperationException>(() => NibrsSubmissionOutcomes.RecordAcceptanceAsync(
                db, submission, ItemOf(prepared, voided).Id, today, today, UserA, now, CancellationToken.None));
            await db.SaveChangesAsync();
        }

        var accepted = (await StoredAsync(NibrsReportSourceKind.Incident, reportHeld))!;
        Assert.Equal((NibrsReportStatus.Accepted, ItemOf(prepared, reportHeld).Fingerprint), (accepted.Status, accepted.AcceptedFingerprint));
        Assert.Equal(NibrsReportStatus.Deleted, (await StoredAsync(NibrsReportSourceKind.Incident, deleteHeld))!.Status);
        Assert.Equal(NibrsReportStatus.DeletionNeeded, (await StoredAsync(NibrsReportSourceKind.Incident, voided))!.Status);
        var after = await LoadAsync(prepared.Id);
        Assert.NotNull(ItemOf(after, reportHeld).ReportStateUpdatedAtUtc);
        Assert.NotNull(ItemOf(after, deleteHeld).ReportStateUpdatedAtUtc);
        Assert.Null(ItemOf(after, voided).ReportStateUpdatedAtUtc);
    }

    /// <summary>
    /// Roadmap 1.20, D29 (PR 4c): a restored backup brings back, with a record a court order removed, the file it was in, made and
    /// not sent.
    /// </summary>
    [Theory]
    [InlineData("incident")]
    [InlineData("arrest on it")]
    public async Task A_file_not_sent_that_holds_a_record_held_for_a_court_order_goes_nowhere(string held)
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), holdErrors: false);
        var robbery = await RobberyAsync(At(Day(8)), "26-S1201");
        var arrest = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-S121");
        await Send(new LinkArrestToIncidentCommand(arrest, robbery));
        var submission = await PrepareAsync();
        var today = await AgencyTodayAsync();
        await (held == "incident"
            ? HoldForCourtOrderAsync(RestrictableRecordTypes.Incident, robbery)
            : HoldForCourtOrderAsync(RestrictableRecordTypes.Arrest, arrest));
        ActInRole(RoleNames.Records);

        Assert.Equal("nibrs.submission.not-sendable", await RefusedAsync(() => Send(new GetNibrsSubmissionFileQuery(submission.Id))));
        Assert.Equal("nibrs.submission.not-sendable", await RefusedAsync(() => Send(new RecordNibrsSubmissionSentCommand(submission.Id, today))));
        Assert.Null((await LoadAsync(submission.Id)).FileDownloadedAtUtc);

        // One downloaded before may be at the state already: that can still be recorded, and it is not given out again before.
        await using (var db = CreateDb())
            await db.NibrsSubmissions.ExecuteUpdateAsync(s => s.SetProperty(x => x.FileDownloadedAtUtc, DateTime.UtcNow));
        Assert.Equal("nibrs.submission.not-sendable", await RefusedAsync(() => Send(new GetNibrsSubmissionFileQuery(submission.Id))));
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, today));
        Assert.Equal(NibrsSubmissionStatus.Sent, (await LoadAsync(submission.Id)).Status);
        Assert.False((await Send(new GetNibrsSubmissionFileQuery(submission.Id))).FirstDownload);
    }

    [Fact]
    public async Task A_held_report_is_not_in_the_file_and_its_download_does_not_name_it()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), holdErrors: true);
        var written = await RobberyAsync(At(Day(8)), "26-S1101");
        var faulty = await RobberyAsync(At(Day(9)), "26-S1102", victim: Victim("40") with { Injuries = [] }); // DE 33 missing
        var submission = await PrepareAsync();
        Assert.True(ItemOf(submission, faulty).Held);
        Assert.False(ItemOf(submission, written).Held);
        ActInRole(RoleNames.Records);

        await Send(new GetNibrsSubmissionFileQuery(submission.Id));
        await using var db = CreateDb();
        var export = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Category == nameof(AuditKind.Export) && a.RequestName == nameof(GetNibrsSubmissionFileQuery)
                        && a.EventType != IRestrictedRecordAccessLog.Opened)
            .ToListAsync());
        var named = await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(x => x.AuditEntryId == export.Id).Select(x => x.RecordId).ToListAsync();
        Assert.Contains(written, named);
        Assert.DoesNotContain(faulty, named);
    }
}
