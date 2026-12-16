using Microsoft.EntityFrameworkCore;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Arrests.Commands.AcquireArrestLock;
using Modules.Records.Application.Arrests.Commands.CloseArrest;
using Modules.Records.Application.Arrests.Commands.FinalizeArrest;
using Modules.Records.Application.Arrests.Commands.OpenArrest;
using Modules.Records.Application.Arrests.Commands.ReleaseArrestLock;
using Modules.Records.Application.Arrests.Review;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// Arrest report review through the real pipeline (roadmap 1.1 PR 7): off by default, so an arrest opens as before; once
/// the agency adds Arrest to ReportApprovalRequired, only a reviewer's approval opens a draft arrest, nothing about it
/// changes while it waits, and it is closed or finalized only once approved. Denials first.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    private const string ArrestsReviewed = "Incident,Supplement,Arrest";

    [Fact]
    public async Task With_the_defaults_an_arrest_opens_directly_and_is_not_reviewed()
    {
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsOfficer();

        var review = await Send(new GetArrestReviewQuery(arrest.Id));
        Assert.False(review.ApprovalRequired);
        Assert.False(review.Actions.CanSubmit);
        Assert.False(review.Actions.OpenNeedsApproval);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SubmitArrestForReviewCommand(arrest.Id)));
        Assert.Equal("arrest.review.not-required", refused.Code);

        await Send(new OpenArrestCommand(arrest.Id));
        await Send(new FinalizeArrestCommand(arrest.Id));
        var stored = await StoredArrestAsync(arrest.Id);
        Assert.Equal((RecordStatus.Open, ReviewStatuses.NotRequired, true), (stored.Status, stored.ReviewStatus, stored.IsFinalized));
    }

    [Fact]
    public async Task An_arrest_is_not_submitted_while_one_of_its_narratives_is_being_edited()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsOfficer();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", "Text"));
        Guid narrativeId;
        await using (var db = CreateDb())
            narrativeId = await db.NarrativeLinks.Where(l => l.OwnerId == arrest.Id).Select(l => l.NarrativeId).SingleAsync();

        // Frozen once submitted, the narrative's save and even its release would be refused, so the submit waits.
        await Send(new Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock.AcquireNarrativeLockCommand(narrativeId));
        Assert.Equal("arrest.review.narrative-being-edited",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new SubmitArrestForReviewCommand(arrest.Id)))).Code);

        await Send(new Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock.ReleaseNarrativeLockCommand(narrativeId));
        await Send(new SubmitArrestForReviewCommand(arrest.Id));
        Assert.Equal(ReviewStatuses.Pending, (await StoredArrestAsync(arrest.Id)).ReviewStatus);
    }

    [Fact]
    public async Task Where_arrests_are_reviewed_an_officer_cannot_open_or_approve_an_arrest()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsOfficer();

        var open = await Assert.ThrowsAsync<DomainException>(() => Send(new OpenArrestCommand(arrest.Id)));
        Assert.Equal("arrest.review.required", open.Code);
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrest.Id));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ApproveArrestReportCommand(arrest.Id, reviewId)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ReturnArrestReportCommand(arrest.Id, reviewId, "No")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetArrestsAwaitingReviewQuery()));
        Assert.Equal(RecordStatus.Draft, (await StoredArrestAsync(arrest.Id)).Status);
    }

    [Fact]
    public async Task A_pending_arrest_is_frozen_and_a_reviewer_opens_it_by_approving_it()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsOfficer();
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrest.Id));

        // Nothing about it changes while it waits: its lock, and what it keeps beside it (a narrative here), which the
        // save-time freeze refuses whatever command sends it.
        Assert.Equal("arrest.review.pending",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireArrestLockCommand(arrest.Id)))).Code);
        Assert.Equal("arrest.review.pending", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", "Added while it waits.")))).Code);
        // A draft is never finalized: it is opened by the approval first.
        Assert.Equal("arrest.finalize.status",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new FinalizeArrestCommand(arrest.Id)))).Code);

        ActAsSergeant();
        var asReviewer = await Send(new GetArrestReviewQuery(arrest.Id));
        Assert.Equal((ReviewStatuses.Pending, reviewId), (asReviewer.ReviewStatus, asReviewer.PendingReviewId));
        Assert.True(asReviewer.Actions.CanApprove);
        Assert.True(asReviewer.Actions.CanReturn);
        var queue = await Send(new GetArrestsAwaitingReviewQuery());
        Assert.Equal(arrest.Id, Assert.Single(queue.Items).ArrestId);

        await Send(new ApproveArrestReportCommand(arrest.Id, reviewId, "Checked against the booking sheet."));

        var stored = await StoredArrestAsync(arrest.Id);
        Assert.Equal((RecordStatus.Open, ReviewStatuses.Approved, Sergeant, false), (stored.Status, stored.ReviewStatus, stored.ApprovedByUserId, stored.IsFinalized));
        Assert.Empty((await Send(new GetArrestsAwaitingReviewQuery())).Items);

        // Approved, the officer finalizes and closes it as before.
        ActAsOfficer();
        await Send(new FinalizeArrestCommand(arrest.Id));
        await Send(new CloseArrestCommand(arrest.Id));
        Assert.Equal(RecordStatus.Closed, (await StoredArrestAsync(arrest.Id)).Status);

        await using var db = CreateDb();
        var messages = await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == arrest.Id).Select(a => a.Message).ToListAsync();
        Assert.Contains("Arrest report submitted for review.", messages);
        Assert.Contains("Arrest report approved and opened.", messages);
        // No comment or note is in the audit trail.
        Assert.DoesNotContain(messages, m => m.Contains("booking sheet", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_supervisor_who_changed_the_arrest_cannot_approve_it_and_the_queue_leaves_it_out()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsSergeant();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", "The sergeant's account."));
        ActAsOfficer();
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrest.Id));

        ActAsSergeant();
        Assert.Empty((await Send(new GetArrestsAwaitingReviewQuery())).Items);
        var review = await Send(new GetArrestReviewQuery(arrest.Id));
        Assert.True(review.Actions.IsAuthor);
        Assert.False(review.Actions.CanApprove);
        Assert.Equal("arrest.review.self-approval",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveArrestReportCommand(arrest.Id, reviewId)))).Code);

        // Another supervisor in the agency decides it; one in another agency doesn't find it.
        ActAs(OtherAgencySergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Empty((await Send(new GetArrestsAwaitingReviewQuery())).Items);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ApproveArrestReportCommand(arrest.Id, reviewId)));

        ActAs(OtherSergeant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        Assert.Single((await Send(new GetArrestsAwaitingReviewQuery())).Items);
        await Send(new ApproveArrestReportCommand(arrest.Id, reviewId));
        Assert.Equal(ReviewStatuses.Approved, (await StoredArrestAsync(arrest.Id)).ReviewStatus);
    }

    [Fact]
    public async Task A_returned_arrest_is_listed_for_its_author_with_the_comments_and_resubmitted()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsOfficer();
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrest.Id));

        ActAsSergeant();
        await Send(new ReturnArrestReportCommand(arrest.Id, reviewId, "Add the arresting charge."));

        ActAsOfficer();
        var returned = Assert.Single((await Send(new GetArrestsReturnedToMeQuery())).Items);
        Assert.Equal((arrest.Id, "Add the arresting charge."), (returned.ArrestId, returned.ReturnComments));
        // Changed again freely, then resubmitted.
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", "Charge added."));
        var again = await Send(new SubmitArrestForReviewCommand(arrest.Id));
        Assert.NotEqual(reviewId, again);
        Assert.Empty((await Send(new GetArrestsReturnedToMeQuery())).Items);

        // A reader who is neither author nor reviewer sees that it was returned, not why.
        ActAs(Dispatcher, AgencyA, RoleNames.Analyst); // A reader who neither wrote nor reviews it (since 1.3 PR 6 a default dispatcher reads no report).
        var asReader = await Send(new GetArrestReviewQuery(arrest.Id));
        var round = asReader.History.Single(h => h.ReviewId == reviewId);
        Assert.Null(round.Comments);
        Assert.True(round.CommentsHidden);
    }

    [Fact]
    public async Task Under_required_reapproval_a_change_after_approval_sends_the_arrest_back_before_it_finalizes()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsOfficer();
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrest.Id));
        ActAsSergeant();
        await Send(new ApproveArrestReportCommand(arrest.Id, reviewId));

        ActAsOfficer();
        // An approved arrest report is taken for editing with a reason (#501); a plain lock is refused.
        Assert.Equal("arrest.amendment.required",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireArrestLockCommand(arrest.Id)))).Code);
        await Send(new StartArrestAmendmentCommand(arrest.Id, "Add the narrative the sergeant asked for."));
        var editedOn = (await StoredArrestAsync(arrest.Id)).ContentVersion;
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", "Added after approval."));
        var amended = await StoredArrestAsync(arrest.Id);
        Assert.Equal(ReviewStatuses.Amended, amended.ReviewStatus);
        // Sending it back says nothing new about the arrest: the page edit opened on this version still saves.
        Assert.Equal(editedOn, amended.ContentVersion);
        await Send(new ReleaseArrestLockCommand(arrest.Id));

        Assert.Equal("arrest.review.not-approved",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new FinalizeArrestCommand(arrest.Id)))).Code);
        Assert.Equal("arrest.review.not-approved",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new CloseArrestCommand(arrest.Id, Force: true)))).Code);

        var again = await Send(new SubmitArrestForReviewCommand(arrest.Id));
        ActAsSergeant();
        await Send(new ApproveArrestReportCommand(arrest.Id, again));
        ActAsOfficer();
        await Send(new FinalizeArrestCommand(arrest.Id));
        Assert.True((await StoredArrestAsync(arrest.Id)).IsFinalized);
    }

    // ---- Amendments of an approved arrest report (the owner's ruling on #501) ----

    [Fact]
    public async Task An_approved_arrest_is_changed_only_in_an_amendment_which_records_who_when_and_why()
    {
        var arrest = await ApprovedArrestAsync();
        ActAsOfficer();

        // Without an amendment: the plain lock and a write kept beside the arrest are both refused.
        Assert.Equal("arrest.amendment.required",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireArrestLockCommand(arrest.Id)))).Code);
        Assert.Equal("arrest.amendment.required", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", "Added after approval.")))).Code);
        var before = await Send(new GetArrestReviewQuery(arrest.Id));
        Assert.True(before.Actions.ModifyNeedsAmendment);
        Assert.True(before.Actions.CanAmend);

        DateTime? touched, modifiedAt;
        await using (var db = CreateDb())
        {
            modifiedAt = (await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest.Id)).ModifiedAt;
            touched = await db.ArrestContributors.Where(c => c.ArrestId == arrest.Id && c.UserId == Officer).Select(c => (DateTime?)c.LastChangedAtUtc).SingleOrDefaultAsync();
        }
        var amendmentId = await Send(new StartArrestAmendmentCommand(arrest.Id, "Add the narrative the sergeant asked for."));
        var opened = await Send(new GetArrestReviewQuery(arrest.Id));
        Assert.False(opened.Actions.ModifyNeedsAmendment);
        Assert.False(opened.Actions.CanAmend);
        Assert.False(opened.ChangedAfterApproval);
        // Taking it for editing changes nothing it says: no contributor stamp, no "modified by".
        await using (var db = CreateDb())
        {
            Assert.Equal(touched, await db.ArrestContributors.Where(c => c.ArrestId == arrest.Id && c.UserId == Officer).Select(c => (DateTime?)c.LastChangedAtUtc).SingleOrDefaultAsync());
            Assert.Equal(modifiedAt, (await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrest.Id)).ModifiedAt);
        }

        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Arrest narrative", "Added after approval."));

        var review = await Send(new GetArrestReviewQuery(arrest.Id));
        var amendment = Assert.Single(review.Amendments);
        Assert.Equal((amendmentId, Officer, "Add the narrative the sergeant asked for.", true),
            (amendment.AmendmentId, amendment.UserId, amendment.Reason, amendment.IsOpen));
        Assert.NotNull(amendment.FirstChangedAtUtc);
        Assert.True(review.ChangedAfterApproval);
        // Audited (the default): it stays approved, the change is in the audit trail with the reason.
        Assert.Equal(ReviewStatuses.Approved, review.ReviewStatus);
        await using (var db = CreateDb())
        {
            Assert.Contains(await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == arrest.Id).Select(a => a.Message).ToListAsync(),
                m => m.Contains("Amendment of the approved arrest report started. Reason: Add the narrative the sergeant asked for."));
        }

        // Releasing the lock ends it: the next change needs a new reason.
        await Send(new ReleaseArrestLockCommand(arrest.Id));
        var ended = await Send(new GetArrestReviewQuery(arrest.Id));
        Assert.False(Assert.Single(ended.Amendments).IsOpen);
        Assert.True(ended.Actions.ModifyNeedsAmendment);
        Assert.Equal("arrest.amendment.required",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireArrestLockCommand(arrest.Id)))).Code);
    }

    [Fact]
    public async Task While_one_user_amends_an_approved_arrest_another_users_write_is_refused()
    {
        var arrest = await ApprovedArrestAsync();
        ActAsOfficer();
        await Send(new StartArrestAmendmentCommand(arrest.Id, "Correct the arrest time."));

        // The sergeant holds no amendment: a write kept beside the arrest, which never takes its lock, is refused.
        ActAsSergeant();
        Assert.Equal("arrest.amendment.required", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Supervisor note", "Added by the sergeant.")))).Code);
        Assert.False((await Send(new GetArrestReviewQuery(arrest.Id))).ChangedAfterApproval);
    }

    [Fact]
    public async Task A_file_on_an_approved_arrest_needs_the_users_amendment_and_is_noted_on_it()
    {
        // Roadmap 1.8, A3: as on an approved incident report, a file is part of what the arrest report says.
        var arrest = await ApprovedArrestAsync();
        ActAsOfficer();
        await using (var without = CreateDb())
        {
            without.Attachments.Add(FileOn(AttachmentOwnerTypes.Arrest, arrest.Id, Officer));
            Assert.Equal("arrest.amendment.required", (await Assert.ThrowsAsync<DomainException>(() => without.SaveChangesAsync())).Code);
        }

        await Send(new StartArrestAmendmentCommand(arrest.Id, "Add the photo of the injury at booking."));
        var beforeTheFile = DateTime.UtcNow;
        await using (var within = CreateDb())
        {
            within.Attachments.Add(FileOn(AttachmentOwnerTypes.Arrest, arrest.Id, Officer));
            await within.SaveChangesAsync();
        }

        var review = await Send(new GetArrestReviewQuery(arrest.Id));
        Assert.Equal(ReviewStatuses.Approved, review.ReviewStatus);
        Assert.True(review.ChangedAfterApproval);
        Assert.NotNull(Assert.Single(review.Amendments).FirstChangedAtUtc);
        await using (var db = CreateDb())
            Assert.True(await db.ArrestContributors.AnyAsync(c => c.ArrestId == arrest.Id && c.UserId == Officer && c.LastChangedAtUtc >= beforeTheFile));

        // Changing its details is a change too: refused to the sergeant, who holds no amendment.
        ActAsSergeant();
        await using var sergeants = CreateDb();
        (await sergeants.Attachments.IgnoreQueryFilters().SingleAsync(a => a.OwnerId == arrest.Id))
            .UpdateDetails(new AttachmentDetails("InjuryPhotograph", "Left forearm", null, null), Sergeant);
        Assert.Equal("arrest.amendment.required", (await Assert.ThrowsAsync<DomainException>(() => sergeants.SaveChangesAsync())).Code);
    }

    [Fact]
    public async Task Once_the_agency_stops_reviewing_arrests_a_change_in_an_amendment_does_not_send_it_back()
    {
        await SetAsync(ConfigurationKeys.ReportAmendmentMode, ReportAmendmentModes.RequiresReapproval);
        var arrest = await ApprovedArrestAsync();
        await using (var db = CreateDb())
        {
            (await db.AgencyConfigurations.SingleAsync(c => c.AgencyId == AgencyA && c.Key == ConfigurationKeys.ReportApprovalRequired))
                .Update("Incident,Supplement");
            await db.SaveChangesAsync();
        }
        ActAsOfficer();

        // Still approved, so still amended with a reason; but nothing is sent back for an approval the agency no longer asks.
        await Send(new StartArrestAmendmentCommand(arrest.Id, "Add the custody narrative."));
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Arrest, arrest.Id, "Custody", "Transported without incident."));

        var review = await Send(new GetArrestReviewQuery(arrest.Id));
        Assert.Equal(ReviewStatuses.Approved, review.ReviewStatus);
        Assert.True(review.ChangedAfterApproval);
    }

    [Fact]
    public async Task An_amendment_needs_a_reason_and_only_an_approved_arrest_is_amended()
    {
        var arrest = await ApprovedArrestAsync();
        ActAsOfficer();

        var invalid = await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Send(new StartArrestAmendmentCommand(arrest.Id, "  ")));
        Assert.Contains(invalid.Errors, e => e.PropertyName == nameof(StartArrestAmendmentCommand.Reason));
        Assert.False((await StoredArrestAsync(arrest.Id)).IsLocked);

        var draft = await CreateDraftArrestAsync(Officer);
        Assert.Equal("arrest.amendment.not-approved",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new StartArrestAmendmentCommand(draft.Id, "Fix the time.")))).Code);
        var draftReview = await Send(new GetArrestReviewQuery(draft.Id));
        Assert.False(draftReview.Actions.ModifyNeedsAmendment);
        Assert.False(draftReview.Actions.CanAmend);
    }

    [Theory]
    [InlineData("charge")]
    [InlineData("person on the arrest")]
    [InlineData("location on the arrest")]
    [InlineData("photo")]
    [InlineData("incident link")]
    [InlineData("attachment")]
    public async Task The_save_time_freeze_refuses_each_kind_of_write_kept_beside_a_pending_arrest(string child)
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsOfficer();
        await Send(new SubmitArrestForReviewCommand(arrest.Id));

        // Written straight to the context, as a handler that never loads the arrest would: only the freeze stands between.
        await using var db = CreateDb();
        switch (child)
        {
            case "charge":
                db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrest.Id, Guid.NewGuid(), Officer));
                break;
            case "person on the arrest":
                db.NameInvolvements.Add(new NameInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Arrest, arrest.Id,
                    Guid.NewGuid(), Guid.NewGuid(), null, 1, Officer));
                break;
            case "location on the arrest":
                db.LocationInvolvements.Add(new LocationInvolvement(JurisdictionId, AgencyA, InvolvementOwnerTypes.Arrest, arrest.Id,
                    Guid.NewGuid(), Guid.NewGuid(), null, 1, Officer));
                break;
            case "photo":
                db.MugshotLinks.Add(new MugshotLink(JurisdictionId, Guid.NewGuid(), MugshotOwnerTypes.Arrest, arrest.Id, Officer, true, 1));
                break;
            case "incident link":
                db.IncidentArrestLinks.Add(new IncidentArrestLink(JurisdictionId, Guid.NewGuid(), arrest.Id, Officer));
                break;
            case "attachment":
                db.Attachments.Add(FileOn(AttachmentOwnerTypes.Arrest, arrest.Id, Officer));
                break;
        }

        var ex = await Assert.ThrowsAsync<DomainException>(() => db.SaveChangesAsync());
        Assert.Equal("arrest.review.pending", ex.Code);
    }

    [Fact]
    public async Task A_supervisor_who_added_a_charge_to_the_draft_is_an_author_who_may_not_approve_it()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        var chargeId = await AddChargeAsync();
        ActAsSergeant();
        await using (var db = CreateDb())
        {
            db.ArrestChargeLinks.Add(new ArrestChargeLink(JurisdictionId, arrest.Id, chargeId, Sergeant));
            await db.SaveChangesAsync();
        }

        ActAsOfficer();
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrest.Id));
        ActAsSergeant();
        Assert.Equal("arrest.review.self-approval",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveArrestReportCommand(arrest.Id, reviewId)))).Code);
    }

    [Fact]
    public async Task An_open_arrest_the_previous_image_left_not_submitted_still_finalizes_and_closes_where_arrests_are_reviewed()
    {
        // Opened by the image before arrest review during the deploy: open, with the column's default NotSubmitted.
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsOfficer();
        await Send(new OpenArrestCommand(arrest.Id));
        await using (var db = CreateDb())
            await db.Database.ExecuteSqlRawAsync("UPDATE Arrests SET ReviewStatus = 'NotSubmitted' WHERE Id = {0}", arrest.Id);
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);

        Assert.False((await Send(new GetArrestReviewQuery(arrest.Id))).Actions.CloseNeedsApproval);
        await Send(new FinalizeArrestCommand(arrest.Id));
        await Send(new CloseArrestCommand(arrest.Id));
        Assert.Equal(RecordStatus.Closed, (await StoredArrestAsync(arrest.Id)).Status);
    }

    private async Task<Arrest> CreateDraftArrestAsync(Guid author)
    {
        ActAs(author, AgencyA, RoleNames.Officer);
        var arrest = new ArrestFactory().Create(JurisdictionId, AgencyA, null, DateTime.UtcNow.AddHours(-2), _numbers.Next("AR-"), null);
        await using var db = CreateDb();
        db.Arrests.Add(arrest);
        await db.SaveChangesAsync();
        return arrest;
    }

    private async Task<Arrest> StoredArrestAsync(Guid arrestId)
    {
        await using var db = CreateDb();
        return await db.Arrests.AsNoTracking().SingleAsync(a => a.Id == arrestId);
    }

    /// <summary>A draft arrest the officer submitted and the sergeant approved (which opens it), where arrests are reviewed.</summary>
    private async Task<Arrest> ApprovedArrestAsync()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ArrestsReviewed);
        var arrest = await CreateDraftArrestAsync(Officer);
        ActAsOfficer();
        var reviewId = await Send(new SubmitArrestForReviewCommand(arrest.Id));
        ActAsSergeant();
        await Send(new ApproveArrestReportCommand(arrest.Id, reviewId));
        return arrest;
    }
}
