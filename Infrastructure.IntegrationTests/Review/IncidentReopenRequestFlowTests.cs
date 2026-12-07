using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Incidents.Commands.ArchiveIncident;
using Modules.Records.Application.Incidents.Commands.CloseIncident;
using Modules.Records.Application.Incidents.Commands.ReopenIncident;
using Modules.Records.Application.Incidents.Commands.VoidIncident;
using Modules.Records.Application.Incidents.Queries.GetIncidentActions;
using Modules.Records.Application.Incidents.Review.Commands;
using Modules.Records.Application.Incidents.Review.Queries;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.Entities;
using Shared.Infrastructure.Persistence;

namespace Infrastructure.IntegrationTests.Review;

/// <summary>
/// Roadmap 1.1 PR 8, reopen on request, end to end through the real handlers, authorization, the save-time freeze and
/// audit: someone who wrote a closed report asks for it to be reopened; a holder of incident.reopen approves (which
/// reopens it) or declines. Denials first.
/// </summary>
public sealed partial class IncidentReviewFlowTests
{
    /// <summary>The officer's report, approved by the sergeant and closed by the officer: what a request is made on.</summary>
    private async Task<Incident> ClosedReportAsync()
    {
        var incident = await ApprovedAsync();
        ActAsOfficer();
        await Send(new CloseIncidentCommand(incident.Id));
        return incident;
    }

    private async Task<Incident> StoredAsync(Guid incidentId)
    {
        await using var db = CreateDb();
        return await db.Incidents.IgnoreQueryFilters().AsNoTracking().SingleAsync(i => i.Id == incidentId);
    }

    [Fact]
    public async Task Only_a_writer_without_the_reopen_permission_asks()
    {
        var incident = await ClosedReportAsync();

        // A colleague who never wrote or changed the report.
        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Officer);
        Assert.Equal("incident.reopen-request.not-author", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RequestIncidentReopenCommand(incident.Id, "Reason.")))).Code);

        // Someone who may reopen reports reopens it instead.
        ActAsSergeant();
        Assert.Equal("incident.reopen-request.can-reopen", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new RequestIncidentReopenCommand(incident.Id, "Reason.")))).Code);

        // Someone who can't change incident reports at all.
        ActAs(Dispatcher, AgencyA, RoleNames.Analyst); // A reader who neither wrote nor reviews it (since 1.3 PR 6 a default dispatcher reads no report).
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new RequestIncidentReopenCommand(incident.Id, "Reason.")));

        // Another agency's report is not found.
        ActAs(Guid.NewGuid(), AgencyB, RoleNames.Officer);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new RequestIncidentReopenCommand(incident.Id, "Reason.")));

        Assert.Empty((await StoredAsync(incident.Id)).ReopenRequests);
    }

    [Fact]
    public async Task Only_a_holder_of_the_reopen_permission_in_the_agency_decides()
    {
        var incident = await ClosedReportAsync();
        ActAsOfficer();
        var requestId = await Send(new RequestIncidentReopenCommand(incident.Id, "The victim's address is wrong."));

        ActAs(Guid.NewGuid(), AgencyA, RoleNames.Officer);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new ApproveIncidentReopenRequestCommand(incident.Id, requestId)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new DeclineIncidentReopenRequestCommand(incident.Id, requestId, "No.")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Send(new GetReopenRequestsAwaitingDecisionQuery()));

        ActAs(OtherAgencySergeant, AgencyB, RoleNames.Supervisor, RoleNames.InvestigationsSupervisor);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new ApproveIncidentReopenRequestCommand(incident.Id, requestId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Send(new DeclineIncidentReopenRequestCommand(incident.Id, requestId, "No.")));
        Assert.Equal(0, (await Send(new GetReopenRequestsAwaitingDecisionQuery())).TotalCount);

        // The sergeant may not withdraw the officer's request: they decline it.
        ActAsSergeant();
        Assert.Equal("incident.reopen-request.withdraw-denied", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new WithdrawIncidentReopenRequestCommand(incident.Id, requestId)))).Code);

        var stored = await StoredAsync(incident.Id);
        Assert.Equal(RecordStatus.Closed, stored.Status);
        Assert.True(Assert.Single(stored.ReopenRequests).IsPending);
    }

    [Fact]
    public async Task Asked_and_approved_the_report_reopens_for_re_approval_and_the_request_is_no_change_to_it()
    {
        var incident = await ClosedReportAsync();
        var before = await StoredAsync(incident.Id);
        int contributorsBefore;
        await using (var db = CreateDb())
            contributorsBefore = await db.IncidentContributors.CountAsync(c => c.IncidentId == incident.Id);

        // The approved report is fixed, but asking is no amendment: the freeze lets it through.
        ActAsOfficer();
        var requestId = await Send(new RequestIncidentReopenCommand(incident.Id, "The victim's address is wrong."));

        var asked = await StoredAsync(incident.Id);
        Assert.Equal((before.ModifiedBy, before.ModifiedAt, before.ContentVersion), (asked.ModifiedBy, asked.ModifiedAt, asked.ContentVersion));
        var review = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.Equal(requestId, review.PendingReopenRequestId);
        Assert.True(review.Actions.CanWithdrawReopenRequest);
        Assert.False(review.Actions.CanApproveReopenRequest);
        Assert.False(review.Actions.CanRequestReopen);

        ActAsSergeant();
        var queue = await Send(new GetReopenRequestsAwaitingDecisionQuery());
        var item = Assert.Single(queue.Items);
        Assert.Equal((incident.Id, requestId, Officer, "The victim's address is wrong."), (item.IncidentId, item.RequestId, item.RequestedByUserId, item.Reason));
        review = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.True(review.Actions.CanApproveReopenRequest);
        Assert.True(review.Actions.CanDeclineReopenRequest);
        Assert.False(review.Actions.CanWithdrawReopenRequest);

        await Send(new ApproveIncidentReopenRequestCommand(incident.Id, requestId));

        var reopened = await StoredAsync(incident.Id);
        Assert.Equal(RecordStatus.Open, reopened.Status);
        Assert.Equal(ReviewStatuses.Reopened, reopened.ReviewStatus);
        Assert.Equal(("The victim's address is wrong.", Sergeant), (reopened.ReopenReason, reopened.ReopenedByUserId));
        var request = Assert.Single(reopened.ReopenRequests);
        Assert.Equal((ReopenRequestOutcomes.Approved, Sergeant), (request.Outcome, request.DecidedByUserId));
        Assert.Equal(0, (await Send(new GetReopenRequestsAwaitingDecisionQuery())).TotalCount);

        await using var check = CreateDb();
        // Neither asking nor approving is authorship: the sergeant may approve the resubmission.
        Assert.Equal(contributorsBefore, await check.IncidentContributors.CountAsync(c => c.IncidentId == incident.Id));
        var audit = await check.AuditLogReadModels.AsNoTracking().Where(a => a.AggregateId == incident.Id).ToListAsync();
        var requested = Assert.Single(audit, a => a.ActionType == "ReopenRequested");
        Assert.Equal(Officer, requested.UserId);
        Assert.Contains("The victim's address is wrong.", requested.Message);
        Assert.Equal(Sergeant, Assert.Single(audit, a => a.ActionType == "ReopenRequestApproved").UserId);

        // The officer corrects it and submits it again; the sergeant who reopened it approves it.
        ActAsOfficer();
        var resubmitted = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, resubmitted));
        Assert.Equal(ReviewStatuses.Approved, (await StoredAsync(incident.Id)).ReviewStatus);
    }

    [Fact]
    public async Task A_declined_request_keeps_the_report_closed_and_its_reason_for_the_requester_and_deciders()
    {
        var incident = await ClosedReportAsync();
        ActAsOfficer();
        var requestId = await Send(new RequestIncidentReopenCommand(incident.Id, "Reason."));

        ActAsSergeant();
        await Send(new DeclineIncidentReopenRequestCommand(incident.Id, requestId, "Add a supplement on the case instead."));

        var stored = await StoredAsync(incident.Id);
        Assert.Equal(RecordStatus.Closed, stored.Status);
        Assert.Equal(ReopenRequestOutcomes.Declined, Assert.Single(stored.ReopenRequests).Outcome);

        var forSergeant = Assert.Single((await Send(new GetIncidentReviewQuery(incident.Id))).ReopenRequests);
        Assert.Equal("Add a supplement on the case instead.", forSergeant.DeclineReason);
        ActAsOfficer();
        var forOfficer = await Send(new GetIncidentReviewQuery(incident.Id));
        Assert.Equal("Add a supplement on the case instead.", Assert.Single(forOfficer.ReopenRequests).DeclineReason);
        // Declined, the officer may ask again.
        Assert.True(forOfficer.Actions.CanRequestReopen);

        // Another reader sees that it was declined, by whom and when, not why; the request's own reason is the report's.
        ActAs(Dispatcher, AgencyA, RoleNames.Analyst); // A reader who neither wrote nor reviews it (since 1.3 PR 6 a default dispatcher reads no report).
        var forReader = Assert.Single((await Send(new GetIncidentReviewQuery(incident.Id))).ReopenRequests);
        Assert.Null(forReader.DeclineReason);
        Assert.True(forReader.DeclineReasonHidden);
        Assert.Equal(("Reason.", Sergeant), (forReader.Reason, forReader.DecidedByUserId));

        await using var check = CreateDb();
        var declined = Assert.Single(await check.AuditLogReadModels.AsNoTracking()
            .Where(a => a.AggregateId == incident.Id && a.ActionType == "ReopenRequestDeclined").ToListAsync());
        Assert.DoesNotContain("supplement", declined.Message);
    }

    [Fact]
    public async Task A_waiting_request_holds_the_archive_and_ends_with_a_one_step_reopen_or_a_void()
    {
        var incident = await ClosedReportAsync();
        ActAsOfficer();
        var first = await Send(new RequestIncidentReopenCommand(incident.Id, "First."));

        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.Admin);
        Assert.Equal("incident.reopen-request.pending",
            (await Assert.ThrowsAsync<DomainException>(() => Send(new ArchiveIncidentCommand(incident.Id)))).Code);
        var actions = (await Send(new GetIncidentActionsQuery(incident.Id)))!;
        Assert.Equal("incident.reopen-request.pending", actions.Archive.Code);
        Assert.True(actions.ApproveReopenRequest.Allowed);
        Assert.Equal("incident.reopen-request.can-reopen", actions.RequestReopen.Code);

        // The one-step reopen stays: the request ends with it, approved by the reopener.
        await Send(new ReopenIncidentCommand(incident.Id, "The DA called."));
        var reopened = await StoredAsync(incident.Id);
        Assert.Equal("The DA called.", reopened.ReopenReason);
        Assert.Equal((ReopenRequestOutcomes.Approved, Sergeant), (Assert.Single(reopened.ReopenRequests).Outcome, reopened.ReopenRequests[0].DecidedByUserId));

        // Approved and closed again, asked again, then voided: the void ends it.
        ActAsOfficer();
        var resubmitted = await Send(new SubmitIncidentForReviewCommand(incident.Id));
        ActAsSergeant();
        await Send(new ApproveIncidentReportCommand(incident.Id, resubmitted));
        ActAsOfficer();
        await Send(new CloseIncidentCommand(incident.Id));
        var second = await Send(new RequestIncidentReopenCommand(incident.Id, "Second."));
        Assert.NotEqual(first, second);
        ActAs(Sergeant, AgencyA, RoleNames.Supervisor, RoleNames.Admin);
        await Send(new VoidIncidentCommand(incident.Id, "Duplicate of another report."));

        var voided = await StoredAsync(incident.Id);
        Assert.Null(voided.PendingReopenRequest);
        Assert.Equal(ReopenRequestOutcomes.Withdrawn, voided.ReopenRequests.Single(r => r.Id == second).Outcome);
    }

    [Fact]
    public async Task The_requester_withdraws_and_a_stale_decision_is_refused()
    {
        var incident = await ClosedReportAsync();
        ActAsOfficer();
        var first = await Send(new RequestIncidentReopenCommand(incident.Id, "First."));
        await Send(new WithdrawIncidentReopenRequestCommand(incident.Id, first));
        var second = await Send(new RequestIncidentReopenCommand(incident.Id, "Second."));

        ActAsSergeant();
        Assert.Equal("incident.reopen-request.stale", (await Assert.ThrowsAsync<DomainException>(() =>
            Send(new ApproveIncidentReopenRequestCommand(incident.Id, first)))).Code);

        var stored = await StoredAsync(incident.Id);
        Assert.Equal(RecordStatus.Closed, stored.Status);
        Assert.Equal(ReopenRequestOutcomes.Withdrawn, stored.ReopenRequests.Single(r => r.Id == first).Outcome);
        Assert.Equal(second, stored.PendingReopenRequest!.Id);
    }

    [Fact]
    public async Task Two_authors_asking_at_the_same_moment_leave_one_request_waiting()
    {
        var incident = await ClosedReportAsync();
        var partner = Guid.NewGuid();
        await using (var db = CreateDb())
        {
            db.IncidentContributors.Add(new IncidentContributor(JurisdictionId, AgencyA, incident.Id, partner, DateTime.UtcNow.AddDays(-2)));
            await db.SaveChangesAsync();
        }

        // Both read the report before either saves.
        ActAsOfficer();
        await using var officerDb = CreateDb();
        var officerCopy = await officerDb.Incidents.SingleAsync(i => i.Id == incident.Id);
        await using var partnerDb = CreateDb();
        var partnerCopy = await partnerDb.Incidents.SingleAsync(i => i.Id == incident.Id);

        officerCopy.RequestReopen(new UserModificationContext(Officer), [Officer], "Officer's reason.");
        await officerDb.SaveChangesAsync();
        partnerCopy.RequestReopen(new UserModificationContext(partner), [partner], "Partner's reason.");
        // The filtered unique index refuses the second: the request's row is written before the incident's token is
        // checked. (The token on its own is what A_decline_racing_a_withdrawal_fails_on_one_side holds.)
        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => partnerDb.SaveChangesAsync());
        Assert.Contains("IncidentReopenRequests", refused.InnerException?.Message ?? string.Empty);

        var stored = await StoredAsync(incident.Id);
        Assert.Equal(Officer, Assert.Single(stored.ReopenRequests).RequestedByUserId);
    }

    [Fact]
    public async Task The_second_of_two_requests_at_the_same_moment_is_refused_as_one_already_waiting()
    {
        // The command read the report before the other writer's request landed, so the aggregate's own check passes; the
        // filtered unique index refuses the save, and the command answers it as the aggregate would, not as a failure.
        // The race is staged in one database: the partner's command holds the officer's earlier request as withdrawn
        // (tracked), and the database then has it waiting, as a request made between the read and the save would be.
        var incident = await ClosedReportAsync();
        var partner = Guid.NewGuid();
        await using (var db = CreateDb())
        {
            db.IncidentContributors.Add(new IncidentContributor(JurisdictionId, AgencyA, incident.Id, partner, DateTime.UtcNow.AddDays(-2)));
            await db.SaveChangesAsync();
        }
        ActAsOfficer();
        var officers = await Send(new RequestIncidentReopenCommand(incident.Id, "Officer's reason."));
        await Send(new WithdrawIncidentReopenRequestCommand(incident.Id, officers));

        ActAs(partner, AgencyA, RoleNames.Officer);
        await using var partnerDb = CreateDb();
        await partnerDb.Incidents.SingleAsync(i => i.Id == incident.Id);
        await using (var other = CreateDb())
            await other.Database.ExecuteSqlAsync($"UPDATE \"IncidentReopenRequests\" SET \"Outcome\" = {ReopenRequestOutcomes.Pending} WHERE \"Id\" = {officers}");

        var handler = new RequestIncidentReopenHandler(
            partnerDb, new ActorTenantProvider(_actor), new UserModificationContext(partner), new ActorUserContext(_actor));
        var refused = await Assert.ThrowsAsync<DomainException>(() =>
            handler.Handle(new RequestIncidentReopenCommand(incident.Id, "Partner's reason."), CancellationToken.None));

        Assert.Equal("incident.reopen-request.pending", refused.Code);
        var stored = await StoredAsync(incident.Id);
        Assert.Equal(officers, stored.PendingReopenRequest!.Id);
        Assert.Single(stored.ReopenRequests);
    }

    [Fact]
    public async Task A_decline_racing_an_approval_fails_on_one_side()
    {
        var incident = await ClosedReportAsync();
        ActAsOfficer();
        var requestId = await Send(new RequestIncidentReopenCommand(incident.Id, "Reason."));

        ActAsSergeant();
        await using var approverDb = CreateDb();
        var approving = await approverDb.Incidents.SingleAsync(i => i.Id == incident.Id);
        await using var declinerDb = CreateDb();
        var declining = await declinerDb.Incidents.SingleAsync(i => i.Id == incident.Id);

        approving.ApproveReopenRequest(requestId, new UserModificationContext(Sergeant), TimeSpan.FromMinutes(10), approvalRequired: true);
        await approverDb.SaveChangesAsync();
        declining.DeclineReopenRequest(requestId, new UserModificationContext(OtherSergeant), "No.");
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => declinerDb.SaveChangesAsync());

        var stored = await StoredAsync(incident.Id);
        Assert.Equal(RecordStatus.Open, stored.Status);
        Assert.Equal(ReopenRequestOutcomes.Approved, Assert.Single(stored.ReopenRequests).Outcome);
    }

    [Fact]
    public async Task A_decline_racing_a_withdrawal_fails_on_one_side()
    {
        // Neither changes the incident's own columns: only its concurrency token, which every step on a request moves,
        // keeps the request from being declined and withdrawn both.
        var incident = await ClosedReportAsync();
        ActAsOfficer();
        var requestId = await Send(new RequestIncidentReopenCommand(incident.Id, "Reason."));

        await using var withdrawerDb = CreateDb();
        var withdrawing = await withdrawerDb.Incidents.SingleAsync(i => i.Id == incident.Id);
        await using var declinerDb = CreateDb();
        var declining = await declinerDb.Incidents.SingleAsync(i => i.Id == incident.Id);

        declining.DeclineReopenRequest(requestId, new UserModificationContext(Sergeant), "No.");
        await declinerDb.SaveChangesAsync();
        withdrawing.WithdrawReopenRequest(requestId, new UserModificationContext(Officer));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => withdrawerDb.SaveChangesAsync());

        var stored = await StoredAsync(incident.Id);
        var request = Assert.Single(stored.ReopenRequests);
        Assert.Equal((ReopenRequestOutcomes.Declined, Sergeant, "No."), (request.Outcome, request.DecidedByUserId, request.DeclineReason));
    }

    [Fact]
    public async Task Each_step_of_a_request_keeps_the_report_facts_in_step_with_the_incident()
    {
        var incident = await ClosedReportAsync();

        async Task AssertFactsInStepAsync()
        {
            var stored = await StoredAsync(incident.Id);
            await using var db = CreateDb();
            var fact = await db.IncidentFacts.IgnoreQueryFilters().SingleAsync(f => f.IncidentId == incident.Id);
            Assert.Equal(stored.Version, fact.SourceVersion);
        }

        ActAsOfficer();
        var first = await Send(new RequestIncidentReopenCommand(incident.Id, "The victim's address is wrong."));
        await AssertFactsInStepAsync();

        await Send(new WithdrawIncidentReopenRequestCommand(incident.Id, first));
        await AssertFactsInStepAsync();

        var second = await Send(new RequestIncidentReopenCommand(incident.Id, "The victim's address is wrong."));
        ActAsSergeant();
        await Send(new DeclineIncidentReopenRequestCommand(incident.Id, second, "Add a supplement instead."));
        await AssertFactsInStepAsync();
    }
}
