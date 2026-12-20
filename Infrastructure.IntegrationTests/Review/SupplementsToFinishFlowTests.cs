using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Restrictions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// The supplements a user still owes (post-MVP item 3, PR 2; <c>Documents/specs/supplements-from-the-incident.md</c>), as
/// the home page lists them: written by them while the agency reviews supplements and not submitted, or returned to them
/// (their writer, and whoever submitted the round returned while they may still submit it) with the comments. Submitting one,
/// or its approval, takes it off; nothing is owed for one written where the agency reviews no supplements, in another agency,
/// on a report the user cannot see, on a voided or archived report, or for a deleted supplement.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    [Fact]
    public async Task A_supplement_its_writer_has_not_submitted_is_theirs_to_finish_until_submitted_and_again_once_returned()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();

        var owed = Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items);
        Assert.Equal((incident.Id, incident.RecordNumber, narrativeId, "Follow-up"), (owed.IncidentId, owed.RecordNumber, owed.NarrativeId, owed.Title));
        Assert.Equal((ReviewStatuses.NotSubmitted, "Not submitted", null, null), (owed.ReviewStatus, owed.ReviewStatusLabel, owed.ReturnComments, owed.ReturnedByName));
        Assert.Equal(owed.WrittenAtUtc, owed.SinceUtc);

        // Nobody else owes it: not a reviewer, not an officer who reads the report.
        ActAsLieutenant();
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);
        ActAsOfficer();
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);

        ActAsSergeant();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);

        ActAsLieutenant();
        await Send(new ReturnSupplementCommand(incident.Id, narrativeId, reviewId, "Add the witness callback time."));

        ActAsSergeant();
        var returned = Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items);
        Assert.Equal((ReviewStatuses.Returned, "Returned", "Add the witness callback time."), (returned.ReviewStatus, returned.ReviewStatusLabel, returned.ReturnComments));
        Assert.True(returned.SinceUtc >= returned.WrittenAtUtc);

        var again = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        ActAsLieutenant();
        await Send(new ApproveSupplementCommand(incident.Id, narrativeId, again));
        ActAsSergeant();
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);
    }

    [Fact]
    public async Task A_returned_supplement_is_owed_by_its_writer_and_the_supervisor_who_submitted_it_but_not_its_reviewer()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        ActAsLieutenant();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        // Submitted by the lieutenant, who neither wrote it nor owes it while it waits.
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);

        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ReturnSupplementCommand(incident.Id, narrativeId, reviewId, "Name the witness."));
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);

        ActAsLieutenant();
        Assert.Equal(narrativeId, Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items).NarrativeId);
        ActAsSergeant();
        Assert.Equal(narrativeId, Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items).NarrativeId);
    }

    [Fact]
    public async Task A_supervisor_who_submitted_a_returned_supplement_owes_it_only_while_they_may_still_submit_it()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        ActAsLieutenant();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ReturnSupplementCommand(incident.Id, narrativeId, reviewId, "Name the witness."));

        // Without case.supervise the lieutenant, who did not write it, may no longer submit it, so it is not theirs to finish.
        ActAs(Lieutenant, AgencyA, RoleNames.Supervisor);
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId)));
        Assert.Equal("supplement.review.submit-denied", refused.Code);

        // Its writer owes it whatever they hold beside records.write.
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor);
        Assert.Equal(narrativeId, Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items).NarrativeId);
    }

    [Fact]
    public async Task Nothing_is_owed_where_the_agency_reviews_no_supplements_and_one_written_while_it_did_stays_owed()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident);
        await ApprovedWithSupplementAsync();
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);

        // Written while the agency reviewed supplements, it may still be submitted after the agency stops: it stays owed.
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Default);
        var (_, reviewed) = await ApprovedWithSupplementAsync("Written while supplements were reviewed.");
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident);
        ActAsSergeant();
        Assert.Equal(reviewed, Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items).NarrativeId);
    }

    [Fact]
    public async Task A_supplement_is_owed_only_in_its_reports_agency_and_never_on_an_archived_report()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        Assert.Equal(narrativeId, Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items).NarrativeId);

        // The same user, working in their other agency, owes nothing there.
        ActAs(Sergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);

        // Archived (as a report archived before its supplements were held to review would be), supplements are not reviewed.
        ActAsSergeant();
        await using (var db = CreateDb())
            await db.Incidents.Where(i => i.Id == incident.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, RecordStatus.Archived));
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);
    }

    [Fact]
    public async Task A_restricted_report_is_owed_only_by_those_who_can_still_see_it()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        ActAsLieutenant();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Send(new ReturnSupplementCommand(incident.Id, narrativeId, reviewId, "Add Ms. Rowe's callback number."));
        ActAsLieutenant();
        Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items);

        // Internal (a supervisor holds Sensitive access, not Internal), marked by the writer, who also works internal affairs.
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.InternalAffairs);
        await Send(new RestrictRecordCommand(RestrictableRecordTypes.Incident, incident.Id, RestrictionCategories.Internal, "Complaint against an officer."));

        // Submitting saved the report, which made the lieutenant a contributor, who keeps sight (D21, D44). Without that grant
        // (as if taken off the report's access list) they cannot read it: its title, number and comments are not shown.
        ActAsLieutenant();
        Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items);
        await using (var db = CreateDb())
            await db.Set<RecordAccessGrant>().Where(g => g.RecordId == incident.Id && g.UserId == Lieutenant).ExecuteDeleteAsync();
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);
        // Its writer keeps sight of it as a contributor (D21, D44), without internal access of their own.
        ActAsSergeant();
        Assert.Equal("Add Ms. Rowe's callback number.", Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items).ReturnComments);
    }

    [Fact]
    public async Task A_supplement_on_a_voided_report_or_one_deleted_is_owed_by_nobody()
    {
        var (voided, _) = await ApprovedWithSupplementAsync();
        await Send(new VoidIncidentCommand(voided.Id, "Duplicate report."));
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);

        var (_, deletedId) = await ApprovedWithSupplementAsync("Written in error.");
        Assert.Single((await Send(new GetSupplementsToFinishQuery())).Items);
        await using (var db = CreateDb())
        {
            // Deleted as Modify deletes it; the list reads the supplement through the soft-delete filter.
            var narrative = await db.Narratives.SingleAsync(n => n.Id == deletedId);
            narrative.SoftDelete(Sergeant);
            await db.SaveChangesAsync();
        }
        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);
    }
}
