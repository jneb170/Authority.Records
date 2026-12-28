using System.Text.Json;
using FluentValidation;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Interfaces.Release;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;

namespace Infrastructure.IntegrationTests.Interfaces;

/// <summary>
/// The monthly reports to the state in "What was sent" and in the monitor (roadmap 1G.0 PR 16, D38): read from the submissions themselves, in one order of time
/// with what went through a connection, naming no record to anyone, and how many reports each holds only to who may open the submission.
/// </summary>
public sealed class StateReportsInTheLedgerTests : InterfaceDeliveryHarness
{
    private static readonly DateOnly Today = new(2026, 12, 21);

    /// <summary>Reads the ledger and the monitor, and works on no state report: the default Command and Auditor roles.</summary>
    private void AsAuditor() => ActWith(new HashSet<string> { Permissions.InterfaceAudit, Permissions.InterfaceRead, Permissions.ArrestRead });

    private void AsRecordsSupervisor() =>
        ActWith(new HashSet<string> { Permissions.InterfaceAudit, Permissions.InterfaceRead, Permissions.ArrestRead, Permissions.NibrsReport });

    private Task<InterfaceLedgerPageDto> LedgerAsync(
        InterfaceLedgerOutcome? outcome = null, DateOnly? from = null, DateOnly? to = null, InterfaceLedgerSource? source = null, int page = 1, int size = 50) =>
        Send(new GetInterfaceLedgerPageQuery(Outcome: outcome, From: from, To: to, PageNumber: page, PageSize: size, Source: source));

    private Action<NibrsSubmission> SentOn(DateOnly day) => s =>
    {
        s.RecordFileDownloaded(Now);
        s.RecordSent(day, Today, "DPS-BATCH-77", UserA, Now);
    };

    private Action<NibrsSubmission> Answered(NibrsSubmissionOutcome outcome) => s =>
    {
        SentOn(Today)(s);
        s.RecordOutcome(s.Items.First(i => !i.Held).Id, outcome, null, Now);
    };

    [Fact]
    public async Task They_stand_in_one_order_of_time_with_what_a_connection_sent_and_are_paged_together()
    {
        var connection = await SendingAsync();
        var first = await ArrestAsync("AR-26-0901");
        var last = await ArrestAsync("AR-26-0902");
        await SentAsync(connection, first);
        Time.Advance(TimeSpan.FromMinutes(1));
        var october = await StateReportAsync(1, SentOn(Today), month: 10);
        Time.Advance(TimeSpan.FromMinutes(1));
        await SentAsync(connection, last);
        Time.Advance(TimeSpan.FromMinutes(1));
        var november = await StateReportAsync(2, SentOn(Today));
        AsAuditor();

        var all = await LedgerAsync();
        Assert.Equal([november, last, october, first], all.Items.Select(i => i.RecordId ?? i.Id));
        Assert.Equal(["November 2026, submission 2", null, "October 2026, submission 1", null], all.Items.Select(i => i.StateReport?.Name));
        Assert.Equal((4, 2), (all.TotalCount, (await LedgerAsync(page: 2, size: 3)).PageNumber));
        Assert.Equal([october], (await LedgerAsync(page: 3, size: 1)).Items.Select(i => i.Id));

        Assert.Equal([november, october], (await LedgerAsync(source: InterfaceLedgerSource.StateReports)).Items.Select(i => i.Id));
        Assert.Equal([last, first], (await LedgerAsync(source: InterfaceLedgerSource.Connections)).Items.Select(i => i.RecordId!.Value));
        // What only a connection's line can be asked for finds none of them, and with the source named it finds nothing.
        Assert.Equal(2, (await Send(new GetInterfaceLedgerPageQuery(connection.Id))).TotalCount);
        Assert.Equal(0, (await Send(new GetInterfaceLedgerPageQuery(connection.Id, Source: InterfaceLedgerSource.StateReports))).TotalCount);
        Assert.Equal(0, (await LedgerAsync(InterfaceLedgerOutcome.Withheld)).TotalCount);
        Assert.Equal(0, (await Send(new GetInterfaceLedgerPageQuery(SentBefore: true))).TotalCount);
        await Assert.ThrowsAsync<ValidationException>(() => LedgerAsync(source: (InterfaceLedgerSource)7));
    }

    /// <summary>Everything a submission can be, and what the ledger says of it: the filter and the line agree.</summary>
    [Fact]
    public async Task A_line_says_what_was_recorded_and_one_that_never_left_has_none()
    {
        var withdrawn = await StateReportAsync(1, s =>
        {
            SentOn(Today)(s);
            s.Withdraw(UserA, Now);
        });
        Time.Advance(TimeSpan.FromMinutes(1));
        var closed = await StateReportAsync(2, Answered(NibrsSubmissionOutcome.Accepted));
        Time.Advance(TimeSpan.FromMinutes(1));
        var answered = await StateReportAsync(3, s =>
        {
            SentOn(Today)(s);
            s.RecordResponse(new NibrsSubmissionFileContent("answer.txt", "X"u8.ToArray(), 1), NibrsSubmissionResponseKind.Other, false, 0, 1, UserA, Now);
        });
        Time.Advance(TimeSpan.FromMinutes(1));
        var waiting = await StateReportAsync(4, SentOn(Today));
        Time.Advance(TimeSpan.FromMinutes(1));
        // Whoever discards one that was taken out says that it was not uploaded.
        await StateReportAsync(5, s =>
        {
            s.RecordFileDownloaded(Now);
            s.Discard(UserA, confirmedNotUploaded: true, Now);
        });
        await StateReportAsync(6, s => s.MarkFailed("The build stopped.", Now), made: false);
        var takenOut = await StateReportAsync(7, s => s.RecordFileDownloaded(Now));
        AsAuditor();

        var lines = (await LedgerAsync()).Items;
        Assert.Equal(
            [
                (takenOut, InterfaceLedgerOutcome.NotConfirmed), (waiting, InterfaceLedgerOutcome.NotConfirmed), (answered, InterfaceLedgerOutcome.Sent),
                (closed, InterfaceLedgerOutcome.Sent), (withdrawn, InterfaceLedgerOutcome.Refused),
            ],
            lines.Select(l => (l.Id, l.Outcome)));
        foreach (var outcome in Enum.GetValues<InterfaceLedgerOutcome>())
            Assert.Equal(lines.Where(l => l.Outcome == outcome).Select(l => l.Id), (await LedgerAsync(outcome)).Items.Select(l => l.Id));
        Assert.Equal(5, lines.Select(l => l.StateReport!.Standing).Distinct().Count());
        // Something came back for the one, and every report in the other has its answer.
        Assert.Equal(["The state has answered, but not all of it yet", "The state has answered all of it"], lines.Skip(2).Take(2).Select(l => l.StateReport!.Standing));
        Assert.Equal([null, Today, Today, Today, Today], lines.Select(l => l.StateReport!.SentOn));
        Assert.All(lines, l =>
        {
            Assert.Equal(("The state's crime reporting program", InterfaceDestinationKind.StateCrimeReporting, AuditSubjects.NibrsSubmission, null, null, false),
                (l.Party, l.DestinationKind, l.RecordType, l.RecordId, l.ConnectionId, l.RecordNotShown));
            Assert.Empty(l.Reasons);
            Assert.Empty(l.Fields);
        });
    }

    /// <summary>What a person records of one report of several, with no file from the state, is an answer too: in the line and for the filter.</summary>
    [Theory]
    [InlineData(NibrsSubmissionOutcome.Accepted)]
    [InlineData(NibrsSubmissionOutcome.AcceptedWithWarnings)]
    [InlineData(NibrsSubmissionOutcome.Rejected)]
    public async Task One_that_is_answered_in_part_by_hand_was_sent_and_waits_for_the_rest(NibrsSubmissionOutcome outcome)
    {
        var report = await StateReportAsync(1, Answered(outcome), also: AnotherDeletion());
        AsAuditor();

        var line = Assert.Single((await LedgerAsync(InterfaceLedgerOutcome.Sent)).Items);
        Assert.Equal((report, InterfaceLedgerOutcome.Sent, "The state has answered, but not all of it yet"), (line.Id, line.Outcome, line.StateReport!.Standing));
        Assert.Empty((await LedgerAsync(InterfaceLedgerOutcome.NotConfirmed)).Items);
        Assert.Equal(StateReportStep.AwaitingState, Assert.Single((await Send(new GetStateReportsQuery())).Unfinished).Step);
    }

    /// <summary>A month with nothing to report can still ask the state to delete a report of another month: both are said, also before it is sent and once it is withdrawn.</summary>
    [Fact]
    public async Task One_that_says_there_was_nothing_to_report_says_so_beside_what_it_deletes()
    {
        await StateReportAsync(1, SentOn(Today), also: NothingToReport());
        await StateReportAsync(2, s =>
        {
            SentOn(Today)(s);
            s.Withdraw(UserA, Now);
        }, also: NothingToReport());
        await StateReportAsync(3, s => s.RecordFileDownloaded(Now), also: NothingToReport());
        AsRecordsSupervisor();

        var held = (await LedgerAsync()).Items.ToDictionary(i => i.StateReport!.Name[^1], i => i.StateReport!.Reports);
        Assert.Equal(new StateReportCountsDto(0, 0, 1, 1, 2, 0, IsZeroReport: true), held['1']);
        Assert.Equal(new StateReportCountsDto(0, 0, 1, 1, 0, 0, IsZeroReport: true), held['2']);
        Assert.Equal(new StateReportCountsDto(0, 0, 1, 1, 0, 0, IsZeroReport: true), held['3']);
    }

    /// <summary>A person can record late what they sent before another one: the day it went decides which was the last.</summary>
    [Fact]
    public async Task The_last_one_sent_goes_by_the_day_it_went()
    {
        var october = await StateReportAsync(1, month: 10);
        Time.Advance(TimeSpan.FromDays(1));
        var last = await StateReportAsync(2, s => s.RecordSent(Today.AddDays(1), Today.AddDays(1), null, UserA, Now));
        Time.Advance(TimeSpan.FromHours(1));
        await using (var db = CreateDb())
        {
            (await db.NibrsSubmissions.FindAsync(october))!.RecordSent(Today, Today.AddDays(1), null, UserA, Now);
            await db.SaveChangesAsync();
        }
        AsAuditor();
        Assert.Equal(last, (await Send(new GetStateReportsQuery())).LastSent!.Id);
    }

    /// <summary>The days asked for are those it was sent on, as recorded, though it was recorded later; one nobody recorded stands on the day its file was taken out.</summary>
    [Fact]
    public async Task The_days_are_those_it_was_sent_on_and_not_those_it_was_recorded_on()
    {
        var made = Now;
        Time.Advance(TimeSpan.FromDays(3));
        var late = await StateReportAsync(1, s => s.RecordSent(Today.AddDays(3), Today.AddDays(3), null, UserA, Now));
        Time.Advance(TimeSpan.FromDays(2));
        // Recorded two days after it went.
        await using (var db = CreateDb())
        {
            var report = await db.NibrsSubmissions.FindAsync(late);
            db.Entry(report!).Property(s => s.SentAtUtc).CurrentValue = Now;
            await db.SaveChangesAsync();
        }
        // Taken out at 11 PM on December 26 in Texas, which is the 27th in UTC.
        Time.Advance(TimeSpan.FromHours(11));
        var takenOut = await StateReportAsync(2, s => s.RecordFileDownloaded(Now));
        AsAuditor();

        Assert.Equal(made.AddDays(5).AddHours(11), (await LedgerAsync()).Items[0].AtUtc);
        var went = Today.AddDays(3);
        Assert.Equal([late], (await LedgerAsync(from: went, to: went)).Items.Select(i => i.Id));
        Assert.Equal([takenOut], (await LedgerAsync(from: went.AddDays(1))).Items.Select(i => i.Id));
        Assert.Equal([takenOut], (await LedgerAsync(from: new DateOnly(2026, 12, 26), to: new DateOnly(2026, 12, 26))).Items.Select(i => i.Id));
        Assert.Empty((await LedgerAsync(from: new DateOnly(2026, 12, 27))).Items);
        Assert.Empty((await LedgerAsync(to: went.AddDays(-1))).Items);
    }

    /// <summary>
    /// A report the state is asked to delete can be one a court ordered removed: how many there are is told only to who may open the submission, whose page
    /// tells it, and no record is named to anyone.
    /// </summary>
    [Fact]
    public async Task How_many_reports_one_holds_is_told_only_to_who_may_open_it()
    {
        var report = await StateReportAsync(1, SentOn(Today));
        foreach (var tell in new[] { false, true })
        {
            if (tell)
                AsRecordsSupervisor();
            else
                AsAuditor();
            var line = Assert.Single((await LedgerAsync()).Items);
            var monitor = await Send(new GetStateReportsQuery());
            var paper = await Send(new PrintInterfaceLedgerCommand());

            var expected = tell ? new StateReportCountsDto(0, 0, 1, 1, 1, 0, false) : null;
            Assert.Equal(expected, line.StateReport!.Reports);
            Assert.Equal(expected, Assert.Single(monitor.Unfinished).Reports);
            Assert.Equal(expected, monitor.LastSent!.Reports);
            // The paper can go to anyone: it has no number of them whoever prints it, and says where they are.
            var row = Assert.Single(((ReportTable)paper.Sections.Single(s => s.Code == "lines").Blocks.Single()).Rows);
            Assert.Equal(["The state's crime reporting program", "Monthly report to the state (NIBRS)", "November 2026, submission 1", "Not confirmed"], row.Skip(1).Take(4));
            Assert.Equal("It was recorded as sent, and the state has not answered yet. Sent on 12/21/2026, as recorded", row[5]);
            Assert.Contains("on its own page and not on this paper", JsonSerializer.Serialize(paper.Sections.SelectMany(s => s.Blocks).OfType<ReportNote>()), StringComparison.Ordinal);
            foreach (var text in new[] { JsonSerializer.Serialize(line), JsonSerializer.Serialize(monitor), JsonSerializer.Serialize(paper) })
            {
                Assert.DoesNotContain(DeletedReport, text, StringComparison.Ordinal);
                Assert.DoesNotContain("DPS-BATCH-77", text, StringComparison.Ordinal);
            }
        }

        // The log says whose submission was looked at, as the list of submissions does, and nothing of what it holds.
        var rows = await AuditRowsAsync(nameof(GetInterfaceLedgerPageQuery));
        Assert.Equal([report], rows.Select(r => r.AggregateId).Distinct());
        Assert.All(rows, r => Assert.DoesNotContain(DeletedReport, r.Payload + r.Message, StringComparison.Ordinal));
        Assert.Equal([report], (await AuditRowsAsync(nameof(PrintInterfaceLedgerCommand))).Select(r => r.AggregateId).Distinct());
    }

    /// <summary>None of these lines is about a record, so a paper of them alone has nothing to say of court orders: by what was asked for, never by what there is.</summary>
    [Fact]
    public async Task A_paper_of_them_alone_says_nothing_of_court_orders()
    {
        ActWith(new HashSet<string> { Permissions.InterfaceAudit, Permissions.CourtOrderRead });
        var all = await Send(new PrintInterfaceLedgerCommand());
        Assert.Contains(InterfaceLedgerDocument.TellsOfOrders, Notes(all), StringComparison.Ordinal);
        Assert.Single(all.NotIncluded);

        var alone = await Send(new PrintInterfaceLedgerCommand(Source: InterfaceLedgerSource.StateReports));
        Assert.DoesNotContain(InterfaceLedgerDocument.TellsOfOrders, Notes(alone), StringComparison.Ordinal);
        Assert.Empty(alone.NotIncluded);

        static string Notes(RecordReport paper) => JsonSerializer.Serialize(paper.Sections.SelectMany(s => s.Blocks).OfType<ReportNote>());
    }

    [Fact]
    public async Task Another_agency_s_are_in_neither_place()
    {
        ActAs(UserB, AgencyB);
        await StateReportAsync(1, SentOn(Today));
        ActAs(UserA, AgencyA);
        AsRecordsSupervisor();

        Assert.Empty((await LedgerAsync()).Items);
        Assert.Equivalent(new StateReportsDto([], 0, null, []), await Send(new GetStateReportsQuery()), strict: true);
    }

    [Fact]
    public async Task The_monitor_says_what_each_unfinished_one_waits_for_and_what_was_last_sent()
    {
        // The state answered all of this one, so nothing is left to do about it; it is still the last that went.
        var closed = await StateReportAsync(1, Answered(NibrsSubmissionOutcome.Rejected), month: 10);
        var monitor = await Send(new GetStateReportsQuery());
        Assert.Empty(monitor.Unfinished);
        Assert.Equal((closed, StateReportStep.Answered, Today, 1), (monitor.LastSent!.Id, monitor.LastSent.Step, monitor.LastSent.SentOn, monitor.LastSent.Reports!.Rejected));

        var making = await StateReportAsync(2, made: false);
        await StepIsAsync(making, StateReportStep.Preparing);
        await ChangeAsync(making, s => s.MarkFailed("The build stopped.", Now));
        await StepIsAsync(making, StateReportStep.NotPrepared);
        // Why it failed can name a report: told to who may open it.
        Assert.Equal("The build stopped.", (await Send(new GetStateReportsQuery())).Unfinished[0].Problem);
        AsAuditor();
        Assert.Null((await Send(new GetStateReportsQuery())).Unfinished[0].Problem);
        ActWith(null);
        await ChangeAsync(making, s => s.Discard(UserA, false, Now));

        // Every report in it was kept out, so it has no file and nobody waits to send one.
        var empty = await StateReportAsync(11, s => s.MarkPrepared(null, Now), made: false);
        await StepIsAsync(empty, StateReportStep.NothingToSend);
        AsAuditor();
        Assert.Equal(0, (await LedgerAsync(from: Today, to: Today, source: InterfaceLedgerSource.StateReports)).Items.Count(i => i.Id == empty));
        ActWith(null);
        await ChangeAsync(empty, s => s.Discard(UserA, false, Now));

        var made = await StateReportAsync(3);
        await StepIsAsync(made, StateReportStep.ToSend);
        await ChangeAsync(made, s => s.RecordFileDownloaded(Now));
        await StepIsAsync(made, StateReportStep.NotRecorded);
        Time.Advance(TimeSpan.FromMinutes(1));
        await ChangeAsync(made, s => s.RecordSent(Today, Today, null, UserA, Now));
        await StepIsAsync(made, StateReportStep.AwaitingState);
        Assert.Equal(made, (await Send(new GetStateReportsQuery())).LastSent!.Id);
        await ChangeAsync(made, s => s.Withdraw(UserA, Now));
        monitor = await Send(new GetStateReportsQuery());
        Assert.Empty(monitor.Unfinished);
        Assert.Equal(closed, monitor.LastSent!.Id);

        // Those that wait only for the state can be many: the newest are listed and the others counted.
        for (var n = 4; n <= 10; n++)
            await StateReportAsync(n, SentOn(Today));
        monitor = await Send(new GetStateReportsQuery());
        Assert.Equal(Enumerable.Range(6, 5).Reverse().Select(n => $"November 2026, submission {n}"), monitor.Unfinished.Select(u => u.Name));
        Assert.Equal(2, monitor.MoreUnfinished);

        async Task StepIsAsync(Guid id, StateReportStep step)
        {
            var one = Assert.Single((await Send(new GetStateReportsQuery())).Unfinished);
            Assert.Equal((id, step), (one.Id, one.Step));
        }

        async Task ChangeAsync(Guid id, Action<NibrsSubmission> change)
        {
            await using var db = CreateDb();
            change((await db.NibrsSubmissions.FindAsync(id))!);
            await db.SaveChangesAsync();
        }
    }

    /// <summary>The state can be slow with many: one that the agency itself has to put right is not lost behind them.</summary>
    [Fact]
    public async Task What_the_agency_has_not_sent_is_told_before_what_waits_for_the_state()
    {
        var failed = await StateReportAsync(1, s => s.MarkFailed("The build stopped.", Now), made: false);
        for (var n = 2; n <= 7; n++)
            await StateReportAsync(n, SentOn(Today));
        AsAuditor();

        var monitor = await Send(new GetStateReportsQuery());
        Assert.Equal((failed, StateReportStep.NotPrepared), (monitor.Unfinished[0].Id, monitor.Unfinished[0].Step));
        Assert.Equal(Enumerable.Range(4, 4).Reverse().Select(n => $"November 2026, submission {n}"), monitor.Unfinished.Skip(1).Select(u => u.Name));
        Assert.Equal(2, monitor.MoreUnfinished);
    }

    /// <summary>A month is past due once its due day has passed with nothing recorded as sent, as the submissions' own page says it: by the agency's start month, so not before one is set.</summary>
    [Fact]
    public async Task The_months_past_due_are_told_once_the_agency_said_from_when_it_reports()
    {
        AsAuditor();
        Assert.Empty((await Send(new GetStateReportsQuery())).PastDueMonths);
        await SetSettingAsync(ConfigurationKeys.NibrsSubmissionStartMonth, "2026-09");
        Assert.Equal(["2026-11", "2026-10", "2026-09"], (await Send(new GetStateReportsQuery())).PastDueMonths);
        await StateReportAsync(1, SentOn(Today), month: 10);
        await StateReportAsync(2);
        Assert.Equal(["2026-11", "2026-09"], (await Send(new GetStateReportsQuery())).PastDueMonths);
        // December is due in January.
        Assert.DoesNotContain("2026-12", (await Send(new GetStateReportsQuery())).PastDueMonths);
    }
}
