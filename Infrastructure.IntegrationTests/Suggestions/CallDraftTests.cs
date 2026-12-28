using Infrastructure.IntegrationTests.Configurations;
using Infrastructure.IntegrationTests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Calls;
using Modules.Records.Application.Cases.Commands.AssessCaseSolvability;
using Modules.Records.Application.Cases.Commands.OpenCase;
using Modules.Records.Application.Cases.Queries.GetCaseById;
using Modules.Records.Application.Common.Queries.GetMyRecentWork;
using Modules.Records.Application.Incidents.Commands.AcquireIncidentLock;
using Modules.Records.Application.Incidents.Commands.CreateIncident;
using Modules.Records.Application.Incidents.Commands.ReleaseIncidentLock;
using Modules.Records.Application.Incidents.Commands.SaveIncidentPage;
using Modules.Records.Application.Incidents.Commands.SoftDeleteIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentById;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Interfaces.Mapping;
using Modules.Records.Application.Interfaces.Messages;
using Modules.Records.Application.Interfaces.Suggestions;
using Modules.Records.Application.ModuleAccess.Commands.SetAgencyModule;
using Modules.Records.Application.Officers;
using Modules.Records.Application.Organization.Commands;
using Modules.Records.Application.Printing.Reports;
using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Requests;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Entities.Interfaces;
using Modules.Records.Domain.Entities.Organization;
using Modules.Records.Domain.ValueObjects;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Suggestions;

/// <summary>
/// The draft reports the engine makes itself (roadmap 1G.0, D17): from an imported "report needed" call, through the inbound worker's
/// suggestion and the draft worker's pass with no signed-in user, in an agency that chose it. What it does not make waits as before.
/// </summary>
public sealed class CallDraftTests : SuggestionHarness
{
    private static Row Call(string number) => Needed(number) with { Badge = "412" };

    private async Task<InterfaceConnection> OnAsync()
    {
        var connection = await DispatchAsync();
        await DraftsOnAsync(connection);
        return connection;
    }

    private async Task<OfficerOfRecord> OfficerOfAsync(Guid report)
    {
        await using var db = CreateDb();
        return await db.OfficersOfRecord.IgnoreQueryFilters().AsNoTracking().SingleAsync(o => o.OwnerId == report);
    }

    private async Task SetConnectionAsync(InterfaceConnectionStatus status)
    {
        await using var db = CreateDb();
        await db.InterfaceConnections.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, status));
    }

    /// <summary>The acting user writes the report's description, as its page saves it.</summary>
    private async Task WriteAsync(Guid report, string description = "Bicycle taken from the porch.", params OfficerChoice[] officers)
    {
        await Send(new AcquireIncidentLockCommand(report));
        var shown = (await Send(new GetIncidentByIdQuery(report)))!;
        await Send(new SaveIncidentPageCommand(report, shown.Details with { Description = description }, shown.LocationId,
            ExpectedVersion: shown.Version, Officers: officers.Length > 0 ? officers : null, When: new IncidentWhen(null, shown.ReportedOn)));
    }

    /// <summary>The suggestion waits for a person with <paramref name="why"/>, nothing was made, and the worker does not come back to it.</summary>
    private async Task WaitsAsync(InterfaceNoDraftReason? why, int reports = 0)
    {
        var suggestion = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Waiting, why, null), (suggestion.Status, suggestion.Reason, suggestion.DraftDueUtc));
        Assert.Equal(reports, (await ReportsAsync()).Count);
        Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Equal(reports, (await ReportsAsync()).Count);
    }

    [Fact]
    public async Task An_agency_that_did_not_choose_it_gets_no_draft()
    {
        await ImportAsync(await DispatchAsync(), Call("26-0001"));

        Assert.Equal(0, await MakeDraftsAsync());
        await WaitsAsync(null);
    }

    [Fact]
    public async Task A_call_that_needs_a_report_becomes_the_officers_own_draft()
    {
        Guid unit;
        await using (var db = CreateDb())
        {
            var patrol = OrgUnit.Create(JurisdictionId, AgencyA, "Patrol", "PAT", OrgUnitKind.Division, null, null);
            db.OrgUnits.Add(patrol);
            await db.SaveChangesAsync();
            unit = patrol.Id;
        }
        AsAdmin();
        await Send(new AssignUserCommand(Officer, unit, AssignmentPosition.Member, AssignmentKind.Primary, null, new DateOnly(2026, 1, 1), null));
        var connection = await OnAsync();
        await ImportAsync(connection, Call("26-0001") with { Caller = "Cal Caller", Phone = "972-555-0142", Remarks = "Side door found open." });

        Assert.Equal(1, await MakeDraftsAsync());

        var report = Assert.Single(await ReportsAsync());
        var call = await StoredCallAsync("26-0001");
        Assert.Equal((RecordStatus.Draft, "26-0001", (Guid?)null, call.CallReceivedUtc), (report.Status, report.Details.CFSNum, report.LocationId, report.ReportedOnUtc));
        Assert.Equal((Guid.Empty, unit), (report.CreatedBy, report.OwningUnitId));
        Assert.NotEmpty(report.Details.IncidentNum);
        var officer = await OfficerOfAsync(report.Id);
        Assert.Equal((Officer, "Olive Officer", Guid.Empty), (officer.UserId, officer.Name, officer.NamedByUserId));

        // Its call, where it came from and the answer to the suggestion name no person as having done it.
        var suggestion = await StoredSuggestionAsync();
        Assert.Equal((InterfaceSuggestionStatus.Accepted, report.Id, Officer, null, null),
            (suggestion.Status, suggestion.RecordId, suggestion.DraftedForUserId, suggestion.AnsweredByUserId, suggestion.DraftDueUtc));
        await using (var db = CreateDb())
        {
            var link = await db.CallIncidentLinks.IgnoreQueryFilters().SingleAsync();
            Assert.Equal((call.Id, report.Id, Guid.Empty), (link.CallId, link.IncidentId, link.LinkedByUserId));
            var source = await db.InterfaceRecordSources.IgnoreQueryFilters().SingleAsync();
            Assert.Equal((report.Id, true, Guid.Empty, Officer), (source.RecordId, source.MadeRecord, source.AcceptedByUserId, source.DraftedForUserId));
            // The officer reads their own report however narrowly their role reads reports.
            Assert.True(await db.RecordAccessGrants.IgnoreQueryFilters().AnyAsync(g => g.RecordId == report.Id && g.UserId == Officer));
            // Nothing of the caller or the remarks is on the report (D11), and the audit log says who did it: nobody.
            var history = await db.AuditLogReadModels.IgnoreQueryFilters().Where(a => a.AggregateId == report.Id || a.Payload.Contains(report.Id.ToString())).ToListAsync();
            Assert.Contains(history, a => a.ActionType == "DraftMadeFromCall");
            // Who may see it from now on has its own row, as when a person starts one: this gives a grant, it restores none.
            Assert.Contains(history, a => a.ActionType == "RecordAccessGranted" && a.Payload.Contains(Officer.ToString(), StringComparison.OrdinalIgnoreCase));
            Assert.False(await db.AuditLogReadModels.IgnoreQueryFilters().AnyAsync(a => a.ActionType == "RecordAccessGrantsRestored"));
            Assert.All(history, a => Assert.Equal(Guid.Empty, a.UserId ?? Guid.Empty));
            Assert.All(history, a => Assert.DoesNotContain("Cal Caller", a.Payload, StringComparison.Ordinal));
        }
        Assert.DoesNotContain(Logs.Lines, l => l.Contains("dispatch failed", StringComparison.OrdinalIgnoreCase) || l.StartsWith("[Error]", StringComparison.Ordinal));

        // The officer opens and edits it as any report of theirs; another pass, and the same message sent again, make no second one.
        As(Officer);
        Assert.NotNull(await Send(new GetIncidentByIdQuery(report.Id)));
        AsAdmin();
        Assert.Null(Assert.Single((await Send(new GetCallQuery(call.Id)))!.Reports).LinkedBy);
        await ImportAsync(connection, Call("26-0001") with { Seq = "2" });
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Single(await ReportsAsync());
    }

    [Fact]
    public async Task The_draft_is_on_its_officers_home_page_until_it_is_finished_and_on_nobody_elses()
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync()).Id;

        As(Officer);
        var work = await Send(new GetMyRecentWorkQuery());
        Assert.Equal((report, "FromCall", 1), (Assert.Single(work.Drafts).RecordId, work.Drafts[0].Activity, work.DraftCount));
        Assert.Empty(work.Recent);
        As(Supervisor);
        Assert.Empty((await Send(new GetMyRecentWorkQuery())).Drafts);

        // Once they write on it the row says so, and it is in one list only.
        As(Officer);
        await WriteAsync(report);
        work = await Send(new GetMyRecentWorkQuery());
        Assert.Equal((report, "Changed"), (Assert.Single(work.Drafts).RecordId, work.Drafts[0].Activity));
        Assert.Empty(work.Recent);
    }

    [Fact]
    public async Task The_officer_finishes_it_and_another_person_approves_it()
    {
        // The first officer dispatch lists is a supervisor, who may approve reports, but not one of their own.
        var connection = await OnAsync();
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "500", InterfaceAgencyCodes.CodeOf(Supervisor));
        await ImportAsync(connection, Needed("26-0001") with { Badge = "500" });
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync()).Id;

        As(Supervisor);
        await WriteAsync(report);
        var review = await SubmitAsync(report);
        Assert.Empty((await Send(new GetReportsAwaitingReviewQuery())).Items);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new ApproveIncidentReportCommand(report, review)));

        AsAdmin();
        Assert.Equal(report, Assert.Single((await Send(new GetReportsAwaitingReviewQuery())).Items).IncidentId);
        await Send(new ApproveIncidentReportCommand(report, review));
        Assert.Equal(ReviewStatuses.Approved, (await ReportAsync(report)).ReviewStatus);

        // They stay one of its authors, as who created a report does, though another officer answers for it by the next submission.
        await SettingAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        await Send(new StartIncidentAmendmentCommand(report, "Add the serial number."));
        await WriteAsync(report, "Bicycle, serial 4410, taken from the porch.", new OfficerChoice(OfficerOfRecordRoles.Reporting, Officer));
        var again = await Send(new SubmitIncidentForReviewCommand(report));
        As(Supervisor);
        Assert.Empty((await Send(new GetReportsAwaitingReviewQuery())).Items);
        await Assert.ThrowsAnyAsync<Exception>(() => Send(new ApproveIncidentReportCommand(report, again)));
        ActAs(Guid.NewGuid(), AgencyA);
        ActWith(null);
        Assert.Equal(report, Assert.Single((await Send(new GetReportsAwaitingReviewQuery())).Items).IncidentId);
        await Send(new ApproveIncidentReportCommand(report, again));
    }

    [Fact]
    public async Task Where_writers_may_approve_their_own_the_queue_offers_the_officer_a_later_change_as_the_approval_does()
    {
        await SettingAsync(ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval);
        await SettingAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var connection = await OnAsync();
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "500", InterfaceAgencyCodes.CodeOf(Supervisor));
        await ImportAsync(connection, Needed("26-0001") with { Badge = "500" });
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync()).Id;
        As(Supervisor);
        await WriteAsync(report);
        var review = await SubmitAsync(report);
        AsAdmin();
        await Send(new ApproveIncidentReportCommand(report, review));

        // Someone else changes it and has another officer answer for it; the first officer only submits that.
        await Send(new StartIncidentAmendmentCommand(report, "Add the serial number."));
        await WriteAsync(report, "Bicycle, serial 4410, taken from the porch.", new OfficerChoice(OfficerOfRecordRoles.Reporting, Officer));
        await Send(new ReleaseIncidentLockCommand(report));
        As(Supervisor);
        var again = await Send(new SubmitIncidentForReviewCommand(report));

        Assert.Equal(report, Assert.Single((await Send(new GetReportsAwaitingReviewQuery())).Items).IncidentId);
        await Send(new ApproveIncidentReportCommand(report, again));
    }

    [Fact]
    public async Task Where_a_report_names_its_writer_the_reporting_officer_stands_in_for_nobody()
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync()).Id;

        As(Officer);
        var front = (await Send(new PrintIncidentReportCommand(report))).Sections[0].Blocks.OfType<ReportFields>().First().Fields;
        Assert.Equal("Started automatically from a dispatch call", front.Single(f => f.Label == "Entered by").Value);
        Assert.Equal("Olive Officer", front.Single(f => f.Label == "Reporting officer").Value);
        await using (var db = CreateDb())
        {
            Assert.Equal(Officer, await ReportWriters.OfAsync(db, report, CancellationToken.None));
            // A report somebody created is theirs, whoever its reporting officer is.
            var theirs = await StartAsync(Supervisor, "26-0001");
            Assert.Equal(Supervisor, await ReportWriters.OfAsync(db, theirs, CancellationToken.None));
        }

        AsAdmin();
        var request = await Send(new LogReleaseRequestCommand("Quentin Requesterly", null, null, ReleaseRequests.Media,
            ReleaseRequests.Email, "The offense report.", DateTime.UtcNow.AddMinutes(-5), IncidentIds: [report]));
        ActWith(new HashSet<string>(Permissions.Agency));
        var copy = (await Send(new GetReleaseCopyQuery(await Send(new CreateReleaseCopyCommand(request.Id, report, ReleaseCopies.Report)))))!;
        Assert.Equal("Olive Officer", copy.Sections.SelectMany(x => x.Elements).Single(e => e.Key == "incident.officer").Value);
    }

    [Fact]
    public async Task A_second_call_for_the_same_officer_at_the_same_address_within_half_an_hour_waits_as_a_possible_repeat()
    {
        var connection = await OnAsync();
        await ImportAsync(connection, Call("26-0001"));
        await MakeDraftsAsync();
        AsAdmin();
        await ImportAsync(connection,
            // The same address written another way, 25 minutes on: dispatch may have entered the call twice.
            Call("26-0002") with { Received = "12/20/2026 14:30", Address = "500  oak st" },
            // 35 minutes after the first: a new call. The one above, which got no draft, does not count against it.
            Call("26-0003") with { Received = "12/20/2026 14:40" },
            // Somewhere else, at once.
            Call("26-0004") with { Received = "12/20/2026 14:10", Address = "12 Elm St" });

        await MakeDraftsAsync();

        Assert.Equal(["26-0001", "26-0003", "26-0004"], (await ReportsAsync()).Select(r => r.Details.CFSNum).Order());
        var repeat = (await StoredCallAsync("26-0002")).Id;
        var left = Assert.Single(await StoredSuggestionsAsync(), s => s.CallId == repeat);
        Assert.Equal((InterfaceSuggestionStatus.Waiting, InterfaceNoDraftReason.CallMayRepeat, null), (left.Status, left.Reason, left.DraftDueUtc));
        // The release before reads its own column, where this is "not made" (automatic acceptance, A26).
        Assert.Equal((InterfaceNoDraftReason.NotMade, nameof(InterfaceNoDraftReason.CallMayRepeat)), (left.NoDraftReason, left.LeftReason));
        // Who may see the first call is told why this one waits, and starts its report or rejects it as a duplicate.
        As(Supervisor);
        Assert.Equal(InterfaceNoDraftReason.CallMayRepeat, Assert.Single((await QueueAsync()).Items, i => i.CallId == repeat).NoDraft);
        // Once it was looked at, it is not tried again.
        Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await MakeDraftsAsync());
    }

    [Fact]
    public async Task Drafts_take_their_numbers_from_the_agencys_own_sequence_with_its_officers()
    {
        var connection = await OnAsync();
        await ImportAsync(connection, Call("26-0001"), Call("26-0002"));
        await StartAsync(Officer, "26-0001");
        AsAdmin();
        // At another address: a second call for the same officer at the same one within half an hour may repeat the first (PR 22).
        await ImportAsync(connection, Call("26-0003") with { Address = "12 Elm St" });

        await MakeDraftsAsync();

        // The call an officer started by hand meanwhile keeps their report alone.
        var reports = await ReportsAsync();
        Assert.Equal(["26-0001", "26-0002", "26-0003"], reports.Select(r => r.Details.CFSNum).Order());
        Assert.Equal(3, reports.Select(r => r.Details.IncidentNum).Distinct().Count());
        Assert.Equal(3, reports.Select(r => r.RecordNumber).Distinct().Count());
    }

    [Fact]
    public async Task A_call_with_no_officer_we_know_waits_for_a_person()
    {
        await ImportAsync(await OnAsync(), Needed("26-0001"));

        Assert.Equal(1, await MakeDraftsAsync());
        await WaitsAsync(InterfaceNoDraftReason.OfficerNotMatched);

        // The queue says why, and a person accepts it as before.
        As(Supervisor);
        Assert.Equal(InterfaceNoDraftReason.OfficerNotMatched, Assert.Single((await QueueAsync()).Items).NoDraft);
        await AcceptAsync((await StoredSuggestionAsync()).Id);
        Assert.Equal(Supervisor, Assert.Single(await ReportsAsync()).CreatedBy);
    }

    [Theory]
    [InlineData("inactive")]
    [InlineData("nameless")]
    [InlineData("cannot write")]
    [InlineData("another jurisdiction")]
    public async Task An_officer_who_could_not_start_it_gets_no_draft(string who)
    {
        var connection = await OnAsync();
        ChangeAccount(Officer, u => who switch
        {
            "inactive" => u with { IsActive = false },
            "nameless" => u with { HasName = false },
            "cannot write" => u with { Roles = [RoleNames.Auditor] },
            _ => u with { JurisdictionId = Guid.NewGuid() },
        });
        await ImportAsync(connection, Call("26-0001"));

        await MakeDraftsAsync();
        await WaitsAsync(InterfaceNoDraftReason.OfficerCannotStart);

        // The queue says no more than that none was started: what a colleague may do is not its to tell.
        As(Supervisor);
        Assert.Equal(InterfaceNoDraftReason.NotMade, Assert.Single((await QueueAsync()).Items).NoDraft);
    }

    [Fact]
    public async Task A_call_about_a_child_makes_a_draft_only_for_an_officer_who_may_see_it()
    {
        var connection = await OnAsync();
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "500", InterfaceAgencyCodes.CodeOf(Supervisor));
        await ImportAsync(connection, Call("26-0001") with { Nature = "RUNAWAY" }, Call("26-0002") with { Nature = "RUNAWAY", Badge = "500" });

        await MakeDraftsAsync();

        // A patrol officer's role does not see children's records; a supervisor's does.
        Assert.Equal("26-0002", Assert.Single(await ReportsAsync()).Details.CFSNum);
        var left = Assert.Single(await StoredSuggestionsAsync(), s => s.Status == InterfaceSuggestionStatus.Waiting);
        Assert.Equal(InterfaceNoDraftReason.OfficerCannotStart, left.Reason);
    }

    [Fact]
    public async Task A_call_older_than_the_agency_allows_waits_for_a_person()
    {
        await SettingAsync(ConfigurationKeys.InterfaceCallDraftDays, "2");
        var connection = await OnAsync();
        await ImportAsync(connection, Call("26-0001") with { Received = "12/18/2026 08:00" }, Call("26-0002") with { Received = "12/20/2026 08:00" });

        await MakeDraftsAsync();

        Assert.Equal("26-0002", Assert.Single(await ReportsAsync()).Details.CFSNum);
        Assert.Equal(InterfaceNoDraftReason.CallTooOld, Assert.Single(await StoredSuggestionsAsync(), s => s.Status == InterfaceSuggestionStatus.Waiting).Reason);
    }

    [Fact]
    public async Task A_call_whose_number_an_officer_already_wrote_on_a_report_waits_for_a_person()
    {
        var connection = await OnAsync();
        // Typed on a report of the officer's own, with no link to the call and small letters.
        As(Officer);
        await Send(new CreateIncidentCommand(Details() with { CFSNum = "26-a001" }));
        AsAdmin();
        await ImportAsync(connection, Call("26-A001"));

        await MakeDraftsAsync();
        await WaitsAsync(InterfaceNoDraftReason.ReportMayExist, reports: 1);

        // Who may see that report is told; who may not is told only that none was made.
        As(Supervisor);
        Assert.Equal(InterfaceNoDraftReason.ReportMayExist, Assert.Single((await QueueAsync()).Items).NoDraft);
        var report = Assert.Single(await ReportsAsync());
        await RestrictAsync(report.Id, RestrictionCategories.Internal);
        ActWith(RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.RestrictedInternal).ToHashSet(StringComparer.Ordinal));
        await using (var db = CreateDb())
            await db.RecordAccessGrants.IgnoreQueryFilters().Where(g => g.UserId == Supervisor).ExecuteDeleteAsync();
        Assert.Equal(InterfaceNoDraftReason.NotMade, Assert.Single((await QueueAsync()).Items).NoDraft);
    }

    [Fact]
    public async Task A_deleted_draft_is_not_made_again()
    {
        var connection = await OnAsync();
        await ImportAsync(connection, Call("26-0001"));
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync());
        AsAdmin();
        await Send(new SoftDeleteIncidentCommand(report.Id));

        await ImportAsync(connection, Call("26-0001") with { Seq = "2", Nature = "DISTURBANCE" });
        await MakeDraftsAsync();

        Assert.True(Assert.Single(await ReportsAsync()).IsDeleted);

        // Dispatch changes its mind twice, so a report is needed anew: a person decides, who had the first one deleted.
        await ImportAsync(connection, Call("26-0001") with { Seq = "3", Dispo = "NR" });
        await ImportAsync(connection, Call("26-0001") with { Seq = "4" });
        await MakeDraftsAsync();
        Assert.True(Assert.Single(await ReportsAsync()).IsDeleted);
        Assert.Equal(InterfaceNoDraftReason.ReportMayExist,
            Assert.Single(await StoredSuggestionsAsync(), s => s.Status == InterfaceSuggestionStatus.Waiting).Reason);

        // Only who may see deleted reports is told of one.
        As(Supervisor);
        Assert.Equal(InterfaceNoDraftReason.ReportMayExist, Assert.Single((await QueueAsync()).Items).NoDraft);
        ActWith(RolePermissions.For(RoleNames.Supervisor).Where(p => p != Permissions.IncidentDelete).ToHashSet(StringComparer.Ordinal));
        Assert.Equal(InterfaceNoDraftReason.NotMade, Assert.Single((await QueueAsync()).Items).NoDraft);
    }

    [Fact]
    public async Task On_the_case_of_a_draft_its_reporting_officer_is_who_wrote_the_report()
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync()).Id;
        As(Officer);
        await WriteAsync(report);
        var review = await SubmitAsync(report);
        AsAdmin();
        await Send(new ApproveIncidentReportCommand(report, review));
        var caseId = await Send(new OpenCaseCommand(report));

        As(Officer);
        await Send(new AssessCaseSolvabilityCommand(caseId, [SolvabilityFactors.WitnessExists]));
        AsAdmin();
        Assert.Equal(Officer, (await Send(new GetCaseByIdQuery(caseId)))!.Solvability.ReportedByUserId);
    }

    [Fact]
    public async Task A_draft_is_undone_as_any_report_a_suggestion_made_while_nothing_was_added()
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        await MakeDraftsAsync();
        As(Supervisor);
        var suggestion = await StoredSuggestionAsync();

        // The queue's accepted view and the report's Dispatch card say whose it is and that nobody accepted it.
        var answered = Assert.Single((await QueueAsync(SuggestionQueueView.Accepted)).Items);
        Assert.Equal(((string?)null, "Olive Officer"), (answered.AnsweredBy, answered.DraftedFor));
        var source = Assert.Single(await Send(new GetIncidentSourcesQuery(suggestion.RecordId!.Value)));
        Assert.Equal(((string?)null, "Olive Officer", true), (source.AcceptedBy, source.DraftedFor, source.MadeReport));

        await Send(new UndoSuggestionCommand(suggestion.Id));

        Assert.True(Assert.Single(await ReportsAsync()).IsDeleted);
        Assert.Equal(InterfaceSuggestionStatus.Undone, (await StoredSuggestionAsync()).Status);
        Assert.Equal(0, await MakeDraftsAsync());
    }

    [Theory]
    [InlineData("untouched", true)]
    [InlineData("lifted", false)]
    [InlineData("marked", false)]
    [InlineData("somebody listed", false)]
    public async Task The_restriction_its_unit_puts_on_a_draft_by_itself_does_not_stop_an_undo(string since, bool undone)
    {
        var unit = OrgUnit.Create(JurisdictionId, AgencyA, "Vice", "VICE", OrgUnitKind.Unit, null, null);
        await using (var db = CreateDb())
        {
            db.OrgUnits.Add(unit);
            await db.SaveChangesAsync();
        }
        AsAdmin();
        // Who may see every restriction and put them on and off: only what was done to the draft since decides.
        var any = new HashSet<string>(Permissions.Agency);
        ActWith(any);
        await Send(new AssignUserCommand(Officer, unit.Id, AssignmentPosition.Member, AssignmentKind.Primary, null, new DateOnly(2026, 1, 1), null));
        await Send(new SetUnitDefaultRestrictionCommand(unit.Id, "Sensitive", "Undercover work."));
        await ImportAsync(await OnAsync(), Call("26-0001"));
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync()).Id;
        await using (var db = CreateDb())
        {
            Assert.Single(await db.RecordRestrictionLedger.IgnoreQueryFilters().Where(r => r.RecordId == report).ToListAsync());
            Assert.Single(await db.RecordAccessListEntries.IgnoreQueryFilters().Where(e => e.RecordId == report).ToListAsync());
        }

        ActAs(UserA, AgencyA);
        ActWith(any);
        if (since == "lifted")
            await Send(new LiftRecordRestrictionCommand(RestrictableRecordTypes.Incident, report, "Sensitive", "Ordinary theft."));
        if (since == "marked")
            await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, report, "Internal", "About an employee."));
        if (since == "somebody listed")
            await Send(new SetRecordAccessListCommand(RestrictableRecordTypes.Incident, report, [Supervisor], [unit.Id]));
        var undo = Send(new UndoSuggestionCommand((await StoredSuggestionAsync()).Id));

        if (undone)
            await undo;
        else
            Assert.Equal(UndoSuggestionHandler.AddedToCode, (await Assert.ThrowsAsync<DomainException>(() => undo)).Code);
        Assert.Equal(undone, Assert.Single(await ReportsAsync()).IsDeleted);
    }

    [Fact]
    public async Task A_paused_connection_makes_no_drafts_until_it_runs_again()
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        await SetConnectionAsync(InterfaceConnectionStatus.Paused);
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Empty(await ReportsAsync());

        await SetConnectionAsync(InterfaceConnectionStatus.Live);
        Assert.Equal(1, await MakeDraftsAsync());
        Assert.Single(await ReportsAsync());
    }

    [Fact]
    public async Task Retiring_a_paused_connection_leaves_its_calls_to_a_person()
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        await SetConnectionAsync(InterfaceConnectionStatus.Paused);
        await SetConnectionAsync(InterfaceConnectionStatus.Retired);

        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Empty(await ReportsAsync());
        As(Supervisor);
        Assert.True(Assert.Single((await QueueAsync()).Items).CanAnswer);
    }

    [Fact]
    public async Task An_agency_that_is_inactive_or_has_the_module_off_makes_none_until_it_is_back()
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        AsAdmin();
        var version = await Send(new SetAgencyModuleCommand(ModuleCatalog.Interfaces, Enabled: false, ExpectedVersion: 0));
        Assert.Equal(0, await MakeDraftsAsync());
        await Send(new SetAgencyModuleCommand(ModuleCatalog.Interfaces, Enabled: true, version, ConfirmRestrictedAccess: true));

        var agencies = ((FixedAgencies)Provider.GetRequiredService<IAgencyDirectory>()).Agencies;
        var at = agencies.FindIndex(a => a.Id == AgencyA);
        agencies[at] = agencies[at] with { IsActive = false };
        Assert.Equal(0, await MakeDraftsAsync());
        Assert.Empty(await ReportsAsync());

        agencies[at] = agencies[at] with { IsActive = true };
        Assert.Equal(1, await MakeDraftsAsync());
        Assert.Single(await ReportsAsync());
    }

    [Fact]
    public async Task Switching_it_off_leaves_what_was_asked_for_to_a_person_with_nothing_said()
    {
        var connection = await OnAsync();
        await ImportAsync(connection, Call("26-0001"));
        await DraftsOnAsync(connection, on: false);

        await MakeDraftsAsync();
        await WaitsAsync(null);
    }

    [Fact]
    public async Task Turning_it_on_takes_a_waiting_call_only_when_dispatch_sends_it_again()
    {
        var connection = await DispatchAsync();
        await ImportAsync(connection, Call("26-0001"));
        await DraftsOnAsync(connection);
        Assert.Equal(0, await MakeDraftsAsync());

        await ImportAsync(connection, Call("26-0001") with { Seq = "2" });
        Assert.Equal(1, await MakeDraftsAsync());
        Assert.Single(await ReportsAsync());
    }

    [Fact]
    public async Task An_error_of_ours_is_tried_again_a_minute_later_and_after_three_the_call_waits_for_a_person()
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        // The officer's account can be read by nobody: the draft fails each time after its try was counted.
        ChangeAccount(Officer, u => u with { Roles = null! });

        for (var tries = 1; tries <= InterfaceSuggestion.MaxDraftTries; tries++)
        {
            Assert.Equal(0, await MakeDraftsAsync());
            Assert.Equal(tries, (await StoredSuggestionAsync()).DraftTries);
            Assert.Equal(0, await MakeDraftsAsync());
            Assert.Equal(tries, (await StoredSuggestionAsync()).DraftTries);
            Time.Advance(InterfaceSuggestion.DraftTryWait);
        }
        Assert.Contains(Logs.Lines, l => l.StartsWith("[Error]", StringComparison.Ordinal) && !l.Contains("26-0001", StringComparison.Ordinal));

        await MakeDraftsAsync();
        await WaitsAsync(InterfaceNoDraftReason.NotMade);
    }

    [Fact]
    public async Task A_person_who_answers_first_wins()
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        var due = await StoredSuggestionAsync();

        // The worker read the suggestion; the supervisor accepts it before the draft is saved.
        await AsTheHost(async () =>
        {
            using var scope = Provider.CreateScope();
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().SetJurisdictionId(JurisdictionId);
            await using var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var read = await db.InterfaceSuggestions.IgnoreQueryFilters().SingleAsync(s => s.Id == due.Id);
            Assert.True(read.DraftIsDue(Time.GetUtcNow().UtcDateTime));
            As(Supervisor);
            await AcceptAsync(due.Id);
            using (SystemAccess.Begin())
            using (InterfaceEngineWork.Begin())
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => scope.ServiceProvider.GetRequiredService<CallDraftMaker>()
                    .MakeAsync(db, due.Id, JurisdictionId, AgencyA, CancellationToken.None));
            return 0;
        });

        Assert.Equal(Supervisor, Assert.Single(await ReportsAsync()).CreatedBy);
        Assert.Equal(0, await MakeDraftsAsync());
    }

    /// <summary>
    /// Dispatch sends the call again after the worker read it and before the draft is saved: with another officer first, which changes nothing
    /// that is proposed, or saying that no report is needed.
    /// </summary>
    [Theory]
    [InlineData("another officer")]
    [InlineData("no report needed")]
    public async Task What_dispatch_says_while_a_draft_is_being_made_ends_that_try(string says)
    {
        var connection = await OnAsync();
        await AnswerAsync(connection.Id, CallForServiceMessage.OfficerListKey, "500", InterfaceAgencyCodes.CodeOf(Supervisor));
        await ImportAsync(connection, Call("26-0001"));
        var due = await StoredSuggestionAsync();
        var admin = Acting;

        await AsTheHost(async () =>
        {
            using var scope = Provider.CreateScope();
            var services = scope.ServiceProvider;
            services.GetRequiredService<ITenantProvider>().SetJurisdictionId(JurisdictionId);
            await using var db = services.GetRequiredService<AppDbContext>();
            var asked = false;
            var maker = ActivatorUtilities.CreateInstance<CallDraftMaker>(services,
                new AccessAfter(services.GetRequiredService<IUserRecordAccess>(), async () =>
                {
                    asked = true;
                    ActAs(admin.UserId, admin.AgencyId);
                    await ImportAsync(connection, Call("26-0001") with
                    {
                        Seq = "2", Badge = says == "another officer" ? "500" : "412", Dispo = says == "another officer" ? "RPT" : "NR",
                    });
                    ActAs(Guid.Empty, Guid.Empty);
                }));
            using (SystemAccess.Begin())
            using (InterfaceEngineWork.Begin())
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => maker.MakeAsync(db, due.Id, JurisdictionId, AgencyA, CancellationToken.None));
            Assert.True(asked);
            return 0;
        });
        Assert.Empty(await ReportsAsync());

        await MakeDraftsAsync();
        if (says == "another officer")
            Assert.Equal(Supervisor, (await OfficerOfAsync(Assert.Single(await ReportsAsync()).Id)).UserId);
        else
        {
            Assert.Empty(await ReportsAsync());
            Assert.Equal(InterfaceSuggestionStatus.Withdrawn, (await StoredSuggestionAsync()).Status);
        }
    }

    /// <summary>An officer's access, given once <paramref name="first"/> has happened.</summary>
    private sealed class AccessAfter(IUserRecordAccess inner, Func<Task> first) : IUserRecordAccess
    {
        public async Task<RecordAccess> ForAsync(Guid agencyId, Guid userId, CancellationToken cancellationToken = default)
        {
            await first();
            return await inner.ForAsync(agencyId, userId, cancellationToken);
        }
    }

    [Fact]
    public async Task The_engine_may_save_that_one_draft_and_no_other_record()
    {
        var connection = await OnAsync();
        await ImportAsync(connection, Call("26-0001"));
        await MakeDraftsAsync();
        var report = Assert.Single(await ReportsAsync()).Id;

        // The allowance is for a new draft of that id, once: not for a change to it, nor for a report a person made.
        await using var db = CreateDb();
        using (InterfaceEngineWork.Begin())
        using (InterfaceEngineWork.AllowDraft(report))
        {
            var stored = await db.Incidents.IgnoreQueryFilters().SingleAsync(i => i.Id == report);
            db.Entry(stored).State = EntityState.Modified;
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
        }
        As(Officer);
        using (InterfaceEngineWork.Begin())
        using (InterfaceEngineWork.AllowDraft(Guid.NewGuid()))
            Assert.Contains("Incident", (await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Send(new CreateIncidentCommand(Details())))).Message, StringComparison.Ordinal);
    }

    public static TheoryData<string> NotTheDraft =>
    [
        "opened", "officer named by a person", "officer of another report", "linked by a person", "link of another report",
        "accepted by a person", "source of a change", "source of another report", "copy of another report", "an arrest on it", "taken off",
    ];

    /// <summary>What making a draft adds passes the engine's save guard; the same rows with one thing about them otherwise do not.</summary>
    [Theory]
    [MemberData(nameof(NotTheDraft))]
    public async Task Beside_the_draft_the_engine_saves_nothing_of_a_record(string which)
    {
        await ImportAsync(await OnAsync(), Call("26-0001"));
        await MakeDraftsAsync();
        await using var db = CreateDb();
        var report = await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        var officer = await db.OfficersOfRecord.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        var link = await db.CallIncidentLinks.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        var source = await db.InterfaceRecordSources.IgnoreQueryFilters().AsNoTracking().SingleAsync();
        var copy = new IncidentFact { IncidentId = report.Id, JurisdictionId = JurisdictionId, AgencyId = AgencyA };
        var other = Guid.NewGuid();

        // As it was made: the guard lets all of it by.
        Assert.Null(await RefusedAsync(report.Id, report, officer, link, source, copy));

        object changed = which switch
        {
            "opened" => With(report, nameof(Incident.Status), RecordStatus.Open),
            "officer named by a person" => With(officer, nameof(OfficerOfRecord.NamedByUserId), Supervisor),
            "officer of another report" => With(officer, nameof(OfficerOfRecord.OwnerId), other),
            "linked by a person" => With(link, nameof(CallIncidentLink.LinkedByUserId), Supervisor),
            "link of another report" => With(link, nameof(CallIncidentLink.IncidentId), other),
            "accepted by a person" => With(source, nameof(InterfaceRecordSource.AcceptedByUserId), Supervisor),
            "source of a change" => With(source, nameof(InterfaceRecordSource.MadeRecord), false),
            "source of another report" => With(source, nameof(InterfaceRecordSource.RecordId), other),
            "copy of another report" => With(copy, nameof(IncidentFact.IncidentId), other),
            "an arrest on it" => new IncidentArrestLink(JurisdictionId, report.Id, other, Officer),
            _ => officer,
        };
        var refused = await RefusedAsync(report.Id, which == "taken off" ? EntityState.Deleted : EntityState.Added, changed);
        Assert.Contains(changed.GetType().Name, refused, StringComparison.Ordinal);
    }

    private Task<string?> RefusedAsync(Guid draft, params object[] added) => RefusedAsync(draft, EntityState.Added, added);

    /// <summary>What the engine's guard says of a save of <paramref name="rows"/> while <paramref name="draft"/> is being made; null when it lets them by.</summary>
    private async Task<string?> RefusedAsync(Guid draft, EntityState state, params object[] rows)
    {
        await using var db = CreateDb();
        foreach (var row in rows)
            db.Entry(row).State = state;
        using (InterfaceEngineWork.Begin())
        using (InterfaceEngineWork.AllowDraft(draft))
        {
            try
            {
                InterfaceEngineSaveGuard.Apply(db.ChangeTracker);
                return null;
            }
            catch (InvalidOperationException refusal)
            {
                return refusal.Message;
            }
        }
    }

    private static T With<T>(T row, string property, object value) where T : class
    {
        var declared = typeof(T).GetProperty(property)!;
        declared.DeclaringType!.GetProperty(property)!.SetValue(row, value);
        return row;
    }
}
