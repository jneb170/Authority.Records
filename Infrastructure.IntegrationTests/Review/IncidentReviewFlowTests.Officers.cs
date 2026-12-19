using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// Post-MVP item 1, through the review requests: the reporting officer answers for the report as its writer does, so they
/// cannot approve it; "Assigned to the reporting officer" intake gives the case to the officer named, not to whoever typed
/// the report in; and the officers are part of what approval fixes, so changing them on an approved report takes an
/// amendment.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    private static readonly Guid NamedOfficer = Guid.NewGuid();

    /// <summary>Names <paramref name="userId"/> the report's reporting officer, as the page's save would have stored it.</summary>
    private async Task NameReportingOfficerAsync(Incident incident, Guid userId, string name)
    {
        await using var db = CreateDb();
        db.OfficersOfRecord.Add(OfficerOfRecord.ForUser(incident, OfficerOfRecordRoles.Reporting, userId, name, null, 0,
            incident.CreatedBy, DateTime.UtcNow));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_supervisor_named_as_the_reporting_officer_cannot_approve_the_report()
    {
        var incident = await CreateDraftAsync(Officer);
        await NameReportingOfficerAsync(incident, Sergeant, "Sam Sergeant");
        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));

        ActAsSergeant();
        // Not in their queue either: the queue offers nothing the approval would refuse.
        Assert.DoesNotContain(incident.Id, (await Send(new GetReportsAwaitingReviewQuery())).Items.Select(i => i.IncidentId));
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveIncidentReportCommand(incident.Id, reviewId)));
        Assert.Equal("incident.review.self-approval", refused.Code);

        // Another supervisor can.
        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Contains(incident.Id, (await Send(new GetReportsAwaitingReviewQuery())).Items.Select(i => i.IncidentId));
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        Assert.Equal(RecordStatus.Open, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task Under_self_approval_the_reporting_officer_who_submitted_the_report_finds_it_in_their_queue_and_approves_it()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval);
        var incident = await CreateDraftAsync(Officer);
        await NameReportingOfficerAsync(incident, Sergeant, "Sam Sergeant");

        // The sergeant submits the officer's report they answer for: a writer of it, so theirs to decide.
        ActAsSergeant();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        Assert.Contains(incident.Id, (await Send(new GetReportsAwaitingReviewQuery())).Items.Select(i => i.IncidentId));
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));

        await using var db = CreateDb();
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.Equal(RecordStatus.Open, stored.Status);
        Assert.True(stored.ApprovalWasSelf);
    }

    [Fact]
    public async Task A_report_returned_for_changes_is_in_its_reporting_officers_queue()
    {
        var incident = await CreateDraftAsync(Officer);
        await NameReportingOfficerAsync(incident, NamedOfficer, "Nora Named");
        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        ActAsSergeant();
        await Send(new ReturnIncidentReportCommand(incident.Id, reviewId, "Add the victim's statement."));

        // Neither typed nor submitted it, and answers for it.
        ActAs(NamedOfficer, AgencyA, RoleNames.Officer);
        Assert.Contains(incident.Id, (await Send(new GetReportsReturnedToMeQuery())).Items.Select(i => i.IncidentId));
        // Another officer of the agency does not find it there.
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Officer);
        Assert.DoesNotContain(incident.Id, (await Send(new GetReportsReturnedToMeQuery())).Items.Select(i => i.IncidentId));
    }

    [Fact]
    public async Task Reporting_officer_intake_gives_the_case_to_the_officer_named_not_the_writer()
    {
        _directory.Add(NamedOfficer, AgencyA);
        await SetAsync(ConfigurationKeys.CaseIntakeMode, CaseIntakeModes.ReportingOfficer);
        var incident = await CreateDraftAsync(Officer);
        await NameReportingOfficerAsync(incident, NamedOfficer, "Nora Named");
        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));

        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));

        await using var db = CreateDb();
        Assert.Equal(NamedOfficer, (await db.Cases.AsNoTracking().SingleAsync(c => c.IncidentId == incident.Id)).PrimaryInvestigatorUserId);
    }

    [Fact]
    public async Task A_named_reporting_officer_who_cannot_hold_cases_leaves_the_case_in_the_queue()
    {
        await SetAsync(ConfigurationKeys.CaseIntakeMode, CaseIntakeModes.ReportingOfficer);
        var incident = await CreateDraftAsync(Officer);
        await NameReportingOfficerAsync(incident, NamedOfficer, "Nora Named"); // not in the case directory
        ActAsOfficer();
        var reviewId = await Send(new SubmitIncidentForReviewCommand(incident.Id));

        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));

        await using var db = CreateDb();
        Assert.Null((await db.Cases.AsNoTracking().SingleAsync(c => c.IncidentId == incident.Id)).PrimaryInvestigatorUserId);
    }

    [Fact]
    public async Task The_officers_are_fixed_while_the_report_waits_and_take_an_amendment_once_approved()
    {
        var (incident, reviewId) = await SubmittedAsync();

        var waiting = await Assert.ThrowsAsync<DomainException>(() => NameReportingOfficerAsync(incident, NamedOfficer, "Nora Named"));
        Assert.Equal("incident.review.pending", waiting.Code);

        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, reviewId));
        ActAsOfficer();
        var approved = await Assert.ThrowsAsync<DomainException>(() => NameReportingOfficerAsync(incident, NamedOfficer, "Nora Named"));
        Assert.Equal("incident.amendment.required", approved.Code);

        await using var db = CreateDb();
        Assert.False(await db.OfficersOfRecord.AnyAsync(o => o.OwnerId == incident.Id));
    }
}
