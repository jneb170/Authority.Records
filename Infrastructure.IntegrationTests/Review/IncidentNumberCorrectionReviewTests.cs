using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.CorrectIncidentNumber;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// "Correct incident number" (the owner's ruling of 14 December 2026) and report review: a records act of its own,
/// audited with its reason, so it needs no amendment of an approved report and sends none back for re-approval, makes
/// its actor no author, and is refused while the report waits for review, as every change is then.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    private static readonly Guid RecordsClerk = Guid.NewGuid();

    private void ActAsRecordsClerk() => ActAs(RecordsClerk, AgencyA, RoleNames.Records);

    [Fact]
    public async Task An_approved_reports_number_is_corrected_without_an_amendment_even_under_re_approval()
    {
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var incident = await ApprovedAsync();
        var previous = incident.IncidentNum;

        ActAsRecordsClerk();
        await Send(new CorrectIncidentNumberCommand(incident.Id, "26-fixed-1", "Two digits were swapped at entry."));

        await using var db = CreateDb();
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.Equal("26-FIXED-1", stored.IncidentNum);
        Assert.Equal(previous, stored.PreviousIncidentNum);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);
        Assert.Empty(stored.Amendments);
        Assert.False(stored.ChangedAfterApproval);
        var readModel = await db.IncidentReadModels.AsNoTracking().SingleAsync(r => r.Id == incident.Id);
        Assert.Equal("26-FIXED-1", readModel.IncidentNum);
        Assert.Equal(ReviewStatuses.Approved, readModel.ReviewStatus);
    }

    [Fact]
    public async Task A_pending_reports_number_is_not_corrected()
    {
        var (incident, _) = await SubmittedAsync();

        ActAsRecordsClerk();
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CorrectIncidentNumberCommand(incident.Id, "26-FIXED-2", "Typed wrong.")));
        Assert.Equal("incident.review.pending", refused.Code);

        await using var db = CreateDb();
        Assert.Equal(incident.IncidentNum, (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id)).IncidentNum);
    }

    [Fact]
    public async Task With_the_defaults_an_officer_or_a_patrol_supervisor_may_not_correct_a_number()
    {
        var incident = await CreateDraftAsync(Officer);

        ActAsOfficer();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CorrectIncidentNumberCommand(incident.Id, "26-FIXED-3", "Typed wrong.")));
        ActAsSergeant();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            Send(new CorrectIncidentNumberCommand(incident.Id, "26-FIXED-3", "Typed wrong.")));

        await using var db = CreateDb();
        Assert.Equal(incident.IncidentNum, (await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id)).IncidentNum);
    }

    [Fact]
    public async Task Correcting_a_drafts_number_makes_the_clerk_no_author_so_the_queue_still_offers_it_to_them()
    {
        // A records clerk who also reviews (Records and Supervisor roles): their correction is a records act, so the
        // queue, which leaves out reports the reviewer wrote or changed, still lists the report for them.
        var incident = await CreateDraftAsync(Officer);
        var reviewingClerk = Guid.NewGuid();
        _directory.Add(reviewingClerk, AgencyA);
        ActAs(reviewingClerk, AgencyA, RoleNames.Records, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new CorrectIncidentNumberCommand(incident.Id, "26-FIXED-4", "Typed wrong."));

        ActAsOfficer();
        await Send(new Modules.Records.Application.Incidents.Review.Commands.SubmitIncidentForReviewCommand(incident.Id));

        ActAs(reviewingClerk, AgencyA, RoleNames.Records, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        var queue = (await Send(new GetReportsAwaitingReviewQuery())).Items.Select(i => i.IncidentId).ToList();
        Assert.Contains(incident.Id, queue);
    }
}
