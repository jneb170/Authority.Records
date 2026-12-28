using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Admin.Queries.GetAuditLogs;
using Modules.Records.Application.Common.Audit;
using Modules.Records.Application.Configurations;
using Modules.Records.Application.Incidents.Nibrs.Queries;
using Modules.Records.Application.Involvements.Commands.LinkNameInvolvement;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Application.Release.Pseudonyms;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using Eds = Modules.Records.Domain.Common.Nibrs.Submission.NibrsResponseLayouts.ErrorDataSet;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// What the audit log tells of the agency's monthly reports to the state (<see cref="AuditLogStateReports"/>): who did what to which month's submission and when,
/// to whoever reads the log; how many reports it holds, only to who holds <c>nibrs.report</c>.
/// </summary>
public sealed class StateReportAuditLogTests : NibrsSubmissionHarness
{
    private static readonly Guid Clerk = Guid.NewGuid();
    private static readonly Guid Auditor = Guid.NewGuid();

    /// <summary>Reads the log as an auditor or as command staff do by default, neither of whom holds <c>nibrs.report</c>.</summary>
    private void AsReader(string role = RoleNames.Auditor)
    {
        Assert.DoesNotContain(Permissions.NibrsReport, RolePermissions.For(role));
        ActAs(Auditor, AgencyA);
        ActInRole(role);
    }

    /// <summary>The same reader in an agency that gave the role <c>nibrs.report</c>.</summary>
    private void AsReaderWhoWorksOnThem(string role = RoleNames.Auditor)
    {
        ActAs(Auditor, AgencyA);
        ActInRole(role, RolePermissions.For(role).Append(Permissions.NibrsReport).ToHashSet(StringComparer.Ordinal));
    }

    private void AsClerk() { ActAs(Clerk, AgencyA); ActInRole(RoleNames.Records); }

    private void AsAdmin() { ActAs(UserA, AgencyA); ActWith(null); }

    private static AuditLogSearchRequest Asked(AuditLogSearchRequest? asked = null) =>
        (asked ?? new()) with { PageSize = 200, FromUtc = DateTime.UtcNow.AddDays(-1), ToUtc = DateTime.UtcNow.AddDays(1) };

    private Task<AuditLogQueryResult> ReadAsync(AuditLogSearchRequest? asked = null) => Send(new GetJurisdictionAuditLogsQuery(Asked(asked)));

    private static string Name(DateOnly month, int sequence) =>
        string.Create(CultureInfo.InvariantCulture, $"NIBRS submission {sequence} for {month:MMMM yyyy}");

    /// <summary>The state's answer that says it has read the month's file, and nothing more.</summary>
    private static byte[] Ending(DateOnly month)
    {
        var record = new StringBuilder(new string(' ', Eds.Layout.Length));
        void Put(NibrsField field, string value)
        {
            for (var i = 0; i < value.Length; i++)
                record[field.Start - 1 + i] = value[i];
        }
        Put(Eds.Year, month.Year.ToString("0000", CultureInfo.InvariantCulture));
        Put(Eds.Month, month.Month.ToString("00", CultureInfo.InvariantCulture));
        Put(Eds.Ori, NibrsResponseLayouts.EndingRecordOri);
        return Encoding.ASCII.GetBytes(record + "\r\n");
    }

    /// <summary>
    /// A month's submission of so many reports from its preparation to its close, with each way its reports are looked at: half of them answered by hand, one by
    /// one, and the rest at once. Returns what the log gained, as the auditor reads it and as somebody who works on the reports does.
    /// </summary>
    private async Task<(NibrsSubmission Submission, List<AuditLogEntryDto> Shown, List<AuditLogEntryDto> Whole)> WorkedAsync(DateOnly month, int reports)
    {
        AsAdmin();
        for (var i = 1; i <= reports; i++)
            await RobberyAsync(At(month.AddDays(i)), $"26-{month:MM}{i:000}");
        AsReaderWhoWorksOnThem();
        var before = (await ReadAsync()).Items.Select(x => x.Id).ToHashSet();

        AsAdmin();
        var submission = await PrepareAsync(month: month);
        Assert.Equal(reports, submission.NewReportCount);
        AsClerk();
        await Send(new GetNibrsSubmissionQuery(submission.Id));
        await Send(new GetNibrsSubmissionItemsQuery(submission.Id, NibrsSubmissionItemFilter.Written));
        await Send(new GetNibrsSubmissionFileQuery(submission.Id));
        DateOnly today;
        await using (var db = CreateDb())
            today = (await AgencyNibrsSettings.GetAsync(db, AgencyA, CancellationToken.None)).Today(DateTime.UtcNow);
        await Send(new RecordNibrsSubmissionSentCommand(submission.Id, today));
        await Send(new GetNibrsSubmittedQueueQuery(NibrsSubmittedQueueKind.AwaitingResponse));
        var response = await Send(new LoadNibrsSubmissionResponseCommand(submission.Id, "answer.txt", Ending(month)));
        await Send(new GetNibrsSubmissionResponseQuery(submission.Id, response.ResponseId));
        foreach (var item in submission.Items.Take(reports / 2))
            await Send(new RecordNibrsSubmissionOutcomeCommand(submission.Id, item.Id, NibrsSubmissionOutcome.Accepted));
        await Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true));
        Assert.Equal(NibrsSubmissionStatus.Closed, (await LoadAsync(submission.Id)).Status);

        AsReader();
        var shown = (await ReadAsync()).Items.Where(x => !before.Contains(x.Id)).ToList();
        AsReaderWhoWorksOnThem();
        var whole = (await ReadAsync()).Items.Where(x => !before.Contains(x.Id)).ToList();
        return (submission, shown, whole);
    }

    /// <summary>All that a row says but whose it is, when it was written and which submission or request it is about.</summary>
    private static List<string> Read(IEnumerable<AuditLogEntryDto> rows, string submission) => rows
        .Select(x => string.Join(" | ", x.Category, x.RecordType, x.RecordNumber, x.ActionType, x.EventType, x.Outcome, x.Severity, x.AggregateVersion, x.AccessOutcome,
            x.Payload, x.Message.Replace(submission, "the submission", StringComparison.Ordinal)))
        .Order(StringComparer.Ordinal)
        .ToList();

    [Fact]
    public async Task A_submission_of_two_reports_and_one_of_four_read_alike_to_who_does_not_work_on_them()
    {
        var earlier = Month.AddMonths(-1);
        await SetUpAgencyAsync(startMonth: earlier);
        var two = await WorkedAsync(earlier, 2);
        var four = await WorkedAsync(Month, 4);

        Assert.Equal(Read(two.Shown, Name(earlier, 1)), Read(four.Shown, Name(Month, 2)));

        // Who did what to which month's submission, and when, is all there.
        var changes = four.Shown.Where(x => x.RecordType == AuditSubjects.NibrsSubmission && x.Category == AuditCategories.Change).ToList();
        Assert.Equal(["Closed", "PreparationRequested", "Prepared", "ResponseLoaded", "Sent"], changes.Select(x => x.ActionType).Order(StringComparer.Ordinal));
        Assert.All(changes, x =>
        {
            Assert.Equal($"{Name(Month, 2)}. {AuditLogStateReports.WithheldMessage}", x.Message);
            Assert.Equal((four.Submission.Id, string.Empty, 0L), (x.AggregateId, x.Payload, x.AggregateVersion));
            var whole = Assert.Single(four.Whole, w => w.Id == x.Id);
            Assert.Equal((whole.OccurredOnUtc, whole.UserId, whole.ActorDisplayName, whole.CorrelationId), (x.OccurredOnUtc, x.UserId, x.ActorDisplayName, x.CorrelationId));
        });
        Assert.All(changes.Where(x => x.ActionType is "Sent" or "ResponseLoaded" or "Closed"), x => Assert.Equal(Clerk, x.UserId));
        // So is who took its file and the state's answer out, without how many reports there were. A list of them has a row for each page.
        Assert.DoesNotContain(four.Shown, x => AuditLogStateReports.ListsOfReports.Contains(x.EventType));
        foreach (var request in new[] { nameof(GetNibrsSubmissionFileQuery), nameof(GetNibrsSubmissionResponseQuery) })
        {
            var looked = Assert.Single(four.Shown, x => x.EventType == request);
            Assert.Equal((AuditLogStateReports.WithheldMessage, string.Empty, (Guid?)Clerk), (looked.Message, looked.Payload, looked.UserId));
        }
        // A look at its page counts nothing, and reads as it does to anybody.
        Assert.Equal(Assert.Single(four.Whole, x => x.EventType == nameof(GetNibrsSubmissionQuery)), Assert.Single(four.Shown, x => x.EventType == nameof(GetNibrsSubmissionQuery)));

        // Who works on them reads it all: the numbers, and the row of each report.
        AssertWhole(two.Whole, 2);
        AssertWhole(four.Whole, 4);

        static void AssertWhole(IReadOnlyList<AuditLogEntryDto> rows, int reports)
        {
            Assert.Contains($"prepared: {reports} new, 0 replaced, 0 deleted, 0 held", Assert.Single(rows, x => x.ActionType == "Prepared").Message, StringComparison.Ordinal);
            Assert.Contains($"\"NewReports\":{reports}", Assert.Single(rows, x => x.ActionType == "Prepared").Payload, StringComparison.OrdinalIgnoreCase);
            Assert.Contains($"({reports} reports", Assert.Single(rows, x => x.ActionType == "Sent").Message, StringComparison.Ordinal);
            Assert.Contains($"closed: {reports} accepted", Assert.Single(rows, x => x.ActionType == "Closed").Message, StringComparison.Ordinal);
            Assert.Contains($": {reports} results", Assert.Single(rows, x => x.EventType == nameof(GetNibrsSubmissionItemsQuery)).Message, StringComparison.Ordinal);
            Assert.Single(rows, x => x.EventType == nameof(GetNibrsSubmittedQueueQuery));
            Assert.Equal(reports, rows.Count(x => x.ActionType == "OutcomeAccepted"));
            Assert.Equal(reports, rows.Count(x => x.EventType == "NibrsReportAccepted"));
            Assert.Equal(reports / 2, rows.Count(x => x.EventType == nameof(RecordNibrsSubmissionOutcomeCommand)));
            // One change for each report: the version alone would say how many.
            Assert.True(rows.Single(x => x.ActionType == "Closed").AggregateVersion >= rows.Single(x => x.ActionType == "Sent").AggregateVersion + reports);
        }
    }

    [Fact]
    public async Task No_filter_search_or_list_to_filter_by_tells_what_the_rows_do_not()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var (submission, _, whole) = await WorkedAsync(Month, 2);
        string[] ofEach = ["OutcomeAccepted", "Accepted"];
        var acceptedTogether = whole.Last(x => x.ActionType == "Closed").CorrelationId;

        AsReader();
        var all = await ReadAsync();
        Assert.Equal(all.Items.Count, all.TotalCount);
        Assert.Contains(AuditSubjects.NibrsSubmission, all.AvailableRecordTypes);
        Assert.DoesNotContain("NibrsReport", all.AvailableRecordTypes);
        Assert.Empty(all.AvailableActionTypes.Intersect(ofEach));
        foreach (var asked in new AuditLogSearchRequest[]
        {
            new(ActionType: "OutcomeAccepted"), new(RecordType: "NibrsReport"), new(SearchText: "2 new"), new(SearchText: "accepted"),
            new(SearchText: "2 results"), new(SearchText: "exported"), new(SearchText: Name(Month, 1)),
        })
        {
            var found = await ReadAsync(asked);
            Assert.Equal((0, 0), (found.TotalCount, found.Items.Count));
        }
        // The month's submission is found by its type, and the request that closed it by its number, with nothing of its reports.
        Assert.Contains((await ReadAsync(new(RecordType: AuditSubjects.NibrsSubmission))).Items, x => x.ActionType == "Prepared" && x.AggregateId == submission.Id);
        Assert.Equal("Closed", Assert.Single((await ReadAsync(new(CorrelationId: acceptedTogether))).Items).ActionType);

        AsReaderWhoWorksOnThem();
        Assert.Equal(2, (await ReadAsync(new(ActionType: "OutcomeAccepted"))).TotalCount);
        Assert.Equal("Prepared", Assert.Single((await ReadAsync(new(SearchText: "2 new"))).Items).ActionType);
        Assert.Subset((await ReadAsync()).AvailableActionTypes.ToHashSet(), ofEach.ToHashSet());

        // The platform's reader holds no permission of an agency.
        ActAs(Guid.NewGuid(), Guid.Empty);
        ActInRole(RoleNames.Super);
        var platform = (await Send(new GetSuperAuditLogsQuery(Asked()))).Items;
        Assert.DoesNotContain(platform, x => x.RecordType == "NibrsReport" || ofEach.Contains(x.ActionType));
        Assert.Equal($"{Name(Month, 1)}. {AuditLogStateReports.WithheldMessage}", Assert.Single(platform, x => x.ActionType == "Prepared").Message);
    }

    /// <summary>
    /// The number filter finds the rows that list a record. An auditor may open no report, and could still try every number and count those that find the file.
    /// </summary>
    [Fact]
    public async Task No_reports_number_finds_the_file_it_was_in()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        await WorkedAsync(Month, 2);
        List<long> numbers;
        await using (var db = CreateDb())
            numbers = await db.Incidents.Select(i => i.RecordNumber).ToListAsync();
        Assert.Equal(2, numbers.Count);
        string[] outOfTheAgency = [nameof(GetNibrsSubmissionFileQuery)];

        foreach (var number in numbers)
        {
            foreach (var type in new[] { AuditSubjects.Incident, null })
            {
                var asked = new AuditLogSearchRequest(RecordNumber: number, SubjectRecordType: type);
                foreach (var role in new[] { RoleNames.Auditor, RoleNames.Command })
                {
                    AsReader(role);
                    var found = await ReadAsync(asked);
                    Assert.NotEmpty(found.Items); // its own rows
                    Assert.DoesNotContain(found.Items, x => x.RecordType == AuditSubjects.NibrsSubmission || AuditLogStateReports.OfManyReports.Contains(x.EventType));
                }
                AsReaderWhoWorksOnThem();
                Assert.Subset((await ReadAsync(asked)).Items.Select(x => x.EventType).ToHashSet(), outOfTheAgency.ToHashSet());
            }
        }
    }

    /// <summary>That something was refused, to whom and when, is told; its code can say that every report is held, or one for a court order.</summary>
    [Fact]
    public async Task Why_something_was_refused_to_a_submission_is_withheld_and_that_it_was_is_not()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        await RobberyAsync(At(Day(3)), "26-0001");
        var submission = await PrepareAsync();
        AsClerk();
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new RecordNibrsSubmissionSentCommand(submission.Id, Month.AddYears(-1))));

        async Task<AuditLogEntryDto> RowAsync() =>
            Assert.Single((await ReadAsync(new(RecordType: AuditSubjects.NibrsSubmission))).Items, x => x.EventType == nameof(RecordNibrsSubmissionSentCommand));
        AsReaderWhoWorksOnThem();
        var whole = await RowAsync();
        Assert.Contains(refused.Code, whole.Payload, StringComparison.Ordinal);
        AsReader();
        Assert.Equal(whole with { Payload = string.Empty }, await RowAsync());
        Assert.Equal((AuditOutcomes.Rejected, (Guid?)Clerk), (whole.Outcome, whole.UserId));
    }

    [Fact]
    public async Task Why_one_failed_and_that_none_was_to_be_reported_are_withheld_and_that_one_was_discarded_is_not()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var zero = await RequestAsync(zeroReport: true);
        await using (var db = CreateDb())
        {
            (await db.NibrsSubmissions.SingleAsync(s => s.Id == zero)).MarkFailed("The agency's ORI changed since this submission was asked for.", DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        await DiscardAsync(zero);
        var plain = await RequestAsync(Month.AddMonths(-1));

        AsReader();
        var rows = (await ReadAsync(new(RecordType: AuditSubjects.NibrsSubmission))).Items;
        AuditLogEntryDto Row(Guid submission, string action) => Assert.Single(rows, x => x.AggregateId == submission && x.ActionType == action);
        Assert.Equal($"{Name(Month, 1)}. {AuditLogStateReports.WithheldMessage}", Row(zero, "Failed").Message);
        Assert.Equal($"{Name(Month, 1)}. {AuditLogStateReports.WithheldMessage}", Row(zero, "PreparationRequested").Message);
        Assert.Equal($"{Name(Month.AddMonths(-1), 2)}. {AuditLogStateReports.WithheldMessage}", Row(plain, "PreparationRequested").Message);
        Assert.All(rows.Where(x => x.ActionType != "Discarded"), x => Assert.Equal(string.Empty, x.Payload));
        Assert.Equal($"{Name(Month, 1)} discarded.", Row(zero, "Discarded").Message);
        Assert.NotEmpty(Row(zero, "Discarded").Payload);

        AsReaderWhoWorksOnThem();
        rows = (await ReadAsync(new(RecordType: AuditSubjects.NibrsSubmission))).Items;
        Assert.Contains("ORI changed", Row(zero, "Failed").Message, StringComparison.Ordinal);
        Assert.Contains("with a zero report", Row(zero, "PreparationRequested").Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A file taken out opens every restricted record in it, on one row that counts them. Command staff, who may open them and are shown such rows, are not told
    /// by it how many of the month's reports are of that kind.
    /// </summary>
    [Fact]
    public async Task How_many_restricted_records_a_file_holds_is_withheld_too()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robberies = new[] { await RobberyAsync(At(Day(3)), "26-R001"), await RobberyAsync(At(Day(4)), "26-R002") };
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive });
        foreach (var robbery in robberies)
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, robbery, RestrictionCategories.Sensitive, "Informant."));
        AsAdmin();
        var submission = await PrepareAsync();
        AsClerk();
        await Send(new GetNibrsSubmissionFileQuery(submission.Id));

        AsReaderWhoWorksOnThem(RoleNames.Command);
        var opened = Assert.Single((await ReadAsync()).Items, x => x.EventType == IRestrictedRecordAccessLog.Opened);
        Assert.Matches(new Regex("^Opened restricted incident \\d+ and 1 more "), opened.Message);
        List<long> numbers;
        await using (var db = CreateDb())
            numbers = await db.Incidents.Select(i => i.RecordNumber).ToListAsync();
        Assert.Equal(2, numbers.Count);
        Assert.Contains(opened.RecordNumber!.Value, numbers);
        foreach (var number in numbers)
            Assert.Contains((await ReadAsync(new(RecordNumber: number))).Items, x => x.Id == opened.Id);

        // Nor which one it is filed under: the entry of the file is beside it, with the same request.
        foreach (var role in new[] { RoleNames.Command, RoleNames.Auditor })
        {
            AsReader(role);
            var shown = Assert.Single((await ReadAsync()).Items, x => x.Id == opened.Id);
            Assert.Equal((AuditLogStateReports.WithheldMessage, string.Empty), (shown.Message, shown.Payload));
            Assert.Equal((null, null, Guid.Empty), (shown.RecordNumber, shown.NavigationUrl, shown.AggregateId));
            Assert.Equal((opened.UserId, opened.OccurredOnUtc, opened.EventType, opened.CorrelationId), (shown.UserId, shown.OccurredOnUtc, shown.EventType, shown.CorrelationId));
            foreach (var number in numbers)
            {
                foreach (var type in new[] { AuditSubjects.Incident, null })
                    Assert.DoesNotContain((await ReadAsync(new(RecordNumber: number, SubjectRecordType: type))).Items, x => x.Id == opened.Id);
            }
        }
    }

    /// <summary>
    /// The entry of a restricted record that a file opened is filed under the first of them. That the record was deleted since, which is why its report is one to
    /// delete, or that a victim on it has a pseudonym, would say which it is, and of what kind.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Nothing_marked_on_the_restricted_record_a_file_opened_shows_on_its_entry(bool deleted)
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(3)), "26-R001");
        if (!deleted)
        {
            await SetAsync(ConfigurationKeys.PseudonymOnScreens, PseudonymScreens.On);
            var victim = await CreateNameAsync("Marlowe", "Dana", new DateTime(1980, 6, 1));
            var involvement = await Send(new LinkNameInvolvementCommand(
                InvolvementOwnerTypes.Incident, robbery, victim, await RoleAsync(PicklistTypes.NameInvolvementRole, "Victim")));
            await Send(new RecordVictimPseudonymCommand(involvement, "D.M.", VictimPseudonyms.SexOffense, null, new DateOnly(2026, 6, 10)));
        }
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive });
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, robbery, RestrictionCategories.Sensitive, "Informant."));
        AsAdmin();
        var submission = await PrepareAsync();
        AsClerk();
        await Send(new GetNibrsSubmissionFileQuery(submission.Id));
        if (deleted)
        {
            await using var db = CreateDb();
            Assert.Equal(1, await db.Incidents.IgnoreQueryFilters().Where(i => i.Id == robbery).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, true)));
            Assert.Equal(1, await db.IncidentReadModels.IgnoreQueryFilters().Where(i => i.Id == robbery).ExecuteUpdateAsync(s => s.SetProperty(i => i.IsDeleted, true)));
        }

        AsReaderWhoWorksOnThem(RoleNames.Command);
        var whole = Assert.Single((await ReadAsync()).Items, x => x.EventType == IRestrictedRecordAccessLog.Opened);
        Assert.True(deleted ? whole.RecordDeleted : whole.VictimPseudonymWithheld);
        foreach (var role in new[] { RoleNames.Command, RoleNames.Auditor })
        {
            AsReader(role);
            var shown = Assert.Single((await ReadAsync()).Items, x => x.Id == whole.Id);
            Assert.Equal((AuditLogStateReports.WithheldMessage, string.Empty), (shown.Message, shown.Payload));
            Assert.Equal((false, false, false), (shown.RecordDeleted, shown.RecordRestricted, shown.VictimPseudonymWithheld));
        }
    }

    /// <summary>
    /// What the state did with a report is refused by hand while the report is in a submission it has not answered. The entry names the record, and why it was
    /// refused would say that the record is in the month's file.
    /// </summary>
    [Fact]
    public async Task Why_an_acceptance_or_a_deletion_by_hand_was_refused_is_withheld()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(3)), "26-0001");
        await AcceptIncidentAsync(robbery);
        await SetVictimAgeAsync(robbery, "41");
        Assert.Equal(1, (await PrepareAsync()).ReplacementCount);
        AsClerk();
        var fingerprint = (await Send(new GetIncidentNibrsQuery(robbery))).ReportStatus!.CurrentFingerprint!;
        const string pending = "nibrs.report.pending-at-state";
        Assert.Equal(pending, (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RecordNibrsAcceptanceCommand(NibrsReportSourceKind.Incident, robbery, fingerprint, AcceptedOn, null)))).Code);
        Assert.Equal(pending, (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, robbery, AcceptedOn)))).Code);

        foreach (var request in new[] { nameof(RecordNibrsAcceptanceCommand), nameof(RecordNibrsDeletionCommand) })
        {
            AsReaderWhoWorksOnThem(RoleNames.Command);
            var whole = Assert.Single((await ReadAsync()).Items, x => x.EventType == request);
            Assert.Equal((AuditOutcomes.Rejected, robbery), (whole.Outcome, whole.AggregateId));
            Assert.Contains(pending, whole.Payload, StringComparison.Ordinal);
            AsReader(RoleNames.Command);
            Assert.Equal(whole with { Payload = string.Empty }, Assert.Single((await ReadAsync()).Items, x => x.Id == whole.Id));
            AsReader();
            Assert.Equal(string.Empty, Assert.Single((await ReadAsync()).Items, x => x.Id == whole.Id).Payload);
        }
    }

    /// <summary>Such a request has an entry of its own only when it changed no report, so that there is one would say that there was none to change.</summary>
    [Fact]
    public async Task A_request_for_all_the_reports_that_changed_none_is_not_listed()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var (submission, _, _) = await WorkedAsync(Month, 2);
        AsClerk();
        Assert.Equal(0, (await Send(new AcceptRemainingNibrsItemsCommand(submission.Id, StateReportedNothingElse: true))).AcceptedCount);
        Assert.Equal(0, (await Send(new RecheckNibrsReportsCommand())).Changed);

        foreach (var request in new[] { nameof(AcceptRemainingNibrsItemsCommand), nameof(RecheckNibrsReportsCommand) })
        {
            AsReaderWhoWorksOnThem();
            Assert.Single((await ReadAsync()).Items, x => x.EventType == request);
            AsReader();
            Assert.DoesNotContain((await ReadAsync()).Items, x => x.EventType == request);
        }
    }

    /// <summary>A month asked for with a report added by name, and refused, has an entry filed under that report.</summary>
    [Fact]
    public async Task Which_report_was_added_by_name_to_a_month_is_neither_shown_nor_found()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(3)), "26-0001");
        long number;
        await using (var db = CreateDb())
            number = await db.Incidents.Where(i => i.Id == robbery).Select(i => i.RecordNumber).SingleAsync();
        AsClerk();
        var beforeTheFirst = Month.AddMonths(-2);
        await Assert.ThrowsAsync<DomainException>(() => Send(new PrepareNibrsSubmissionCommand(
            beforeTheFirst.Year, beforeTheFirst.Month, Include: [new NibrsReportSource(NibrsReportSourceKind.Incident, robbery)])));

        const string request = nameof(PrepareNibrsSubmissionCommand);
        AsReaderWhoWorksOnThem(RoleNames.Command);
        var whole = Assert.Single((await ReadAsync()).Items, x => x.EventType == request);
        Assert.Equal((AuditOutcomes.Rejected, robbery), (whole.Outcome, whole.AggregateId));
        Assert.Contains((await ReadAsync(new(RecordNumber: number))).Items, x => x.Id == whole.Id);

        foreach (var role in new[] { RoleNames.Command, RoleNames.Auditor })
        {
            AsReader(role);
            var shown = Assert.Single((await ReadAsync()).Items, x => x.EventType == request);
            Assert.Equal((null, null, Guid.Empty), (shown.RecordNumber, shown.NavigationUrl, shown.AggregateId));
            Assert.Equal((AuditLogStateReports.WithheldMessage, string.Empty, (Guid?)Clerk), (shown.Message, shown.Payload, shown.UserId));
            Assert.DoesNotContain((await ReadAsync(new(RecordNumber: number))).Items, x => x.Id == whole.Id);
        }
    }

    /// <summary>An attempt that showed and named no report counts none: who was refused a list of them, the file or a new month is told with what was tried.</summary>
    [Fact]
    public async Task A_refused_look_at_the_reports_or_the_file_is_listed_and_says_what_was_tried()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        await RobberyAsync(At(Day(3)), "26-0001");
        var submission = await PrepareAsync();
        ActAs(Clerk, AgencyA);
        ActInRole(RoleNames.Officer);
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetNibrsSubmissionItemsQuery(submission.Id, NibrsSubmissionItemFilter.Written)));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetNibrsSubmissionFileQuery(submission.Id)));
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new PrepareNibrsSubmissionCommand(Month.Year, Month.Month)));

        AsReader();
        var all = (await ReadAsync()).Items;
        var found = (await ReadAsync(new(SearchText: "Refused"))).Items;
        foreach (var request in new[] { nameof(GetNibrsSubmissionItemsQuery), nameof(GetNibrsSubmissionFileQuery), nameof(PrepareNibrsSubmissionCommand) })
        {
            var refused = Assert.Single(all, x => x.EventType == request);
            Assert.Equal((AuditOutcomes.Denied, (Guid?)Clerk, string.Empty), (refused.Outcome, refused.UserId, refused.Payload));
            Assert.StartsWith("Refused (no permission): ", refused.Message, StringComparison.Ordinal);
            Assert.Contains(found, x => x.Id == refused.Id);
        }
    }

    /// <summary>An identifier is looked up in the message and the payload, so it finds no entry whose are withheld.</summary>
    [Fact]
    public async Task No_identifier_finds_an_entry_whose_text_is_withheld()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var submission = await RequestAsync();
        await using (var db = CreateDb())
        {
            (await db.NibrsSubmissions.SingleAsync(s => s.Id == submission)).MarkFailed($"A report names [SSN:{OneToken.Token}].", DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        var asked = new AuditLogSearchRequest(IdentifierKind: nameof(AuditIdentifier.SocialSecurityNumber), Identifier: "123-45-6789");
        AsReaderWhoWorksOnThem();
        Assert.Equal("Failed", Assert.Single((await ReadAsync(asked)).Items).ActionType);
        AsReader();
        Assert.Empty((await ReadAsync(asked)).Items);
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.AddSingleton<IAuditIdentifierTokenLookup, OneToken>();
    }

    /// <summary>The one token every identifier has here.</summary>
    private sealed class OneToken : IAuditIdentifierTokenLookup
    {
        public const string Token = "idt-bbbbbbbb-cccccccccccccccccccccccc";

        public Task<IReadOnlyList<string>> TokensForAsync(AuditIdentifier identifier, string value, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>([Token]);
    }
}
