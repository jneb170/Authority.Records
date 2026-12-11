using System.Text;
using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Arrests.Commands.LinkArrestToIncident;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using Eds = Modules.Records.Domain.Common.Nibrs.Submission.NibrsResponseLayouts.ErrorDataSet;
using Wds = Modules.Records.Domain.Common.Nibrs.Submission.NibrsResponseLayouts.WarningDataSet;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// Loading the state's responses (roadmap 1.15 PR 5c, "Responses"; D13 to D16): a file checked to be this submission's and
/// refused whole otherwise, each record matched by its line or, with none, by number, errors rejecting their reports, a
/// replacement's two halves judged by line, an error after acceptance (D15), warnings, accepting the rest once the state's
/// ending record is in (D14 on each report state), removing a response latest first, the download audited as an export, and
/// what a reader without an arrest, a citation or <c>property.read</c> is told of the results. Through the MediatR pipeline on
/// SQLite, as a records clerk (<c>nibrs.submit</c>).
/// </summary>
public sealed class NibrsSubmissionResponseTests : NibrsSubmissionHarness
{
    private static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    private async Task<DateOnly> AgencyTodayAsync()
    {
        await using var db = CreateDb();
        return (await AgencyNibrsSettings.GetAsync(db, AgencyA, CancellationToken.None)).Today(DateTime.UtcNow);
    }

    private async Task SendAsync(NibrsSubmission submission) =>
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, await AgencyTodayAsync()));

    private Task<NibrsSubmissionResponseLoadedDto> LoadResponseAsync(NibrsSubmission submission, byte[] content, string name = "response.txt", bool confirmed = false) =>
        Send(new LoadNibrsSubmissionResponseCommand(submission.Id, name, content, ThisSubmissionConfirmed: confirmed));

    private static byte[] File(params string[] lines) => Encoding.ASCII.GetBytes(string.Join("\r\n", lines) + "\r\n");

    /// <summary>An EDS record about <paramref name="number"/>, naming line <paramref name="line"/> of the submission's file (none when null).</summary>
    private static string Error(string error, string? number, int? line, string level = "4", string? value = null, DateOnly? month = null, string ori = Ori)
    {
        var record = new StringBuilder(new string(' ', Eds.Layout.Length));
        Put(record, Eds.Year, (month ?? Month).Year.ToString("0000"));
        Put(record, Eds.Month, (month ?? Month).Month.ToString("00"));
        if (line is { } l)
            Put(record, Eds.SubmissionRecordNumber, l.ToString("0000000"));
        Put(record, Eds.ActionType, "I");
        Put(record, Eds.Ori, ori);
        Put(record, Eds.IncidentNumber, number);
        Put(record, Eds.SegmentLevel, level);
        Put(record, Eds.ErrorNumber, error);
        Put(record, Eds.ValueInError, value);
        Put(record, Eds.Message, "THE STATE'S MESSAGE");
        return record.ToString();
    }

    private static string Warning(string violation, string? number, int? line, string level = "4")
    {
        var record = new StringBuilder(new string(' ', Wds.Layout.Length));
        Put(record, Wds.Year, Month.Year.ToString("0000"));
        Put(record, Wds.Month, Month.Month.ToString("00"));
        if (line is { } l)
            Put(record, Wds.SubmissionRecordNumber, l.ToString("0000000"));
        Put(record, Wds.ActionType, "I");
        Put(record, Wds.Ori, Ori);
        Put(record, Wds.IncidentNumber, number);
        Put(record, Wds.SegmentLevel, level);
        Put(record, Wds.ViolationNumber, violation);
        Put(record, Wds.Message, "UNUSUAL VALUE");
        return record.ToString();
    }

    private static string Ending(DateOnly? month = null)
    {
        var record = new StringBuilder(new string(' ', Eds.Layout.Length));
        Put(record, Eds.Year, (month ?? Month).Year.ToString("0000"));
        Put(record, Eds.Month, (month ?? Month).Month.ToString("00"));
        Put(record, Eds.Ori, NibrsResponseLayouts.EndingRecordOri);
        return record.ToString();
    }

    private static void Put(StringBuilder record, NibrsField field, string? value)
    {
        for (var i = 0; value is not null && i < value.Length; i++)
            record[field.Start - 1 + i] = value[i];
    }

    private async Task<List<NibrsSubmissionResult>> ResultsAsync(Guid submissionId)
    {
        await using var db = CreateDb();
        return await db.NibrsSubmissionResults.IgnoreQueryFilters().AsNoTracking().Where(r => r.SubmissionId == submissionId).ToListAsync();
    }

    [Fact]
    public async Task Errors_reject_their_reports_by_line_or_number_warnings_mark_theirs_and_the_rest_is_accepted_once_the_state_says_nothing_else()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var a = await RobberyAsync(At(Day(3)), "26-R0001");
        var b = await RobberyAsync(At(Day(4)), "26-R0002");
        var c = await RobberyAsync(At(Day(5)), "26-R0003");
        var submission = await PrepareAsync();
        var (ia, ib, ic) = (ItemOf(submission, a), ItemOf(submission, b), ItemOf(submission, c));
        var errors = File(
            Error("404", ia.ReportNumber, ia.FirstLine!.Value + 1, level: "2", value: "XX"), // by its line
            Error("075", ib.ReportNumber, line: null),                                      // no line: by its number
            Error("999", "26-NOTHERE", line: null));                                        // no report of this submission

        // Restricted access, held by the records clerk (D23), and only a sent submission is answered.
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => LoadResponseAsync(submission, errors));
        ActInRole(RoleNames.Records);
        Assert.Equal("nibrs.submission.wrong-status", await RefusedAsync(() => LoadResponseAsync(submission, errors)));
        await SendAsync(submission);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => LoadResponseAsync(submission, []));
        var tomorrow = (await AgencyTodayAsync()).AddDays(1);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() =>
            Send(new LoadNibrsSubmissionResponseCommand(submission.Id, "eds.txt", errors, tomorrow)));
        Assert.Equal("nibrs.submission.file-name", await RefusedAsync(() => LoadResponseAsync(submission, errors, "../eds.txt")));

        var loaded = await LoadResponseAsync(submission, errors, "eds-1.txt");
        Assert.Equal(
            (NibrsSubmissionResponseKind.ErrorDataSet, false, 3, 2, 1, 2, 0, 0, false),
            (loaded.Kind, loaded.HasEndingRecord, loaded.LineCount, loaded.MatchedCount, loaded.UnmatchedCount, loaded.RejectedCount,
             loaded.LeftForClerkCount, loaded.WarnedCount, loaded.EndingRecordLoaded));
        var unmatched = Assert.Single(loaded.Unmatched);
        Assert.Equal((3, "999", "26-NOTHERE", (int?)null), (unmatched.ResponseLine, unmatched.Number, unmatched.ReturnedNumber, unmatched.SubmissionRecordNumber));

        var after = await LoadAsync(submission.Id);
        Assert.Equal((NibrsSubmissionOutcome.Rejected, (NibrsOutcomeSource?)NibrsOutcomeSource.Response, (Guid?)loaded.ResponseId),
            (ItemOf(after, a).Outcome, ItemOf(after, a).OutcomeSource, ItemOf(after, a).OutcomeResponseId));
        Assert.Equal(NibrsSubmissionOutcome.Rejected, ItemOf(after, b).Outcome);
        Assert.Equal(NibrsSubmissionOutcome.Pending, ItemOf(after, c).Outcome);
        Assert.Equal((NibrsSubmissionStatus.Sent, 1, 2), (after.Status, after.ResponseCount, after.RejectedCount));
        // A rejection never reaches the report state.
        Assert.Null(await StoredAsync(NibrsReportSourceKind.Incident, a));
        Assert.Equal(
            new (Guid?, string, int, int?, string?)[] { (ia.Id, "404", 1, ia.FirstLine + 1, "XX"), (ib.Id, "075", 2, null, null), (null, "999", 3, null, null) },
            (await ResultsAsync(submission.Id)).OrderBy(r => r.ResponseLine)
                .Select(r => (r.ItemId, r.Number, r.ResponseLine!.Value, r.SubmissionRecordNumber, r.ValueInError)));

        // The same file again is refused, whatever its name.
        Assert.Equal("nibrs.submission.response-loaded", await RefusedAsync(() => LoadResponseAsync(submission, errors, "eds-again.txt")));

        // A warning marks its report, which still waits.
        var warned = await LoadResponseAsync(submission, File(Warning("W-0101", ic.ReportNumber, ic.FirstLine!.Value + 2)), "wds.txt");
        Assert.Equal((NibrsSubmissionResponseKind.WarningDataSet, 1, 1, 0), (warned.Kind, warned.MatchedCount, warned.WarnedCount, warned.RejectedCount));
        Assert.Equal(NibrsSubmissionOutcome.Pending, ItemOf(await LoadAsync(submission.Id), c).Outcome);

        // The rest waits for the ending record, and in Texas for the clerk's word that DPS reported nothing else.
        Assert.Equal("nibrs.submission.no-ending-record", await RefusedAsync(() =>
            Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true))));
        var ended = await LoadResponseAsync(submission, File(Ending()), "eds-2.txt");
        Assert.Equal((true, true, 0, 0), (ended.HasEndingRecord, ended.EndingRecordLoaded, ended.MatchedCount, ended.UnmatchedCount));
        Assert.Equal("nibrs.submission.confirm-nothing-else", await RefusedAsync(() => Send(new AcceptRemainingNibrsItemsCommand(submission.Id))));

        var rest = await Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true));
        Assert.Equal((0, 1, 0, NibrsSubmissionStatus.Closed), (rest.AcceptedCount, rest.AcceptedWithWarningsCount, rest.LeftPendingCount, rest.SubmissionStatus));
        var closed = await LoadAsync(submission.Id);
        Assert.Equal((NibrsSubmissionOutcome.AcceptedWithWarnings, (Guid?)ended.ResponseId), (ItemOf(closed, c).Outcome, ItemOf(closed, c).OutcomeResponseId));
        var accepted = (await StoredAsync(NibrsReportSourceKind.Incident, c))!;
        Assert.Equal((NibrsReportStatus.Accepted, ItemOf(closed, c).Fingerprint), (accepted.Status, accepted.AcceptedFingerprint));
        // Its acceptances reached the reports: the response that allowed them stays.
        Assert.Equal("nibrs.submission.response-reached-reports", await RefusedAsync(() =>
            Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, ended.ResponseId))));
        // Accepted again, nothing is left to accept.
        var again = await Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true));
        Assert.Equal((0, 0, 0), (again.AcceptedCount, again.AcceptedWithWarningsCount, again.LeftPendingCount));
    }

    [Fact]
    public async Task A_replacements_halves_are_judged_by_line_and_an_error_naming_no_line_leaves_it_for_the_clerk()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var reportRefused = await RobberyAsync(At(Day(3)), "26-H0001");
        var deleteRefused = await RobberyAsync(At(Day(4)), "26-H0002");
        var bothRefused = await RobberyAsync(At(Day(5)), "26-H0003");
        var noLine = await RobberyAsync(At(Day(6)), "26-H0004");
        Guid[] all = [reportRefused, deleteRefused, bothRefused, noLine];
        var acceptedBefore = new Dictionary<Guid, string>();
        foreach (var incident in all)
        {
            await AcceptIncidentAsync(incident);
            acceptedBefore[incident] = (await StoredAsync(NibrsReportSourceKind.Incident, incident))!.AcceptedFingerprint;
            await SetVictimAgeAsync(incident, "41");
        }
        var submission = await PrepareAsync();
        Assert.All(all, i => Assert.Equal(NibrsSubmissionAction.Replace, ItemOf(submission, i).Action));
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        var (r, d, both, none) = (ItemOf(submission, reportRefused), ItemOf(submission, deleteRefused), ItemOf(submission, bothRefused), ItemOf(submission, noLine));

        var loaded = await LoadResponseAsync(submission, File(
            Error("404", r.ReportNumber, r.FirstLine!.Value + 2),               // the report refused, its D carried out
            Error("095", d.DeleteNumber, d.DeleteLine!.Value, level: "1"),      // the D refused ("not on file"), the report taken
            Error("095", both.DeleteNumber, both.DeleteLine!.Value, level: "1"),
            Error("404", both.ReportNumber, both.FirstLine!.Value + 2),
            Error("404", none.ReportNumber, line: null)));                      // which half failed, it can't say
        Assert.Equal((3, 1, 1, 1), (loaded.RejectedCount, loaded.LeftForClerkCount, loaded.DeletionsRecorded, loaded.ReplacementsRecorded));

        // The state deleted its copy and refused the new one: no copy at the state now, sent next time with no D.
        Assert.Equal(NibrsReportStatus.Deleted, (await StoredAsync(NibrsReportSourceKind.Incident, reportRefused))!.Status);
        // The state holds what was sent (D14).
        var held = (await StoredAsync(NibrsReportSourceKind.Incident, deleteRefused))!;
        Assert.Equal((NibrsReportStatus.Accepted, d.Fingerprint), (held.Status, held.AcceptedFingerprint));
        // Both refused: the state keeps its copy, still to be replaced.
        var kept = (await StoredAsync(NibrsReportSourceKind.Incident, bothRefused))!;
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, acceptedBefore[bothRefused]), (kept.Status, kept.AcceptedFingerprint));
        // An error with no line on a replacement: pending, for the clerk.
        var untold = (await StoredAsync(NibrsReportSourceKind.Incident, noLine))!;
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, acceptedBefore[noLine]), (untold.Status, untold.AcceptedFingerprint));

        var after = await LoadAsync(submission.Id);
        Assert.Equal(
            [NibrsSubmissionOutcome.Rejected, NibrsSubmissionOutcome.Rejected, NibrsSubmissionOutcome.Rejected, NibrsSubmissionOutcome.Pending],
            all.Select(i => ItemOf(after, i).Outcome));
        Assert.Equal([true, true, false, false], all.Select(i => ItemOf(after, i).ReportStateUpdatedAtUtc is not null));
        Assert.Equal("nibrs.submission.response-reached-reports", await RefusedAsync(() =>
            Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, loaded.ResponseId))));

        // Accepting the rest leaves it to the clerk too, who records its outcome by hand.
        await LoadResponseAsync(submission, File(Ending()), "ending.txt");
        var rest = await Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true));
        Assert.Equal((0, 1), (rest.AcceptedCount, rest.LeftPendingCount));
        await Send(new RecordNibrsSubmissionOutcomeCommand(submission.Id, none.Id, NibrsSubmissionOutcome.Rejected, ["404"]));
        Assert.Equal(NibrsSubmissionStatus.Closed, (await LoadAsync(submission.Id)).Status);
    }

    [Fact]
    public async Task An_error_naming_a_line_but_no_number_rejects_that_lines_report_and_one_naming_neither_stops_accepting_the_rest()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var lineOnly = await RobberyAsync(At(Day(3)), "26-N0001");
        var replaced = await RobberyAsync(At(Day(4)), "26-N0002");
        var clean = await RobberyAsync(At(Day(5)), "26-N0003");
        await AcceptIncidentAsync(replaced);
        var acceptedBefore = (await StoredAsync(NibrsReportSourceKind.Incident, replaced))!.AcceptedFingerprint;
        await SetVictimAgeAsync(replaced, "41");
        var submission = await PrepareAsync();
        var (l, r) = (ItemOf(submission, lineOnly), ItemOf(submission, replaced));
        Assert.Equal(NibrsSubmissionAction.Replace, r.Action);
        ActInRole(RoleNames.Records);
        await SendAsync(submission);

        // The FBI named the line and left the number blank: about that line's report, unconfirmed. It rejects a first report,
        // and leaves a replacement for the clerk rather than tell which half failed.
        var loaded = await LoadResponseAsync(submission, File(
            Error("404", null, l.FirstLine!.Value + 2),
            Error("095", null, r.DeleteLine!.Value, level: "1"),
            Ending()));
        Assert.Equal((2, 0, 1, 1, 0), (loaded.MatchedCount, loaded.UnmatchedCount, loaded.RejectedCount, loaded.LeftForClerkCount, loaded.DeletionsRecorded));
        var after = await LoadAsync(submission.Id);
        Assert.Equal(NibrsSubmissionOutcome.Rejected, ItemOf(after, lineOnly).Outcome);
        Assert.Equal((NibrsSubmissionOutcome.Pending, (DateTime?)null), (ItemOf(after, replaced).Outcome, ItemOf(after, replaced).ReportStateUpdatedAtUtc));
        Assert.Equal(acceptedBefore, (await StoredAsync(NibrsReportSourceKind.Incident, replaced))!.AcceptedFingerprint);

        // Neither is accepted with the rest; the clean report is.
        var rest = await Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true));
        Assert.Equal((1, 1), (rest.AcceptedCount, rest.LeftPendingCount));
        Assert.Equal(NibrsSubmissionOutcome.Accepted, ItemOf(await LoadAsync(submission.Id), clean).Outcome);

        // An error naming neither a line nor a report may be about the replacement still pending: the rest waits for the clerk.
        var unattributed = await LoadResponseAsync(submission, File(Error("999", null, line: null)), "eds-2.txt");
        Assert.Equal((0, 1), (unattributed.MatchedCount, unattributed.UnmatchedCount));
        Assert.Equal("nibrs.submission.unmatched-errors", await RefusedAsync(() =>
            Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true))));

        // Its download names every report in the file, since that line may be about any of them.
        await Send(new GetNibrsSubmissionResponseQuery(submission.Id, unattributed.ResponseId));
        await using var db = CreateDb();
        var export = Assert.Single(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.Category == nameof(AuditKind.Export) && x.RequestName == nameof(GetNibrsSubmissionResponseQuery)
                        && x.EventType != IRestrictedRecordAccessLog.Opened)
            .ToListAsync());
        var named = await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(x => x.AuditEntryId == export.Id).Select(x => x.RecordId).ToListAsync();
        Assert.Equal(4, named.Count);
        Assert.All(new[] { lineOnly, replaced, clean, submission.Id }, id => Assert.Contains(id, named));
    }

    [Fact]
    public async Task An_error_naming_neither_line_nor_report_leaves_every_replacement_in_the_file_for_the_clerk()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var replaced = await RobberyAsync(At(Day(3)), "26-U0001");
        await AcceptIncidentAsync(replaced);
        var acceptedBefore = (await StoredAsync(NibrsReportSourceKind.Incident, replaced))!.AcceptedFingerprint;
        await SetVictimAgeAsync(replaced, "41");
        var submission = await PrepareAsync();
        var item = ItemOf(submission, replaced);
        ActInRole(RoleNames.Records);
        await SendAsync(submission);

        // An error on the report half alone would record the state's deletion, but the other line may be about its D.
        var loaded = await LoadResponseAsync(submission, File(Error("404", item.ReportNumber, item.FirstLine!.Value + 2), Error("999", null, line: null)));
        Assert.Equal((1, 0, 0, 1), (loaded.LeftForClerkCount, loaded.RejectedCount, loaded.DeletionsRecorded, loaded.UnmatchedCount));
        var state = (await StoredAsync(NibrsReportSourceKind.Incident, replaced))!;
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, acceptedBefore), (state.Status, state.AcceptedFingerprint));
        Assert.Equal(NibrsSubmissionOutcome.Pending, ItemOf(await LoadAsync(submission.Id), replaced).Outcome);
    }

    [Fact]
    public async Task A_withdrawn_file_may_have_reached_the_state_so_a_response_fitting_it_too_needs_the_clerks_word()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var first = await RobberyAsync(At(Day(3)), "26-P0001");
        var second = await RobberyAsync(At(Day(4)), "26-P0002");
        var withdrawn = await PrepareAsync();
        ActInRole(RoleNames.Records);
        await SendAsync(withdrawn);
        await Send(new WithdrawNibrsSubmissionCommand(withdrawn.Id));
        var next = await PrepareAsync();
        var item = ItemOf(next, first);
        Assert.Equal((ItemOf(withdrawn, first).FirstLine, ItemOf(withdrawn, first).ReportNumber), (item.FirstLine, item.ReportNumber));
        await SendAsync(next);

        var answer = File(Error("404", item.ReportNumber, item.FirstLine!.Value + 2), Ending());
        Assert.Equal("nibrs.submission.response-ambiguous", await RefusedAsync(() => LoadResponseAsync(next, answer)));
        Assert.Equal(0, (await LoadAsync(next.Id)).ResponseCount);
        var loaded = await LoadResponseAsync(next, answer, confirmed: true);
        Assert.Equal(1, loaded.RejectedCount);
        Assert.Equal(NibrsSubmissionOutcome.Pending, ItemOf(await LoadAsync(next.Id), second).Outcome);
    }

    [Fact]
    public async Task A_response_whose_rejected_report_was_sent_again_since_is_not_removed()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var corrected = await RobberyAsync(At(Day(3)), "26-Q0001");
        await RobberyAsync(At(Day(4)), "26-Q0002");
        var submission = await PrepareAsync();
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        var item = ItemOf(submission, corrected);
        var rejected = await LoadResponseAsync(submission, File(Error("404", item.ReportNumber, item.FirstLine!.Value + 2)), "eds-1.txt");
        Assert.Equal(1, rejected.RejectedCount);

        // Corrected and sent again in a correction run of the month: removing the rejection would leave it waiting twice (D16).
        ActWith(null);
        await SetVictimAgeAsync(corrected, "43");
        var correction = await PrepareAsync();
        Assert.True(Carries(correction, corrected));
        ActInRole(RoleNames.Records);
        await SendAsync(correction);

        Assert.Equal("nibrs.submission.response-superseded", await RefusedAsync(() =>
            Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, rejected.ResponseId))));
        await using var db = CreateDb();
        Assert.Equal(1, await NibrsSubmissionFacts.AwaitingOutcome(db, AgencyA).CountAsync(i => i.SourceId == corrected));
        Assert.Equal(NibrsSubmissionOutcome.Rejected, ItemOf(await LoadAsync(submission.Id), corrected).Outcome);
    }

    [Fact]
    public async Task Outside_texas_the_rest_is_accepted_on_the_ending_record_alone()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), ori: "OK0000000");
        await SetAsync(ConfigurationKeys.AgencyState, "OK");
        var robbery = await RobberyAsync(At(Day(3)), "26-B0001");
        var submission = await PrepareAsync(format: NibrsSubmissionFormat.FbiFlatFile, ori: "OK0000000");
        Assert.Equal(NibrsSubmissionFormat.FbiFlatFile, submission.Format);
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        await LoadResponseAsync(submission, File(Ending()));

        // DPS's own errors are a Texas question: the FBI's format asks the clerk for nothing more.
        var rest = await Send(new AcceptRemainingNibrsItemsCommand(submission.Id));
        Assert.Equal((1, NibrsSubmissionStatus.Closed), (rest.AcceptedCount, rest.SubmissionStatus));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, robbery))!.Status);
    }

    [Fact]
    public async Task A_file_for_another_month_agency_or_file_is_refused_whole_and_records_nothing()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var previousMonth = Month.AddMonths(-1);
        var earlier = await RobberyAsync(At(previousMonth.AddDays(4)), "26-W0001");
        var previous = await PrepareAsync(month: previousMonth);
        await RecordSentAsync(previous.Id);
        var first = await RobberyAsync(At(Day(3)), "26-W0002");
        var second = await RobberyAsync(At(Day(4)), "26-W0003");
        var submission = await PrepareAsync();
        Assert.False(Carries(submission, earlier));
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        var (e, f, s) = (ItemOf(previous, earlier), ItemOf(submission, first), ItemOf(submission, second));
        var lineCount = (await FileLinesAsync(submission.Id)).Length;
        var unreadable = Error("404", f.ReportNumber, 2).ToCharArray();
        "00A0002".CopyTo(0, unreadable, Eds.SubmissionRecordNumber.Start - 1, 7);

        byte[][] others =
        [
            File(Error("404", e.ReportNumber, e.FirstLine!.Value + 2, month: previousMonth)),                  // last month's answer
            File(Error("404", f.ReportNumber, f.FirstLine!.Value + 2), Ending(previousMonth)),                 // its ending record of another month
            File(Error("404", f.ReportNumber, f.FirstLine!.Value + 2, ori: "TX9999999")),                      // another agency's
            File(Error("404", s.ReportNumber, f.FirstLine!.Value + 2)),                                        // a line holding another report
            File(Error("404", f.ReportNumber, f.FirstLine!.Value + 2), Error("404", f.ReportNumber, lineCount + 1)), // beyond the file
            File(new string(unreadable)),
            File(Error("404", null, lineCount + 1)),                                                           // no number, beyond the file
        ];
        foreach (var other in others)
            Assert.Equal("nibrs.submission.response-mismatch", await RefusedAsync(() => LoadResponseAsync(submission, other)));

        var unchanged = await LoadAsync(submission.Id);
        Assert.Equal((0, 2), (unchanged.ResponseCount, unchanged.PendingCount));
        Assert.Empty(await ResultsAsync(submission.Id));
        await using (var db = CreateDb())
            Assert.False(await db.NibrsSubmissionResponses.IgnoreQueryFilters().AnyAsync());

        // Another agency's clerk reaches none of it.
        ActAs(UserB, AgencyB);
        ActInRole(RoleNames.Records);
        Assert.Equal(NibrsSubmissionCommandSupport.NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            LoadResponseAsync(submission, File(Ending())))).Message);
        Assert.Equal(NibrsSubmissionCommandSupport.NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true)))).Message);
    }

    [Fact]
    public async Task A_response_that_fits_another_submission_of_the_month_as_well_is_loaded_only_once_the_clerk_confirms_which()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var first = await RobberyAsync(At(Day(3)), "26-A0001");
        var second = await RobberyAsync(At(Day(4)), "26-A0002");
        var submission = await PrepareAsync();
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        // The first is rejected by hand, corrected, and sent again in a correction run of the same month; the second waits.
        await Send(new RecordNibrsSubmissionOutcomeCommand(submission.Id, ItemOf(submission, first).Id, NibrsSubmissionOutcome.Rejected, ["404"]));
        ActWith(null);
        await SetVictimAgeAsync(first, "43");
        var correction = await PrepareAsync();
        Assert.False(Carries(correction, second));
        var corrected = ItemOf(correction, first);
        Assert.Equal(ItemOf(submission, first).FirstLine, corrected.FirstLine);
        ActInRole(RoleNames.Records);
        await SendAsync(correction);

        // Its lines sit alike in both files, and an EDS holding only its ending record fits any: nothing says which it answers.
        var error = File(Error("404", corrected.ReportNumber, corrected.FirstLine!.Value + 2));
        Assert.Equal("nibrs.submission.response-ambiguous", await RefusedAsync(() => LoadResponseAsync(correction, error)));
        Assert.Equal("nibrs.submission.response-ambiguous", await RefusedAsync(() => LoadResponseAsync(submission, File(Ending()))));
        Assert.Equal(0, (await LoadAsync(correction.Id)).ResponseCount);

        var loaded = await LoadResponseAsync(correction, error, confirmed: true);
        Assert.Equal(1, loaded.RejectedCount);
        Assert.Equal(NibrsSubmissionOutcome.Rejected, ItemOf(await LoadAsync(correction.Id), first).Outcome);
        Assert.Equal(NibrsSubmissionOutcome.Pending, ItemOf(await LoadAsync(submission.Id), second).Outcome);
        // An answer naming the second report fits only the first submission.
        var forFirst = await LoadResponseAsync(submission, File(Error("404", ItemOf(submission, second).ReportNumber, ItemOf(submission, second).FirstLine!.Value + 2)));
        Assert.Equal(1, forFirst.RejectedCount);
    }

    [Fact]
    public async Task An_error_after_acceptance_keeps_the_report_accepted_and_responses_are_removed_latest_first()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(3)), "26-F0001");
        await RobberyAsync(At(Day(4)), "26-F0002");
        var submission = await PrepareAsync();
        var item = ItemOf(submission, robbery);
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        await LoadResponseAsync(submission, File(Ending()), "eds-1.txt");
        await Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true));
        Assert.Equal(NibrsSubmissionStatus.Closed, (await LoadAsync(submission.Id)).Status);

        // An FBI error the state passes on after accepting it (D15): rejected, and the state still holds it.
        var later = File(Error("652", item.ReportNumber, item.FirstLine!.Value + 2, value: "17"));
        var rejected = await LoadResponseAsync(submission, later, "eds-2.txt");
        Assert.Equal((0, 1), (rejected.RejectedCount, rejected.RejectedAfterAcceptanceCount));
        var after = await LoadAsync(submission.Id);
        Assert.Equal((NibrsSubmissionOutcome.Rejected, true, NibrsSubmissionStatus.Closed),
            (ItemOf(after, robbery).Outcome, ItemOf(after, robbery).RejectedAfterAcceptance, after.Status));
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Incident, robbery))!.Status);

        // Latest first: the warning loaded after it goes before it.
        var warning = await LoadResponseAsync(submission, File(Warning("W-0001", item.ReportNumber, item.FirstLine!.Value + 2)), "wds.txt");
        Assert.Equal("nibrs.submission.response-not-latest", await RefusedAsync(() =>
            Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, rejected.ResponseId))));
        await Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, warning.ResponseId));
        await Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, rejected.ResponseId));

        // Removed, its rejection gives the acceptance back and its lines go with it; the response itself is kept, removed.
        var restored = await LoadAsync(submission.Id);
        Assert.Equal((NibrsSubmissionOutcome.Accepted, false, 1), (ItemOf(restored, robbery).Outcome, ItemOf(restored, robbery).RejectedAfterAcceptance, restored.ResponseCount));
        Assert.Empty((await ResultsAsync(submission.Id)).Where(r => r.ResponseId == rejected.ResponseId || r.ResponseId == warning.ResponseId));
        await using (var db = CreateDb())
        {
            var removed = await db.NibrsSubmissionResponses.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == rejected.ResponseId);
            Assert.Equal((Guid?)UserA, removed.RemovedByUserId);
        }

        // The submission's page lists every response in the order loaded, the removed ones marked, what each is, never its text.
        var page = await Send(new GetNibrsSubmissionQuery(submission.Id));
        Assert.Equal(
            [(rejected.ResponseId, "eds-2.txt", NibrsSubmissionResponseKind.ErrorDataSet, true), (warning.ResponseId, "wds.txt", NibrsSubmissionResponseKind.WarningDataSet, true)],
            page.Responses.TakeLast(2).Select(r => (r.Id, r.FileName, r.Kind, r.RemovedAtUtc is not null)));
        Assert.Equal(3, page.Responses.Count);
        Assert.Equal(("eds-1.txt", true, (DateTime?)null), (page.Responses[0].FileName, page.Responses[0].HasEndingRecord, page.Responses[0].RemovedAtUtc));
        Assert.Equal("nibrs.submission.response-removed", await RefusedAsync(() =>
            Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, rejected.ResponseId))));
        Assert.Equal(NibrsSubmissionResponseSupport.ResponseNotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, Guid.NewGuid())))).Message);

        // A removed file can be loaded again.
        var again = await LoadResponseAsync(submission, later, "eds-2-again.txt");
        Assert.Equal((2, 1), (again.Sequence, again.RejectedAfterAcceptanceCount));
    }

    [Fact]
    public async Task Warnings_that_went_into_an_acceptance_on_the_reports_stay_and_warnings_after_it_leave_it_accepted()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var warnedFirst = await RobberyAsync(At(Day(3)), "26-G0001");
        var warnedLater = await RobberyAsync(At(Day(4)), "26-G0002");
        var submission = await PrepareAsync();
        var (first, later) = (ItemOf(submission, warnedFirst), ItemOf(submission, warnedLater));
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        await LoadResponseAsync(submission, File(Ending()), "eds.txt");
        var warnings = await LoadResponseAsync(submission, File(Warning("W-0001", first.ReportNumber, first.FirstLine!.Value + 2)), "wds-1.txt");
        var rest = await Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true));
        Assert.Equal((1, 1), (rest.AcceptedCount, rest.AcceptedWithWarningsCount));

        // Its warnings made an acceptance with warnings, now on the report: the response stays.
        Assert.Equal("nibrs.submission.response-reached-reports", await RefusedAsync(() =>
            Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, warnings.ResponseId))));

        // A warning after the acceptance is kept beside it; the outcome stays as the clerk accepted it.
        var after = await LoadResponseAsync(submission, File(Warning("W-0002", later.ReportNumber, later.FirstLine!.Value + 2)), "wds-2.txt");
        Assert.Equal(1, after.WarnedCount);
        Assert.Equal(NibrsSubmissionOutcome.Accepted, ItemOf(await LoadAsync(submission.Id), warnedLater).Outcome);
        await Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, after.ResponseId));
    }

    [Fact]
    public async Task Accepting_the_rest_records_each_report_as_sent_so_a_change_made_since_shows_at_once()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var changed = await RobberyAsync(At(Day(3)), "26-K0001");
        var voided = await RobberyAsync(At(Day(4)), "26-K0002");
        await AcceptIncidentAsync(voided);
        await Send(new VoidIncidentCommand(voided, "Entered twice."));
        var groupB = await DisorderlyConductArrestAsync(Day(9).ToDateTime(new TimeOnly(10, 0)), "AR-26-K01");
        var submission = await PrepareAsync();
        Assert.Equal(
            [NibrsSubmissionAction.Report, NibrsSubmissionAction.Delete, NibrsSubmissionAction.Report],
            new[] { changed, voided, groupB }.Select(i => ItemOf(submission, i).Action));
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        // Changed after preparing, before the state's answer.
        ActWith(null);
        await SetVictimAgeAsync(changed, "44");
        ActInRole(RoleNames.Records);

        await LoadResponseAsync(submission, File(Ending()));
        var rest = await Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true));
        Assert.Equal((3, NibrsSubmissionStatus.Closed), (rest.AcceptedCount, rest.SubmissionStatus));

        var sent = (await StoredAsync(NibrsReportSourceKind.Incident, changed))!;
        Assert.Equal((NibrsReportStatus.ChangedSinceAcceptance, ItemOf(submission, changed).Fingerprint), (sent.Status, sent.AcceptedFingerprint));
        Assert.Equal(NibrsReportStatus.Deleted, (await StoredAsync(NibrsReportSourceKind.Incident, voided))!.Status);
        Assert.Equal(NibrsReportStatus.Accepted, (await StoredAsync(NibrsReportSourceKind.Arrest, groupB))!.Status);
    }

    [Fact]
    public async Task A_reader_who_may_not_open_the_arrestees_or_read_property_is_told_the_states_results_in_part()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), holdErrors: false);
        var person = await CreateNameAsync("Reyes", "Luis", new DateTime(1990, 2, 2));
        var robbery = await RobberyAsync(At(Day(8)), "26-V0001");
        var arrest = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-V01", person);
        await Send(new LinkArrestToIncidentCommand(arrest, robbery));
        var submission = await PrepareAsync();
        var item = ItemOf(submission, robbery);
        Assert.Contains(item.ContributingRecordList, r => r.Id == arrest);
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        await LoadResponseAsync(submission, File(
            Error("652", item.ReportNumber, item.LastLine!.Value, level: "6", value: "17"),  // an arrestee
            Error("304", item.ReportNumber, item.FirstLine!.Value + 1, level: "3", value: "88"), // property
            Error("404", item.ReportNumber, item.FirstLine!.Value + 2, level: "4", value: "99"), // a victim
            Error("801", item.ReportNumber, item.FirstLine!.Value, level: "8", value: "Y")));     // Texas Segment 8: either
        // An error number the clerk recorded by hand names no level: it is told by where the check files it (605: an arrestee).
        await Send(new RecordNibrsSubmissionOutcomeCommand(submission.Id, ItemOf(submission, robbery).Id, NibrsSubmissionOutcome.Rejected, ["605"]));

        async Task<NibrsSubmissionItemDto> ShownAsync(params string[] permissions)
        {
            ActWith(new HashSet<string>(permissions));
            return (await Send(new GetNibrsSubmissionItemsQuery(submission.Id))).Items.Single(i => i.SourceId == robbery);
        }

        var everything = await ShownAsync(Permissions.NibrsReport, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.PropertyRead);
        Assert.Equal(["652", "304", "404", "801"], everything.Results.Where(r => !r.RecordedByHand).Select(r => r.Number));
        Assert.Equal(["17", "88", "99", "Y"], everything.Results.Where(r => !r.RecordedByHand).Select(r => r.ValueInError!));
        Assert.Equal(["605"], everything.Results.Where(r => r.RecordedByHand).Select(r => r.Number));
        Assert.Empty(everything.ResultsWithheld);

        var noProperty = await ShownAsync(Permissions.NibrsReport, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead);
        Assert.Equal(["652", "404", "605"], noProperty.Results.Select(r => r.Number));
        Assert.Equal([NibrsResultDetail.PropertyWithheld, NibrsResultDetail.OtherWithheld], noProperty.ResultsWithheld);

        // Without the arrest: error 652 would tell an incident reader the arrestee is a juvenile.
        var incidentOnly = await ShownAsync(Permissions.NibrsReport, Permissions.IncidentRead, Permissions.PropertyRead);
        Assert.Equal(["304", "404"], incidentOnly.Results.Select(r => r.Number));
        Assert.Equal([NibrsResultDetail.ArresteeWithheld, NibrsResultDetail.OtherWithheld], incidentOnly.ResultsWithheld);
        Assert.DoesNotContain(incidentOnly.Results, r => r.ValueInError == "17");

        var neither = await ShownAsync(Permissions.NibrsReport, Permissions.IncidentRead);
        Assert.Equal(["404"], neither.Results.Select(r => r.Number));
        Assert.Equal([NibrsResultDetail.ArresteeWithheld, NibrsResultDetail.PropertyWithheld, NibrsResultDetail.OtherWithheld], neither.ResultsWithheld);
    }

    [Fact]
    public async Task The_response_download_is_the_file_as_loaded_audited_as_an_export_naming_the_reports_it_matched()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), holdErrors: false);
        var person = await CreateNameAsync("Moreno", "Ana", new DateTime(1988, 4, 4));
        var robbery = await RobberyAsync(At(Day(8)), "26-D0001");
        var arrest = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-D01", person);
        await Send(new LinkArrestToIncidentCommand(arrest, robbery));
        var untouched = await RobberyAsync(At(Day(9)), "26-D0002");
        var submission = await PrepareAsync();
        var item = ItemOf(submission, robbery);
        ActInRole(RoleNames.Records);
        await SendAsync(submission);
        var content = File(Error("404", item.ReportNumber, item.FirstLine!.Value + 2), Error("999", "26-NOTHERE", line: null));
        var loaded = await LoadResponseAsync(submission, content, "eds-0101.txt");

        var file = await Send(new GetNibrsSubmissionResponseQuery(submission.Id, loaded.ResponseId));
        Assert.Equal(content, file.Content);
        Assert.Equal(("eds-0101.txt", NibrsSubmissionResponseKind.ErrorDataSet, false), (file.FileName, file.Kind, file.Removed));

        // Removed, it matches nothing any longer: its download names every report in the file.
        await Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, loaded.ResponseId));
        Assert.True((await Send(new GetNibrsSubmissionResponseQuery(submission.Id, loaded.ResponseId))).Removed);

        await using var db = CreateDb();
        var exports = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Category == nameof(AuditKind.Export) && a.RequestName == nameof(GetNibrsSubmissionResponseQuery)
                        && a.EventType != IRestrictedRecordAccessLog.Opened)
            .ToListAsync();
        Assert.Equal(2, exports.Count);
        // Told apart by what each named, not by when it was written.
        var ids = exports.Select(e => e.Id).ToList();
        var subjects = (await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(x => ids.Contains(x.AuditEntryId)).ToListAsync())
            .GroupBy(x => x.AuditEntryId).ToList();
        var matched = Assert.Single(subjects, g => !g.Any(x => x.RecordId == untouched)).ToList();
        Assert.Contains(matched, x => x.RecordType == AuditSubjects.NibrsSubmission && x.RecordId == submission.Id);
        Assert.Contains(matched, x => x.RecordType == AuditSubjects.Incident && x.RecordId == robbery);
        Assert.Contains(matched, x => x.RecordType == AuditSubjects.Arrest && x.RecordId == arrest);
        Assert.Equal(3, matched.Count);
        var all = Assert.Single(subjects, g => g.Any(x => x.RecordId == untouched)).Select(x => x.RecordId).ToList();
        Assert.Equal(4, all.Count);
        // The file's text never reaches the trail.
        Assert.All(exports, x => Assert.DoesNotContain("NOTHERE", x.Payload));

        Assert.Equal(NibrsSubmissionResponseSupport.ResponseNotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetNibrsSubmissionResponseQuery(submission.Id, Guid.NewGuid())))).Message);
    }

    [Fact]
    public async Task A_file_in_neither_format_is_kept_matches_nothing_and_leaves_the_outcomes_to_the_clerk()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(3)), "26-O0001");
        var submission = await PrepareAsync();
        ActInRole(RoleNames.Records);
        await SendAsync(submission);

        var loaded = await LoadResponseAsync(submission, Encoding.ASCII.GetBytes("Incident,Status\r\n26-O0001,Accepted\r\n"), "dps-report.csv");
        Assert.Equal((NibrsSubmissionResponseKind.Other, 2, 0, 0, false), (loaded.Kind, loaded.LineCount, loaded.MatchedCount, loaded.UnmatchedCount, loaded.EndingRecordLoaded));
        Assert.NotNull(loaded.WhyOther);
        Assert.Empty(await ResultsAsync(submission.Id));
        Assert.Equal(NibrsSubmissionOutcome.Pending, ItemOf(await LoadAsync(submission.Id), robbery).Outcome);
        Assert.Equal("nibrs.submission.no-ending-record", await RefusedAsync(() =>
            Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true))));

        // The clerk records the outcome by hand; the file can still be removed.
        await Send(new RecordNibrsSubmissionOutcomeCommand(submission.Id, ItemOf(submission, robbery).Id, NibrsSubmissionOutcome.Accepted));
        await Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, loaded.ResponseId));
        Assert.Equal((0, NibrsSubmissionStatus.Closed), ((await LoadAsync(submission.Id)).ResponseCount, (await LoadAsync(submission.Id)).Status));
    }

    /// <summary>The successful audit rows of the unmatched lines' list, each with the records it names.</summary>
    private async Task<Dictionary<Guid, HashSet<Guid>>> ListRowsAsync()
    {
        await using var db = CreateDb();
        var rows = await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Category == nameof(AuditKind.List) && a.RequestName == nameof(GetNibrsSubmissionResultsQuery) && a.Outcome == AuditOutcomes.Succeeded)
            .Select(a => new { a.Id, a.AggregateId })
            .ToListAsync();
        var ids = rows.Select(r => r.Id).ToList();
        var listed = (await db.Set<AuditEntrySubjectReadModel>().AsNoTracking().Where(x => ids.Contains(x.AuditEntryId)).ToListAsync())
            .ToLookup(x => x.AuditEntryId);
        // A row naming one record keeps it on the row; one naming several lists them all.
        return rows.ToDictionary(r => r.Id, r => listed[r.Id].Any() ? listed[r.Id].Select(x => x.RecordId ?? Guid.Empty).ToHashSet() : [r.AggregateId]);
    }

    [Fact]
    public async Task The_unmatched_lines_are_listed_to_the_clerk_by_response_and_line_naming_the_reports_they_may_be_about()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1), holdErrors: false);
        var person = await CreateNameAsync("Ortega", "Luz", new DateTime(1987, 3, 3));
        var robbery = await RobberyAsync(At(Day(8)), "26-M0001");
        var arrest = await DisorderlyConductArrestAsync(Day(12).ToDateTime(new TimeOnly(10, 0)), "AR-26-M01", person);
        await Send(new LinkArrestToIncidentCommand(arrest, robbery));
        var other = await RobberyAsync(At(Day(9)), "26-M0002");
        var submission = await PrepareAsync();
        var item = ItemOf(submission, robbery);

        // Restricted access: a reader of the reports may not list what the state returned about no report of theirs.
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetNibrsSubmissionResultsQuery(submission.Id)));
        ActInRole(RoleNames.Records);
        Assert.Empty((await Send(new GetNibrsSubmissionResultsQuery(submission.Id))).Page.Items);
        await SendAsync(submission);

        var first = await LoadResponseAsync(submission, File(
            Error("404", item.ReportNumber, item.FirstLine!.Value + 2),
            Error("999", "26-NOTHERE", line: null, value: "XQ")), "eds-1.txt");
        var second = await LoadResponseAsync(submission, File(Error("998", null, line: null)), "eds-2.txt");

        // By response, then line; a matched line is its report's, on the item, never here.
        var before = await ListRowsAsync();
        var page1 = await Send(new GetNibrsSubmissionResultsQuery(submission.Id, PageSize: 1));
        var line = Assert.Single(page1.Page.Items);
        Assert.Equal((first.ResponseId, 1, (int?)2, "999", "26-NOTHERE", "XQ"),
            (line.ResponseId, line.ResponseSequence, line.ResponseLine, line.Number, line.ReturnedNumber, line.ValueInError));
        Assert.Equal(2, page1.Page.TotalCount);
        // Its line names a report no item of this submission carries: its list names the submission alone.
        var page1Row = Assert.Single(await ListRowsAsync(), r => !before.ContainsKey(r.Key));
        Assert.True(page1Row.Value.SetEquals([submission.Id]), string.Join(", ", page1Row.Value));
        before = await ListRowsAsync();
        var page2 = await Send(new GetNibrsSubmissionResultsQuery(submission.Id, PageNumber: 2, PageSize: 1));
        var unattributed = Assert.Single(page2.Page.Items);
        Assert.Equal((second.ResponseId, 2, "998", (string?)null), (unattributed.ResponseId, unattributed.ResponseSequence, unattributed.Number, unattributed.ReturnedNumber));

        // Its line names neither a line nor a report: its list names every record the file draws from, as the response's
        // download does.
        var page2Row = Assert.Single(await ListRowsAsync(), r => !before.ContainsKey(r.Key));
        Assert.True(page2Row.Value.SetEquals([submission.Id, robbery, arrest, other]), string.Join(", ", page2Row.Value));
        await using (var db = CreateDb())
        {
            // The state's text never reaches the trail.
            Assert.All(await db.AuditLogReadModels.IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.RequestName == nameof(GetNibrsSubmissionResultsQuery)).ToListAsync(),
                x => Assert.DoesNotContain("NOTHERE", x.Payload));
        }

        // Only the unmatched lines are listed here, and another agency's submission, or none, is not found.
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new GetNibrsSubmissionResultsQuery(submission.Id, Unmatched: false)));
        Assert.Equal(NibrsSubmissionCommandSupport.NotFound, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Send(new GetNibrsSubmissionResultsQuery(Guid.NewGuid())))).Message);

        // A removed response's lines go with it.
        await Send(new RemoveNibrsSubmissionResponseCommand(submission.Id, second.ResponseId));
        Assert.Equal(1, (await Send(new GetNibrsSubmissionResultsQuery(submission.Id))).Page.TotalCount);
    }
}
