using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Nibrs.Reports;
using Modules.Records.Application.Nibrs.Submissions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Common.Nibrs.Submission;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Nibrs;

/// <summary>
/// The command surface of a month's NIBRS submission (roadmap 1.15 PR 4b): Prepare and Discard under <c>nibrs.submit</c>,
/// with D17's one unsent submission per agency, a failed month prepared anew (owner ruling 6 on #634), the clerk's additions
/// kept with the request so a run after a crash builds the same items (ruling 2), the zero report refused up front (D20);
/// the three read queries under <c>nibrs.report</c>, which list only the items whose source the reader may read and reduce
/// the held rules about an arrestee or property; and a Group B report held while its arrest awaits review (ruling 4).
/// </summary>
public sealed class NibrsSubmissionCommandTests : NibrsSubmissionHarness
{
    private Task<Guid> PrepareCommandAsync(DateOnly? month = null, bool zeroReport = false, IReadOnlyList<NibrsReportSource>? include = null,
        Guid? includeRejectedFrom = null)
    {
        var m = month ?? Month;
        return Send(new PrepareNibrsSubmissionCommand(m.Year, m.Month, zeroReport, include, includeRejectedFrom));
    }

    private static async Task<string> RefusedAsync(Func<Task> act) => (await Assert.ThrowsAsync<DomainException>(act)).Code;

    [Fact]
    public async Task Prepare_needs_nibrs_submit_and_the_clerks_additions_survive_a_crash()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var referred = await RobberyAsync(At(Day(14)), "26-C0001");
        await AcceptIncidentAsync(referred);
        await Send(new RecordNibrsDeletionCommand(NibrsReportSourceKind.Incident, referred, AcceptedOn.AddDays(1)));

        // The administrator manages the agency but does not hold nibrs.submit (restricted access, D23); the records clerk does.
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => PrepareCommandAsync());
        ActInRole(RoleNames.Records);
        var id = await PrepareCommandAsync(include: [new NibrsReportSource(NibrsReportSourceKind.Incident, referred)]);

        var requested = await LoadAsync(id);
        Assert.Equal(NibrsSubmissionStatus.Preparing, requested.Status);
        Assert.Equal(1, requested.Sequence);
        Assert.Equal(UserA, requested.PreparedByUserId);
        Assert.Equal([new NibrsReportSource(NibrsReportSourceKind.Incident, referred)], requested.IncludedReportList);

        // A run that saved part of its work and stopped: the next one builds it again, the clerk's addition kept.
        await using (var db = CreateDb())
        {
            var submission = await db.NibrsSubmissions.SingleAsync(s => s.Id == id);
            submission.AddItem(new NibrsSubmissionEntry
            {
                Action = NibrsSubmissionAction.Report, SourceKind = NibrsReportSourceKind.Incident, SourceId = Guid.NewGuid(), SourceRecordNumber = 1,
                HoldReasons = ["Left by a run that stopped."],
            });
            await db.SaveChangesAsync();
        }
        Assert.Equal(1, await RunWorkerAsync());

        var rebuilt = await LoadAsync(id);
        Assert.Equal(NibrsSubmissionStatus.Prepared, rebuilt.Status);
        var item = Assert.Single(rebuilt.Items);
        Assert.Equal(referred, item.SourceId);
        Assert.False(item.Held, item.HoldReasons); // added: reported anew, not listed
    }

    [Fact]
    public async Task One_unsent_submission_a_prepared_one_replaced_until_its_file_is_downloaded()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        await RobberyAsync(At(Day(3)), "26-C0101");
        ActInRole(RoleNames.Records);

        var first = await PrepareCommandAsync();
        Assert.Equal("nibrs.submission.in-progress", await RefusedAsync(() => PrepareCommandAsync()));
        Assert.Equal(1, await RunWorkerAsync());

        // Prepared and never downloaded: preparing again replaces it (D17), its discard a change of its own.
        var second = await PrepareCommandAsync();
        Assert.Equal(NibrsSubmissionStatus.Discarded, (await LoadAsync(first)).Status);
        Assert.Equal(2, (await LoadAsync(second)).Sequence);
        Assert.Equal(1, await RunWorkerAsync());

        // Once downloaded it may be at the state: recorded as sent, or discarded confirming it was not uploaded.
        await using (var db = CreateDb())
        {
            (await db.NibrsSubmissions.SingleAsync(s => s.Id == second)).RecordFileDownloaded(DateTime.UtcNow);
            await db.SaveChangesAsync();
        }
        Assert.Equal("nibrs.submission.unsent-file-downloaded", await RefusedAsync(() => PrepareCommandAsync()));
        Assert.Equal(NibrsSubmissionStatus.Prepared, (await LoadAsync(second)).Status);
        Assert.Equal("nibrs.submission.unsent-file-downloaded", await RefusedAsync(() => Send(new DiscardNibrsSubmissionCommand(second))));
        await Send(new DiscardNibrsSubmissionCommand(second, ConfirmedNotUploaded: true));
        Assert.Equal(NibrsSubmissionStatus.Discarded, (await LoadAsync(second)).Status);

        var third = await PrepareCommandAsync();
        Assert.Equal(3, (await LoadAsync(third)).Sequence);
    }

    [Fact]
    public async Task Prepare_on_a_month_whose_submission_failed_discards_it_and_asks_again()
    {
        // No start month: the worker fails both requests, each with its reason.
        await SetAsync(ConfigurationKeys.AgencyOri, Ori);
        var failedHere = await RequestAsync(month: Month);
        Assert.Equal(1, await RunWorkerAsync());
        var failedEarlier = await RequestAsync(month: Month.AddMonths(-1));
        Assert.Equal(1, await RunWorkerAsync());
        Assert.Equal(NibrsSubmissionStatus.Failed, (await LoadAsync(failedHere)).Status);

        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        ActInRole(RoleNames.Records);
        var again = await PrepareCommandAsync();

        Assert.Equal(NibrsSubmissionStatus.Discarded, (await LoadAsync(failedHere)).Status);
        Assert.Equal(NibrsSubmissionStatus.Failed, (await LoadAsync(failedEarlier)).Status); // another month's: left for the clerk
        Assert.Equal(NibrsSubmissionStatus.Preparing, (await LoadAsync(again)).Status);

        // A failed submission is discarded by hand as well.
        await Send(new DiscardNibrsSubmissionCommand(failedEarlier));
        Assert.Equal(NibrsSubmissionStatus.Discarded, (await LoadAsync(failedEarlier)).Status);
    }

    [Fact]
    public async Task Prepare_refuses_a_month_outside_the_agencys_range_and_rejected_reports_from_a_submission_not_sent()
    {
        await SetAsync(ConfigurationKeys.AgencyOri, Ori);
        ActInRole(RoleNames.Records);
        Assert.Equal("nibrs.submission.start-month-unset", await RefusedAsync(() => PrepareCommandAsync()));

        ActWith(null);
        await SetUpAgencyAsync(startMonth: Month);
        ActInRole(RoleNames.Records);
        Assert.Equal("nibrs.submission.month-out-of-range", await RefusedAsync(() => PrepareCommandAsync(Month.AddMonths(-1))));
        Assert.Equal("nibrs.submission.month-out-of-range", await RefusedAsync(() => PrepareCommandAsync(Month.AddMonths(3))));
        Assert.Equal("nibrs.submission.include-from-not-sent", await RefusedAsync(() => PrepareCommandAsync(includeRejectedFrom: Guid.NewGuid())));

        // A prepared submission is not one the state answered either.
        var prepared = await PrepareCommandAsync();
        Assert.Equal(1, await RunWorkerAsync());
        Assert.Equal("nibrs.submission.include-from-not-sent", await RefusedAsync(() => PrepareCommandAsync(includeRejectedFrom: prepared)));
        Assert.Equal(NibrsSubmissionStatus.Prepared, (await LoadAsync(prepared)).Status);
    }

    [Fact]
    public async Task A_zero_report_is_refused_up_front_when_the_month_has_a_report()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        await DisorderlyConductArrestAsync(At(Month.AddMonths(-1).AddDays(4)), "26-C0201");
        ActInRole(RoleNames.Records);

        // Nothing in M: asked for and allowed.
        var empty = await PrepareCommandAsync(zeroReport: true);
        Assert.True((await LoadAsync(empty)).ZeroReportRequested);
        await Send(new DiscardNibrsSubmissionCommand(await FailItAsync(empty)));

        // A Group B arrest in the month before: 029.
        var arrest = await RefusedZeroReportAsync(Month.AddMonths(-1));
        Assert.Equal(ZeroReportRefusals.ArrestInMonth, arrest);

        // An incident dated in M, reportable and never accepted: 028. The request is refused whole, so the prepared
        // submission it would have replaced stays.
        ActWith(null);
        var robbery = await RobberyAsync(At(Day(20)), "26-C0202");
        ActInRole(RoleNames.Records);
        var prepared = await PrepareCommandAsync();
        Assert.Equal(1, await RunWorkerAsync());
        Assert.Equal(ZeroReportRefusals.IncidentInMonth, await RefusedZeroReportAsync(Month));
        Assert.Equal(NibrsSubmissionStatus.Prepared, (await LoadAsync(prepared)).Status);
        await Send(new DiscardNibrsSubmissionCommand(prepared));

        // Accepted since: the state holds it, so still 028.
        ActWith(null);
        await AcceptIncidentAsync(robbery);
        ActInRole(RoleNames.Records);
        Assert.Equal(ZeroReportRefusals.IncidentInMonth, await RefusedZeroReportAsync(Month));
        Assert.Empty((await LoadAllAsync()).Where(s => s.Status == NibrsSubmissionStatus.Preparing)); // refused whole
    }

    private async Task<string> RefusedZeroReportAsync(DateOnly month)
    {
        var refusal = await Assert.ThrowsAsync<DomainException>(() => PrepareCommandAsync(month, zeroReport: true));
        Assert.Equal("nibrs.submission.zero-report-not-allowed", refusal.Code);
        return refusal.Message;
    }

    /// <summary>Fails a submission preparing, as the worker would, so it can be discarded by hand.</summary>
    private async Task<Guid> FailItAsync(Guid id)
    {
        await using var db = CreateDb();
        (await db.NibrsSubmissions.SingleAsync(s => s.Id == id)).MarkFailed("Stopped for the test.", DateTime.UtcNow);
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<List<NibrsSubmission>> LoadAllAsync()
    {
        await using var db = CreateDb();
        return await db.NibrsSubmissions.IgnoreQueryFilters().AsNoTracking().ToListAsync();
    }

    [Fact]
    public async Task Discard_refuses_a_sent_submission_and_never_reaches_another_agencys()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        await RobberyAsync(At(Day(3)), "26-C0301");
        ActInRole(RoleNames.Records);
        var id = await PrepareCommandAsync();
        Assert.Equal(1, await RunWorkerAsync());

        ActAs(UserB, AgencyB);
        var other = await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new DiscardNibrsSubmissionCommand(id)));
        Assert.Equal(NibrsSubmissionCommandSupport.NotFound, other.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new GetNibrsSubmissionQuery(id)));
        Assert.Empty((await Send(new GetNibrsSubmissionsQuery())).Items);
        ActAs(UserA, AgencyA);

        await RecordSentAsync(id);
        Assert.Equal("nibrs.submission.wrong-status", await RefusedAsync(() => Send(new DiscardNibrsSubmissionCommand(id))));

        // Sent, it is one the clerk may add the rejected reports of, kept on the next submission.
        var next = await PrepareCommandAsync(includeRejectedFrom: id);
        Assert.Equal(id, (await LoadAsync(next)).IncludeRejectedFrom);
    }

    [Fact]
    public async Task The_queries_show_the_agencys_submissions_and_only_the_items_a_reader_may_read()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var plain = await RobberyAsync(At(Day(3)), "26-C0401");
        var sensitive = await RobberyAsync(At(Day(4)), "26-C0402");
        ActWith(new HashSet<string> { Permissions.IncidentRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive });
        await Send(new Modules.Records.Application.Restrictions.RestrictRecordCommand(
            RestrictableRecordTypes.Incident, sensitive, Modules.Records.Application.Restrictions.RestrictionCategories.Sensitive, "Informant."));
        ActInRole(RoleNames.Records);
        var id = await PrepareCommandAsync();
        Assert.Equal(1, await RunWorkerAsync());

        var list = await Send(new GetNibrsSubmissionsQuery());
        var summary = Assert.Single(list.Items);
        Assert.Equal((id, Month.Year, Month.Month, NibrsSubmissionStatus.Prepared, 2), (summary.Id, summary.ReportingYear, summary.ReportingMonth, summary.Status, summary.NewReportCount));

        // Another reader of incidents in the agency, without the sensitive grant (the user who restricted it keeps access): one
        // item shown, the other counted, never named.
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(new HashSet<string> { Permissions.NibrsReport, Permissions.IncidentRead });
        var page = await Send(new GetNibrsSubmissionQuery(id));
        Assert.Equal((1, 1), (page.ItemsShown, page.ItemsNotShown));
        Assert.True(page.HasFile);
        var items = await Send(new GetNibrsSubmissionItemsQuery(id));
        Assert.Equal(plain, Assert.Single(items.Items).SourceId);
        Assert.Equal(1, items.TotalCount);

        // Without incident.read: none of them.
        ActWith(new HashSet<string> { Permissions.NibrsReport, Permissions.ArrestRead });
        Assert.Empty((await Send(new GetNibrsSubmissionItemsQuery(id))).Items);
        Assert.Equal((0, 2), ((await Send(new GetNibrsSubmissionQuery(id))).ItemsShown, (await Send(new GetNibrsSubmissionQuery(id))).ItemsNotShown));

        // Without nibrs.report: refused.
        ActWith(new HashSet<string> { Permissions.IncidentRead });
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => Send(new GetNibrsSubmissionsQuery()));
    }

    [Fact]
    public async Task Held_rules_and_reasons_about_an_arrestee_or_property_are_reduced_for_a_reader_who_may_not_open_them()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(3)), "26-C0501");
        var listed = await RobberyAsync(At(Day(4)), "26-C0502");
        var arrest = await DisorderlyConductArrestAsync(At(Day(5)), "26-C0503");

        // An item held as the writer and the check hold one: the check's errors, the writer's refusals about the arrestee (605)
        // and the property (305), each held with its segment, with the arrest behind it; and one listed for the clerk to add.
        var arresteeRefusal = NibrsHoldReasons.Refused(new NibrsWriteRefusal(
            NibrsSegments.Arrestee, "605", "DE 42 Arrest Date on an Arrestee Segment is after the month this submission reports."));
        var propertyRefusal = NibrsHoldReasons.Refused(new NibrsWriteRefusal(
            NibrsSegments.Property, "305", "DE 17 Date Recovered is after the month this submission reports."));
        // One about a victim, shown to every reader whatever its words; and one held before refusals carried their segment,
        // told only to a reader who may open the arrestees and read property (the owner's answer on #644, question 3).
        var victimRefusal = NibrsHoldReasons.Refused(new NibrsWriteRefusal(
            NibrsSegments.Victim, null, "Level 4 Victim (0141): the victim is related to 11 offenders; the segment holds 10."));
        const string unlabelled = "DE 3 Incident Date is after the month this submission reports.";
        Guid id;
        await using (var db = CreateDb())
        {
            var submission = new NibrsSubmissionFactory().Prepare(
                JurisdictionId, AgencyA, Month.Year, Month.Month, 1, NibrsSubmissionFormat.TexasDpsFlatFile, Ori, false, false,
                MonthEnd.AddDays(5), UserA);
            submission.AddItem(new NibrsSubmissionEntry
            {
                Action = NibrsSubmissionAction.Report, SourceKind = NibrsReportSourceKind.Incident, SourceId = robbery, SourceRecordNumber = 1,
                ContributingRecords = [new NibrsContributingRecord(NibrsReportSourceKind.Arrest, arrest)],
                HoldReasons = [NibrsHoldReasons.CheckErrors(3), arresteeRefusal, propertyRefusal, victimRefusal, unlabelled],
                HeldRules = ["101", "605", "305", "RMS-999"], // the last known to neither the check nor the writers
            });
            submission.AddItem(new NibrsSubmissionEntry
            {
                Action = NibrsSubmissionAction.Report, SourceKind = NibrsReportSourceKind.Incident, SourceId = listed, SourceRecordNumber = 2,
                HoldReasons = [NibrsHoldReasons.RejectedUnchanged],
            });
            submission.MarkPrepared(null, DateTime.UtcNow);
            db.NibrsSubmissions.Add(submission);
            await db.SaveChangesAsync();
            id = submission.Id;
        }

        async Task<NibrsSubmissionItemDto> ItemAsync() =>
            (await Send(new GetNibrsSubmissionItemsQuery(id, NibrsSubmissionItemFilter.Held))).Items.Single(i => i.SourceId == robbery);

        ActWith(new HashSet<string> { Permissions.NibrsReport, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.PropertyRead });
        var everything = await ItemAsync();
        Assert.Equal([NibrsHoldReasons.CheckErrors(3), arresteeRefusal, propertyRefusal, victimRefusal, unlabelled], everything.HoldReasons);
        Assert.Equal(["101", "605", "305", "RMS-999"], everything.HeldRules);
        Assert.Equal(0, everything.HeldRulesNotShown);

        ActWith(new HashSet<string> { Permissions.NibrsReport, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead });
        var noProperty = await ItemAsync();
        Assert.Equal(
            [NibrsHoldReasons.CheckErrors(3), arresteeRefusal, victimRefusal, NibrsHeldDetail.PropertyWithheld, NibrsHeldDetail.OtherWithheld],
            noProperty.HoldReasons);
        Assert.Equal(["101", "605"], noProperty.HeldRules);
        Assert.Equal(2, noProperty.HeldRulesNotShown);

        ActWith(new HashSet<string> { Permissions.NibrsReport, Permissions.IncidentRead });
        var incidentOnly = await ItemAsync();
        Assert.Equal(
            [NibrsHoldReasons.CheckErrors(3), victimRefusal, NibrsHeldDetail.ArresteeWithheld, NibrsHeldDetail.PropertyWithheld, NibrsHeldDetail.OtherWithheld],
            incidentOnly.HoldReasons);
        Assert.Equal(["101"], incidentOnly.HeldRules);
        Assert.Equal(3, incidentOnly.HeldRulesNotShown);
        Assert.DoesNotContain(incidentOnly.HoldReasons, r => r.Contains("DE 42", StringComparison.Ordinal) || r.Contains("DE 17", StringComparison.Ordinal)
            || r.Contains("DE 3 ", StringComparison.Ordinal));

        // The list the clerk adds from.
        var adds = await Send(new GetNibrsSubmissionItemsQuery(id, NibrsSubmissionItemFilter.Listed));
        var add = Assert.Single(adds.Items);
        Assert.Equal(listed, add.SourceId);
        Assert.True(add.RejectedUnchanged);
        Assert.False(add.DeletedAtState);
        Assert.Empty((await Send(new GetNibrsSubmissionItemsQuery(id, NibrsSubmissionItemFilter.Written))).Items);
    }

    [Fact]
    public async Task Items_follow_the_readers_scopes_and_an_arrest_hidden_from_them_reduces_what_holds_the_incident()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var robbery = await RobberyAsync(At(Day(3)), "26-C0701");
        var arrest = await DisorderlyConductArrestAsync(At(Day(5)), "26-C0702");

        // Written by user A: the incident held by an arrestee rule, with the arrest behind it; the arrest's Group B report held
        // for its review.
        var arresteeRefusal = NibrsHoldReasons.Refused(new NibrsWriteRefusal(
            NibrsSegments.Arrestee, "605", "DE 42 Arrest Date on an Arrestee Segment is after the month this submission reports."));
        Guid id;
        await using (var db = CreateDb())
        {
            var submission = new NibrsSubmissionFactory().Prepare(
                JurisdictionId, AgencyA, Month.Year, Month.Month, 1, NibrsSubmissionFormat.TexasDpsFlatFile, Ori, false, false,
                MonthEnd.AddDays(5), UserA);
            submission.AddItem(new NibrsSubmissionEntry
            {
                Action = NibrsSubmissionAction.Report, SourceKind = NibrsReportSourceKind.Incident, SourceId = robbery, SourceRecordNumber = 1,
                ContributingRecords = [new NibrsContributingRecord(NibrsReportSourceKind.Arrest, arrest)],
                HoldReasons = [NibrsHoldReasons.CheckErrors(2), arresteeRefusal],
                HeldRules = ["101", "605"],
            });
            submission.AddItem(new NibrsSubmissionEntry
            {
                Action = NibrsSubmissionAction.Report, SourceKind = NibrsReportSourceKind.Arrest, SourceId = arrest, SourceRecordNumber = 2,
                HoldReasons = [NibrsHoldReasons.ArrestAwaitsApproval],
            });
            submission.MarkPrepared(null, DateTime.UtcNow);
            db.NibrsSubmissions.Add(submission);
            await db.SaveChangesAsync();
            id = submission.Id;
        }

        var reads = new HashSet<string>
        {
            Permissions.NibrsReport, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.PropertyRead,
        };
        async Task<List<NibrsSubmissionItemDto>> ItemsAsync() => (await Send(new GetNibrsSubmissionItemsQuery(id))).Items.ToList();
        async Task<(int Shown, int NotShown)> CountsAsync()
        {
            var page = await Send(new GetNibrsSubmissionQuery(id));
            return (page.ItemsShown, page.ItemsNotShown);
        }

        // Another user of the agency, every read agency-wide: both, the arrestee rule shown.
        ActAs(UserB, AgencyA);
        ActWith(reads);
        var all = await ItemsAsync();
        Assert.Equal(2, all.Count);
        Assert.Equal(["101", "605"], all.Single(i => i.SourceId == robbery).HeldRules);

        // Their nibrs.report held for their own records only: none of user A's items, each counted.
        ActWith(reads, new Dictionary<string, PermissionScope> { [Permissions.NibrsReport] = PermissionScope.Own });
        Assert.Empty(await ItemsAsync());
        Assert.Equal((0, 2), await CountsAsync());

        // Their incident read scope their own: the arrest's item only.
        ActWith(reads, new Dictionary<string, PermissionScope> { [Permissions.IncidentRead] = PermissionScope.Own });
        Assert.Equal([arrest], (await ItemsAsync()).Select(i => i.SourceId));
        Assert.Equal((1, 1), await CountsAsync());

        // Their arrest read scope their own: the incident's item only, and what the arrest behind it says is withheld.
        ActWith(reads, new Dictionary<string, PermissionScope> { [Permissions.ArrestRead] = PermissionScope.Own });
        var outOfScope = Assert.Single(await ItemsAsync());
        Assert.Equal(robbery, outOfScope.SourceId);
        Assert.Equal([NibrsHoldReasons.CheckErrors(2), NibrsHeldDetail.ArresteeWithheld], outOfScope.HoldReasons);
        Assert.Equal(["101"], outOfScope.HeldRules);
        Assert.Equal(1, outOfScope.HeldRulesNotShown);

        // The arrest restricted (sensitive) by user A: every read agency-wide, but the arrest hidden from user B all the same.
        ActAs(UserA, AgencyA);
        ActWith(new HashSet<string> { Permissions.ArrestRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive });
        await Send(new Modules.Records.Application.Restrictions.RestrictRecordCommand(
            RestrictableRecordTypes.Arrest, arrest, Modules.Records.Application.Restrictions.RestrictionCategories.Sensitive, "Informant."));
        ActAs(UserB, AgencyA);
        ActWith(reads);
        var restricted = Assert.Single(await ItemsAsync());
        Assert.Equal(robbery, restricted.SourceId);
        Assert.Equal([NibrsHoldReasons.CheckErrors(2), NibrsHeldDetail.ArresteeWithheld], restricted.HoldReasons);
        Assert.Equal(["101"], restricted.HeldRules);
        Assert.Equal((1, 1), await CountsAsync());
        ActWith(null);
        ActAs(UserA, AgencyA);
    }

    [Fact]
    public async Task A_group_b_report_is_held_while_its_arrest_awaits_review_by_the_agencys_policy()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var pending = await DisorderlyConductArrestAsync(At(Day(5)), "26-C0601");
        var returned = await DisorderlyConductArrestAsync(At(Day(6)), "26-C0602",
            person: await CreateNameAsync("Okafor", "Ada", new DateTime(1985, 3, 3)));
        var amended = await DisorderlyConductArrestAsync(At(Day(7)), "26-C0603",
            person: await CreateNameAsync("Lindqvist", "Per", new DateTime(1979, 7, 7)));
        var closedReturned = await DisorderlyConductArrestAsync(At(Day(8)), "26-C0604",
            person: await CreateNameAsync("Moreau", "Elise", new DateTime(1992, 9, 9)));
        await SetArrestReviewStatusAsync(pending, ReviewStatuses.Pending);
        await SetArrestReviewStatusAsync(returned, ReviewStatuses.Returned);
        await SetArrestReviewStatusAsync(amended, ReviewStatuses.Amended);
        // Closed while the agency reviewed no arrest reports, left Returned: no approval can come, so it is never held for one.
        await SetArrestReviewStatusAsync(closedReturned, ReviewStatuses.Returned, RecordStatus.Closed);

        // The harness's agency reviews no arrest reports: a pending review still holds; a returned one waits for no one.
        var free = await PrepareAsync();
        Assert.Equal(NibrsHoldReasons.ArrestAwaitsApproval, ItemOf(free, pending).HoldReasons);
        Assert.False(ItemOf(free, returned).Held, ItemOf(free, returned).HoldReasons);
        Assert.False(ItemOf(free, amended).Held, ItemOf(free, amended).HoldReasons);
        await DiscardAsync(free.Id);

        await SetAsync(ConfigurationKeys.ReportApprovalRequired, $"{ReportApprovalTypes.Incident},{ReportApprovalTypes.Arrest}");
        var required = await PrepareAsync();
        Assert.Equal(NibrsHoldReasons.ArrestAwaitsApproval, ItemOf(required, pending).HoldReasons);
        Assert.Equal(NibrsHoldReasons.ArrestAwaitsApproval, ItemOf(required, returned).HoldReasons);
        Assert.Equal(NibrsHoldReasons.ArrestAwaitsApproval, ItemOf(required, amended).HoldReasons);
        Assert.False(ItemOf(required, closedReturned).Held, ItemOf(required, closedReturned).HoldReasons);
    }

    [Fact]
    public async Task A_group_b_delete_held_for_another_arrests_review_tells_of_it_only_a_reader_who_may_open_that_arrest()
    {
        await SetUpAgencyAsync(startMonth: Month.AddMonths(-1));
        var person = await CreateNameAsync("Diaz", "Rosa", new DateTime(1990, 1, 1));
        var accepted = await DisorderlyConductArrestAsync(At(Day(5)), "26-C0801", person);
        await AcceptArrestAsync(accepted);

        // An earlier arrest of the same person that day, its review pending: the apprehension's report is now that arrest's,
        // so the accepted one's is deleted, and both wait for the review (every arrest behind the report, D5).
        var earlier = await DisorderlyConductArrestAsync(At(Day(5)).AddHours(-3), "26-C0802", person);
        await SetArrestReviewStatusAsync(earlier, ReviewStatuses.Pending);
        var submission = await PrepareAsync();
        var delete = ItemOf(submission, accepted);
        Assert.Equal(NibrsSubmissionAction.Delete, delete.Action);
        Assert.Equal(NibrsHoldReasons.ArrestAwaitsApproval, delete.HoldReasons);
        Assert.Equal([new NibrsContributingRecord(NibrsReportSourceKind.Arrest, earlier)], delete.ContributingRecordList);
        Assert.Equal(NibrsHoldReasons.ArrestAwaitsApproval, ItemOf(submission, earlier).HoldReasons);

        // The pending arrest restricted (sensitive) by user A: user B, every read agency-wide, sees the delete held but not
        // that an arrest they may not open waits for review.
        ActWith(new HashSet<string> { Permissions.ArrestRead, Permissions.RecordRestrict, Permissions.RestrictedSensitive });
        await Send(new Modules.Records.Application.Restrictions.RestrictRecordCommand(
            RestrictableRecordTypes.Arrest, earlier, Modules.Records.Application.Restrictions.RestrictionCategories.Sensitive, "Informant."));
        ActAs(UserB, AgencyA);
        ActWith(new HashSet<string>
        {
            Permissions.NibrsReport, Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead, Permissions.PropertyRead,
        });
        var shown = Assert.Single((await Send(new GetNibrsSubmissionItemsQuery(submission.Id))).Items);
        Assert.Equal(accepted, shown.SourceId);
        Assert.True(shown.Held);
        Assert.Equal([NibrsHeldDetail.ArresteeWithheld], shown.HoldReasons);
        ActWith(null);
        ActAs(UserA, AgencyA);
    }

    private async Task SetArrestReviewStatusAsync(Guid arrestId, string status, RecordStatus? recordStatus = null)
    {
        await using var db = CreateDb();
        var arrest = await db.Arrests.SingleAsync(a => a.Id == arrestId);
        db.Entry(arrest).Property(nameof(Arrest.ReviewStatus)).CurrentValue = status;
        if (recordStatus is { } closed)
            db.Entry(arrest).Property(nameof(Arrest.Status)).CurrentValue = closed;
        await db.SaveChangesAsync();
    }
}
