using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.ArchiveIncident;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentActions;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Application.Incidents.Review.Supplements;
using Modules.Records.Application.Narratives.Commands.AcquireNarrativeLock;
using Modules.Records.Application.Narratives.Commands.CreateNarrative;
using Modules.Records.Application.Narratives.Commands.ReleaseNarrativeLock;
using Modules.Records.Application.Narratives.Commands.RenewNarrativeLock;
using Modules.Records.Application.Narratives.Commands.SoftDeleteNarrative;
using Modules.Records.Application.Narratives.Commands.UpdateNarrativeContent;
using Modules.Records.Application.Narratives.Queries.GetNarrativesByOwner;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Entities;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// Supplement review through the real pipeline (roadmap 1.1 PR 6): a supplement written on an approved report's case
/// is submitted, frozen while it waits, approved and then fixed, without changing the report's own review; a pending
/// one holds the report's close. The supplements are written by the sergeant (case.supervise) and decided by a
/// second supervisor.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    private static readonly Guid Lieutenant = Guid.NewGuid();

    private void ActAsLieutenant() => ActAs(Lieutenant, AgencyA, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);

    /// <summary>An approved, open report with a supplement the sergeant wrote on its case; the supplement's narrative id.</summary>
    private async Task<(Incident Incident, Guid NarrativeId)> ApprovedWithSupplementAsync(string text = "Spoke to the witness again.")
    {
        var incident = await ApprovedAsync();
        ActAsSergeant();
        await Send(new CreateNarrativeCommand(NarrativeOwnerTypes.Incident, incident.Id, "Follow-up", text, AsSupplement: true));
        await using var db = CreateDb();
        var narrativeId = await db.NarrativeLinks.AsNoTracking()
            .Where(l => l.OwnerId == incident.Id && l.IsSupplement).Select(l => l.NarrativeId).SingleAsync();
        return (incident, narrativeId);
    }

    private async Task<NarrativeLink> SupplementLinkAsync(Guid incidentId, Guid narrativeId)
    {
        await using var db = CreateDb();
        return await db.NarrativeLinks.AsNoTracking().SingleAsync(l => l.OwnerId == incidentId && l.NarrativeId == narrativeId);
    }

    [Fact]
    public async Task Opening_a_supplement_for_editing_and_changing_nothing_is_no_part_in_the_report()
    {
        // #512's class of bug, for a supplement (roadmap 1.3 PR 6's review): taking its lock moves the link's concurrency
        // token, which must not make the taker a contributor to the report.
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        async Task<bool> LieutenantContributesAsync()
        {
            await using var db = CreateDb();
            return await db.RecordAccessGrants.IgnoreQueryFilters()
                .AnyAsync(g => g.RecordId == incident.Id && g.UserId == Lieutenant && g.Reason == RecordAccessReason.Contributor);
        }
        Assert.False(await LieutenantContributesAsync());

        ActAsLieutenant();
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        await Send(new ReleaseNarrativeLockCommand(narrativeId));

        Assert.False(await LieutenantContributesAsync());

        // Changing it does.
        await EditSupplementAsync(narrativeId, "Spoke to the witness a third time.");
        Assert.True(await LieutenantContributesAsync());
    }

    private async Task EditSupplementAsync(Guid narrativeId, string text)
    {
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        await Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, "Follow-up", text)));
        await Send(new ReleaseNarrativeLockCommand(narrativeId)); // as the page does on save
    }

    [Fact]
    public async Task A_supplement_is_submitted_frozen_approved_and_then_fixed_and_the_report_stays_approved()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        Assert.Equal(ReviewStatuses.NotSubmitted, (await SupplementLinkAsync(incident.Id, narrativeId)).ReviewStatus);

        // Not submitted, its writer changes it as before.
        await EditSupplementAsync(narrativeId, "Spoke to the witness again, by phone.");

        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        var pendingLock = await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireNarrativeLockCommand(narrativeId)));
        Assert.Equal("supplement.review.pending", pendingLock.Code);
        var pending = await Assert.ThrowsAsync<DomainException>(() =>
            Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, "Follow-up", "Changed while it waits."))));
        Assert.Equal("supplement.review.pending", pending.Code);

        ActAsLieutenant();
        var asReviewer = await Send(new GetSupplementReviewQuery(incident.Id, narrativeId));
        Assert.Equal(ReviewStatuses.Pending, asReviewer.ReviewStatus);
        Assert.Equal(reviewId, asReviewer.PendingReviewId);
        Assert.True(asReviewer.Actions.CanApprove);
        Assert.True(asReviewer.Actions.CanReturn);
        await Send(new ApproveSupplementCommand(incident.Id, narrativeId, reviewId));

        ActAsSergeant();
        var fixedLock = await Assert.ThrowsAsync<DomainException>(() => Send(new AcquireNarrativeLockCommand(narrativeId)));
        Assert.Equal("incident.supplement.approved", fixedLock.Code);
        var fixedText = await Assert.ThrowsAsync<DomainException>(() =>
            Send(Versioned(new UpdateNarrativeContentCommand(narrativeId, "Follow-up", "Changed after approval."))));
        Assert.Equal("incident.supplement.approved", fixedText.Code);

        await using var db = CreateDb();
        var link = await db.NarrativeLinks.AsNoTracking().SingleAsync(l => l.OwnerId == incident.Id && l.NarrativeId == narrativeId);
        Assert.Equal(ReviewStatuses.Approved, link.ReviewStatus);
        Assert.Equal(Lieutenant, link.ApprovedByUserId);
        Assert.Equal("Spoke to the witness again, by phone.", (await db.Narratives.AsNoTracking().SingleAsync(n => n.Id == narrativeId)).Content);
        // A supplement never reopens or amends its report.
        var stored = await db.Incidents.AsNoTracking().SingleAsync(i => i.Id == incident.Id);
        Assert.Equal(ReviewStatuses.Approved, stored.ReviewStatus);
        Assert.Empty(stored.Amendments);
        var messages = await db.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == link.Id).Select(a => a.Message).ToListAsync();
        Assert.Contains("Supplement submitted for review.", messages);
        Assert.Contains("Supplement approved.", messages);
    }

    [Fact]
    public async Task A_pending_supplement_holds_the_reports_close_until_it_is_decided()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new CloseIncidentCommand(incident.Id, Force: true)));
        Assert.Equal("incident.supplement.pending", refused.Code);
        // On an open report with a pending supplement, Archive still reports invalid transition, not pending supplement.
        var openActions = await Send(new GetIncidentActionsQuery(incident.Id));
        Assert.Equal("incident.supplement.pending", openActions!.Close.Code);
        Assert.Equal("record.invalid.transition", openActions.Archive.Code);

        ActAsLieutenant();
        await Send(new ReturnSupplementCommand(incident.Id, narrativeId, reviewId, "Add when the call was made."));
        ActAsSergeant();
        await Send(new CloseIncidentCommand(incident.Id));
        Assert.Equal(RecordStatus.Closed, await StatusAsync(incident.Id));

        // On a closed report the returned supplement is still its writer's to fix and submit again.
        await EditSupplementAsync(narrativeId, "Spoke to the witness again at 14:10.");
        await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        Assert.Equal(ReviewStatuses.Pending, (await SupplementLinkAsync(incident.Id, narrativeId)).ReviewStatus);

        // On an already-closed report with a pending supplement, Close is action.no-change and Archive is held by the supplement.
        var closedActions = await Send(new GetIncidentActionsQuery(incident.Id));
        Assert.Equal("action.no-change", closedActions!.Close.Code);
        Assert.Equal("incident.supplement.pending", closedActions.Archive.Code);
    }

    [Fact]
    public async Task Whoever_changed_a_supplement_does_not_decide_it_and_the_queue_leaves_it_out_for_them()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();

        // The lieutenant edits the sergeant's supplement on the open report: they become one of its writers.
        ActAsLieutenant();
        await EditSupplementAsync(narrativeId, "Spoke to the witness again; corrected the address.");
        ActAsSergeant();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));

        ActAsLieutenant();
        var asWriter = await Send(new GetSupplementReviewQuery(incident.Id, narrativeId));
        Assert.True(asWriter.Actions.IsAuthor);
        Assert.False(asWriter.Actions.CanApprove);
        Assert.Empty((await Send(new GetSupplementsAwaitingReviewQuery())).Items);
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new ApproveSupplementCommand(incident.Id, narrativeId, reviewId)));
        Assert.Equal("supplement.review.self-approval", refused.Code);
        var returned = await Assert.ThrowsAsync<DomainException>(() => Send(new ReturnSupplementCommand(incident.Id, narrativeId, reviewId, "Fix it.")));
        Assert.Equal("supplement.review.self-return", returned.Code);

        await using var db = CreateDb();
        var link = await db.NarrativeLinks.AsNoTracking().SingleAsync(l => l.OwnerId == incident.Id && l.NarrativeId == narrativeId);
        Assert.Contains(link.SupplementWriters, w => w.UserId == Lieutenant);
    }

    [Fact]
    public async Task A_reviewer_who_did_not_write_it_finds_it_in_the_queue_and_the_narratives_list_says_its_state()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));

        // Its writer doesn't see it to decide.
        Assert.Empty((await Send(new GetSupplementsAwaitingReviewQuery())).Items);

        ActAsLieutenant();
        var item = Assert.Single((await Send(new GetSupplementsAwaitingReviewQuery())).Items);
        Assert.Equal((incident.Id, narrativeId, reviewId, Sergeant), (item.IncidentId, item.NarrativeId, item.ReviewId, item.WrittenByUserId));
        Assert.Equal("Follow-up", item.Title);

        var narratives = await Send(new GetNarrativesByOwnerQuery(NarrativeOwnerTypes.Incident, incident.Id));
        Assert.Equal(ReviewStatuses.Pending, narratives.Single(n => n.Id == narrativeId).SupplementReviewStatus);
        Assert.All(narratives.Where(n => !n.IsSupplement), n => Assert.Null(n.SupplementReviewStatus));
    }

    [Fact]
    public async Task Where_the_agency_reviews_no_supplements_one_is_written_and_changed_as_before()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalRequired, ReportApprovalTypes.Incident);
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();

        Assert.Equal(ReviewStatuses.NotRequired, (await SupplementLinkAsync(incident.Id, narrativeId)).ReviewStatus);
        await EditSupplementAsync(narrativeId, "Changed with no review.");
        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId)));
        Assert.Equal("supplement.review.not-required", refused.Code);
    }

    [Fact]
    public async Task Only_its_writers_or_a_supervisor_submit_it_and_its_submitter_does_not_decide_it()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();

        // An officer who never touched it, without case.supervise.
        ActAsOfficer();
        var denied = await Assert.ThrowsAsync<DomainException>(() => Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId)));
        Assert.Equal("supplement.review.submit-denied", denied.Code);

        // A supervisor may, and is then its submitter, who doesn't decide it.
        ActAsLieutenant();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        var asSubmitter = await Send(new GetSupplementReviewQuery(incident.Id, narrativeId));
        Assert.True(asSubmitter.Actions.CanWithdraw);
        Assert.False(asSubmitter.Actions.CanApprove);
        await Send(new WithdrawSupplementReviewCommand(incident.Id, narrativeId, reviewId));
        Assert.Equal(ReviewStatuses.NotSubmitted, (await SupplementLinkAsync(incident.Id, narrativeId)).ReviewStatus);
    }

    [Fact]
    public async Task A_supplement_someone_else_has_open_for_editing_is_not_submitted_under_them_and_submit_releases_the_submitters_own_lock()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        ActAsLieutenant();
        await Send(new AcquireNarrativeLockCommand(narrativeId));

        ActAsSergeant();
        var locked = await Assert.ThrowsAsync<DomainException>(() => Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId)));
        Assert.Equal("record.locked", locked.Code);
        Assert.Equal(ReviewStatuses.NotSubmitted, (await SupplementLinkAsync(incident.Id, narrativeId)).ReviewStatus);

        ActAsLieutenant();
        await Send(new ReleaseNarrativeLockCommand(narrativeId));

        // Submitting while holding one's own lock clears that lock in the same save so it cannot outlive the submit.
        ActAsSergeant();
        await Send(new AcquireNarrativeLockCommand(narrativeId));
        await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        await using var db = CreateDb();
        var narrative = await db.Narratives.AsNoTracking().SingleAsync(n => n.Id == narrativeId);
        Assert.False(narrative.IsLocked);
    }

    [Fact]
    public async Task Voiding_the_report_withdraws_its_pending_supplement_and_refuses_further_review_actions()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));

        await Send(new VoidIncidentCommand(incident.Id, "Duplicate report."));

        var link = await SupplementLinkAsync(incident.Id, narrativeId);
        Assert.Equal(ReviewStatuses.NotSubmitted, link.ReviewStatus);
        var review = await Send(new GetSupplementReviewQuery(incident.Id, narrativeId));
        Assert.False(review.Actions.CanWithdraw);
        Assert.False(review.Actions.CanSubmit);
        var withdraw = await Assert.ThrowsAsync<DomainException>(() => Send(new WithdrawSupplementReviewCommand(incident.Id, narrativeId, reviewId)));
        Assert.Equal("supplement.review.status", withdraw.Code);
    }

    [Fact]
    public async Task A_pending_supplement_on_a_closed_report_holds_its_archive()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        await Send(new CloseIncidentCommand(incident.Id));
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));

        var refused = await Assert.ThrowsAsync<DomainException>(() => Send(new ArchiveIncidentCommand(incident.Id)));
        Assert.Equal("incident.supplement.pending", refused.Code);

        ActAsLieutenant();
        await Send(new ApproveSupplementCommand(incident.Id, narrativeId, reviewId));
        await Send(new ArchiveIncidentCommand(incident.Id));
        Assert.Equal(RecordStatus.Archived, await StatusAsync(incident.Id));
    }

    [Fact]
    public async Task Return_comments_are_hidden_from_readers_who_are_neither_authors_nor_reviewers()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));

        ActAsLieutenant();
        await Send(new ReturnSupplementCommand(incident.Id, narrativeId, reviewId, "Add the witness callback time."));

        // Officer has incident.read, did not write or submit the supplement, and does not hold incident.approve.
        ActAsOfficer();
        var asReader = await Send(new GetSupplementReviewQuery(incident.Id, narrativeId));
        var readerEntry = Assert.Single(asReader.History);
        Assert.Null(readerEntry.Comments);
        Assert.True(readerEntry.CommentsHidden);

        // Author and reviewer both see the comments.
        ActAsSergeant();
        var authorEntry = Assert.Single((await Send(new GetSupplementReviewQuery(incident.Id, narrativeId))).History);
        Assert.Equal("Add the witness callback time.", authorEntry.Comments);
        Assert.False(authorEntry.CommentsHidden);

        ActAsLieutenant();
        var reviewerEntry = Assert.Single((await Send(new GetSupplementReviewQuery(incident.Id, narrativeId))).History);
        Assert.Equal("Add the witness callback time.", reviewerEntry.Comments);
        Assert.False(reviewerEntry.CommentsHidden);
    }

    [Fact]
    public async Task Soft_delete_and_lock_renewal_are_refused_while_frozen_and_concurrent_lock_loses_to_submit()
    {
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();
        var reviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));

        var deletePending = await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteNarrativeCommand(narrativeId)));
        Assert.Equal("supplement.review.pending", deletePending.Code);
        var renewPending = await Assert.ThrowsAsync<DomainException>(() => Send(new RenewNarrativeLockCommand(narrativeId)));
        Assert.Equal("supplement.review.pending", renewPending.Code);

        // Withdraw, then stage two concurrent contexts: one submits while another acquires an edit lock on the same link.
        await Send(new WithdrawSupplementReviewCommand(incident.Id, narrativeId, reviewId));

        await using var lockDb = CreateDb();
        await using var submitDb = CreateDb();
        var mod = _provider.CreateScope().ServiceProvider.GetRequiredService<Modules.Records.Domain.Abstractions.IModificationContext>();

        var lockedNarrative = await lockDb.Narratives.SingleAsync(n => n.Id == narrativeId);
        // Pre-load the link in lockDb so its original RowVersion matches the pre-submit row.
        _ = await lockDb.NarrativeLinks.SingleAsync(l => l.NarrativeId == narrativeId && l.IsSupplement);
        var submitLink = await submitDb.NarrativeLinks.SingleAsync(l => l.NarrativeId == narrativeId && l.IsSupplement);

        submitLink.SubmitSupplementForReview(Sergeant);
        await submitDb.SaveChangesAsync();

        // Save-time freeze touches the tracked link's RowVersion, so the racing lock save cannot land beside the submit.
        lockedNarrative.AcquireLock(mod, TimeSpan.FromMinutes(10), AgencyA);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => lockDb.SaveChangesAsync());

        // Approve, then confirm soft-delete and renew-lock are also refused once approved.
        ActAsLieutenant();
        var pendingId = (await SupplementLinkAsync(incident.Id, narrativeId)).PendingSupplementReview!.Id;
        await Send(new ApproveSupplementCommand(incident.Id, narrativeId, pendingId));

        ActAsSergeant();
        var deleteApproved = await Assert.ThrowsAsync<DomainException>(() => Send(new SoftDeleteNarrativeCommand(narrativeId)));
        Assert.Equal("incident.supplement.approved", deleteApproved.Code);
        var renewApproved = await Assert.ThrowsAsync<DomainException>(() => Send(new RenewNarrativeLockCommand(narrativeId)));
        Assert.Equal("incident.supplement.approved", renewApproved.Code);
    }

    [Fact]
    public async Task Under_self_approval_a_writer_approves_their_own_supplement_with_a_warning_audit_while_a_submitter_only_cannot()
    {
        await SetAsync(ConfigurationKeys.ReportApprovalMode, ReportApprovalModes.SelfApproval);
        var (incident, narrativeId) = await ApprovedWithSupplementAsync();

        // Lieutenant didn't write or edit the supplement; submitting it makes them submitter-only, who still cannot decide it.
        ActAsLieutenant();
        var firstReviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        Assert.Empty((await Send(new GetSupplementsAwaitingReviewQuery())).Items);
        var submitterRefused = await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ApproveSupplementCommand(incident.Id, narrativeId, firstReviewId)));
        Assert.Equal("supplement.review.submitter-approval", submitterRefused.Code);
        await Send(new WithdrawSupplementReviewCommand(incident.Id, narrativeId, firstReviewId));

        // Sergeant wrote the supplement: under SelfApproval they see it in their queue and approve it with a Warning audit row.
        ActAsSergeant();
        var secondReviewId = await Send(new SubmitSupplementForReviewCommand(incident.Id, narrativeId));
        var queued = Assert.Single((await Send(new GetSupplementsAwaitingReviewQuery())).Items);
        Assert.Equal(secondReviewId, queued.ReviewId);
        await Send(new ApproveSupplementCommand(incident.Id, narrativeId, secondReviewId));

        var link = await SupplementLinkAsync(incident.Id, narrativeId);
        Assert.Equal(ReviewStatuses.Approved, link.ReviewStatus);
        Assert.True(link.ApprovalWasSelf);
        await using var db = CreateDb();
        var audit = await db.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == link.Id && a.ActionType == "ReviewApproved")
            .SingleAsync();
        Assert.Equal("Warning", audit.Severity);
        Assert.Equal("Supplement self-approved.", audit.Message);
    }
}
