using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Domain.Common;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// The supplements a user still owes (post-MVP item 3, PR 2; <c>Documents/specs/supplements-from-the-incident.md</c>), as
/// the home page lists them: written by them while the agency reviews supplements and not submitted, or returned to them
/// (their writer, and whoever submitted the round returned) with the comments. Submitting one, or its approval, takes it off;
/// nothing is owed where the agency reviews no supplements, nor on a voided report or for a deleted supplement.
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
    public async Task Nothing_is_owed_where_the_agency_reviews_no_supplements()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident);
        await ApprovedWithSupplementAsync();

        Assert.Empty((await Send(new GetSupplementsToFinishQuery())).Items);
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
