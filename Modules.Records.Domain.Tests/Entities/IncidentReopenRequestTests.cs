using Modules.Records.Domain.Abstractions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Policies;
using Modules.Records.Domain.Common.Primitives;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Factories;
using Modules.Records.Domain.ValueObjects;

namespace Modules.Records.Domain.Tests.Entities;

/// <summary>
/// Roadmap 1.1 PR 8: someone who wrote a closed report asks for it to be reopened; someone who may reopen reports
/// approves (which reopens it with the request's reason) or declines with a reason. The one-step reopen stays, and ends
/// a request still waiting. The handlers check the permissions; these tests hold the rules on the aggregate.
/// </summary>
public sealed class IncidentReopenRequestTests
{
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Partner = Guid.NewGuid();
    private static readonly Guid Sergeant = Guid.NewGuid();
    private static readonly Guid Lieutenant = Guid.NewGuid();
    private static readonly TimeSpan LockTimeout = TimeSpan.FromMinutes(10);

    [Fact]
    public void An_author_asks_with_a_reason_and_nothing_the_report_says_changes()
    {
        var incident = Closed();

        var request = incident.RequestReopen(Ctx(Officer), [Officer], "  The victim's address is wrong.  ");

        Assert.Same(request, incident.PendingReopenRequest);
        Assert.Equal((Officer, "The victim's address is wrong.", ReopenRequestOutcomes.Pending),
            (request.RequestedByUserId, request.Reason, request.Outcome));
        Assert.Equal(RecordStatus.Closed, incident.Status);
        Assert.Null(incident.ReopenedAtUtc);
        var raised = Assert.Single(incident.DomainEvents);
        var requested = Assert.IsType<IncidentReopenRequestedDomainEvent>(raised);
        Assert.Equal((incident.Id, request.Id, Officer, "The victim's address is wrong."),
            (requested.IncidentId, requested.RequestId, requested.UserId, requested.Reason));
    }

    [Fact]
    public void Someone_who_changed_the_report_may_ask_and_someone_who_did_not_may_not()
    {
        var incident = Closed();

        Assert.Equal("incident.reopen-request.not-author",
            Assert.Throws<DomainException>(() => incident.RequestReopen(Ctx(Partner), [Officer], "Reason.")).Code);

        incident.RequestReopen(Ctx(Partner), [Officer, Partner], "I added the witness and misspelled her name.");
        Assert.Equal(Partner, incident.PendingReopenRequest!.RequestedByUserId);
    }

    [Theory]
    [InlineData("", "incident.reopen-request.reason-required")]
    [InlineData("   ", "incident.reopen-request.reason-required")]
    public void A_request_needs_a_reason(string reason, string code)
    {
        var incident = Closed();
        Assert.Equal(code, Assert.Throws<DomainException>(() => incident.RequestReopen(Ctx(Officer), [Officer], reason)).Code);
        Assert.Empty(incident.ReopenRequests);
    }

    [Fact]
    public void A_reason_is_at_most_the_reopen_reasons_length()
    {
        var incident = Closed();
        Assert.Equal("incident.reopen-request.reason-too-long", Assert.Throws<DomainException>(
            () => incident.RequestReopen(Ctx(Officer), [Officer], new string('x', ReopenRequestOutcomes.MaxReasonLength + 1))).Code);
        incident.RequestReopen(Ctx(Officer), [Officer], new string('x', ReopenRequestOutcomes.MaxReasonLength));
        Assert.Equal(Incident.ReopenReasonMaxLength, ReopenRequestOutcomes.MaxReasonLength);
    }

    [Fact]
    public void Only_a_closed_report_is_asked_for()
    {
        var open = Opened();
        Assert.Equal("incident.reopen.not-closed", Assert.Throws<DomainException>(() => open.RequestReopen(Ctx(Officer), [Officer], "Reason.")).Code);

        var archived = Closed();
        archived.Archive(Ctx(Sergeant), Lifecycle());
        var refused = Assert.Throws<DomainException>(() => archived.RequestReopen(Ctx(Officer), [Officer], "Reason."));
        Assert.Equal("incident.reopen.not-closed", refused.Code);
        Assert.Contains("Archived", refused.Message);

        var voided = Closed();
        voided.Void("Duplicate.", Ctx(Sergeant), LockTimeout);
        Assert.Equal("incident.reopen.not-closed", Assert.Throws<DomainException>(() => voided.RequestReopen(Ctx(Officer), [Officer], "Reason.")).Code);
    }

    [Fact]
    public void Someone_who_may_reopen_reports_reopens_instead_once_the_report_could_be_reopened()
    {
        var closed = Closed();
        Assert.Equal("incident.reopen-request.can-reopen", Assert.Throws<DomainException>(
            () => closed.RequestReopen(Ctx(Officer), [Officer], "Reason.", mayReopenReports: true)).Code);
        Assert.Empty(closed.ReopenRequests);

        // The report's own state is said first, as the review read says it: an open report is not reopened by anyone.
        Assert.Equal("incident.reopen.not-closed", Assert.Throws<DomainException>(
            () => Opened().RequestReopen(Ctx(Officer), [Officer], "Reason.", mayReopenReports: true)).Code);
    }

    [Fact]
    public void One_request_waits_at_a_time()
    {
        var incident = Closed();
        incident.RequestReopen(Ctx(Officer), [Officer, Partner], "First.");

        Assert.Equal("incident.reopen-request.pending",
            Assert.Throws<DomainException>(() => incident.RequestReopen(Ctx(Partner), [Officer, Partner], "Second.")).Code);
        Assert.Single(incident.ReopenRequests);
    }

    [Fact]
    public void Approving_reopens_the_report_with_the_requests_reason_by_the_approver()
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "The victim's address is wrong.");
        incident.ClearDomainEvents();

        incident.ApproveReopenRequest(request.Id, Ctx(Sergeant), LockTimeout, approvalRequired: true);

        Assert.Equal(RecordStatus.Open, incident.Status);
        Assert.Equal(ReviewStatuses.Reopened, incident.ReviewStatus);
        Assert.Equal(("The victim's address is wrong.", Sergeant), (incident.ReopenReason, incident.ReopenedByUserId));
        Assert.Equal((ReopenRequestOutcomes.Approved, Sergeant), (request.Outcome, request.DecidedByUserId));
        Assert.NotNull(request.DecidedAtUtc);
        Assert.Null(incident.PendingReopenRequest);
        Assert.Single(incident.DomainEvents.OfType<LifecycleStatusChangedDomainEvent<Incident>>());
        Assert.Single(incident.DomainEvents.OfType<IncidentReopenedDomainEvent>());
        var approved = Assert.Single(incident.DomainEvents.OfType<IncidentReopenRequestApprovedDomainEvent>());
        Assert.Equal((request.Id, Sergeant, Officer, false),
            (approved.RequestId, approved.UserId, approved.RequestedByUserId, approved.ReopenedDirectly));
    }

    [Fact]
    public void Where_no_approval_is_required_the_approved_reopen_behaves_as_before_review()
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "Reason.");

        incident.ApproveReopenRequest(request.Id, Ctx(Sergeant), LockTimeout, approvalRequired: false);

        Assert.Equal(ReviewStatuses.NotRequired, incident.ReviewStatus);
    }

    [Fact]
    public void Declining_keeps_the_report_closed_with_the_reason_on_the_request_not_in_the_event()
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "Reason.");
        incident.ClearDomainEvents();

        incident.DeclineReopenRequest(request.Id, Ctx(Sergeant), "  Add a supplement instead.  ");

        Assert.Equal(RecordStatus.Closed, incident.Status);
        Assert.Equal((ReopenRequestOutcomes.Declined, Sergeant, "Add a supplement instead."),
            (request.Outcome, request.DecidedByUserId, request.DeclineReason));
        var declined = Assert.IsType<IncidentReopenRequestDeclinedDomainEvent>(Assert.Single(incident.DomainEvents));
        Assert.Equal((request.Id, Sergeant, Officer), (declined.RequestId, declined.UserId, declined.RequestedByUserId));
        Assert.DoesNotContain(typeof(IncidentReopenRequestDeclinedDomainEvent).GetProperties(), p => p.PropertyType == typeof(string));

        // A declined request leaves room for a new one.
        incident.RequestReopen(Ctx(Officer), [Officer], "The DA asked for it.");
        Assert.Equal(2, incident.ReopenRequests.Count);
    }

    [Theory]
    [InlineData("", "incident.reopen-request.decline-reason-required")]
    [InlineData("  ", "incident.reopen-request.decline-reason-required")]
    public void A_decline_needs_a_reason(string reason, string code)
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "Reason.");

        Assert.Equal(code, Assert.Throws<DomainException>(() => incident.DeclineReopenRequest(request.Id, Ctx(Sergeant), reason)).Code);
        Assert.Equal("incident.reopen-request.decline-reason-too-long", Assert.Throws<DomainException>(() =>
            incident.DeclineReopenRequest(request.Id, Ctx(Sergeant), new string('x', ReopenRequestOutcomes.MaxReasonLength + 1))).Code);
        Assert.True(request.IsPending);
    }

    [Fact]
    public void The_requester_never_decides_their_own_request()
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "Reason.");

        Assert.Equal("incident.reopen-request.own",
            Assert.Throws<DomainException>(() => incident.ApproveReopenRequest(request.Id, Ctx(Officer), LockTimeout, true)).Code);
        Assert.Equal("incident.reopen-request.own",
            Assert.Throws<DomainException>(() => incident.DeclineReopenRequest(request.Id, Ctx(Officer), "No.")).Code);
        Assert.Equal(RecordStatus.Closed, incident.Status);
        Assert.True(request.IsPending);
    }

    [Fact]
    public void Only_the_requester_withdraws()
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "Reason.");

        Assert.Equal("incident.reopen-request.withdraw-denied",
            Assert.Throws<DomainException>(() => incident.WithdrawReopenRequest(request.Id, Ctx(Sergeant))).Code);

        incident.ClearDomainEvents();
        incident.WithdrawReopenRequest(request.Id, Ctx(Officer));

        Assert.Equal((ReopenRequestOutcomes.Withdrawn, Officer), (request.Outcome, request.DecidedByUserId));
        var withdrawn = Assert.IsType<IncidentReopenRequestWithdrawnDomainEvent>(Assert.Single(incident.DomainEvents));
        Assert.False(withdrawn.OnVoid);
        Assert.False(withdrawn.OnReopen);
    }

    [Fact]
    public void A_decision_names_the_request_waiting_now()
    {
        var incident = Closed();
        var first = incident.RequestReopen(Ctx(Officer), [Officer], "First.");
        incident.WithdrawReopenRequest(first.Id, Ctx(Officer));

        Assert.Equal("incident.reopen-request.not-pending",
            Assert.Throws<DomainException>(() => incident.DeclineReopenRequest(first.Id, Ctx(Sergeant), "No.")).Code);

        incident.RequestReopen(Ctx(Officer), [Officer], "Second.");
        Assert.Equal("incident.reopen-request.stale",
            Assert.Throws<DomainException>(() => incident.ApproveReopenRequest(first.Id, Ctx(Sergeant), LockTimeout, true)).Code);
        Assert.Equal("incident.reopen-request.stale",
            Assert.Throws<DomainException>(() => incident.WithdrawReopenRequest(first.Id, Ctx(Officer))).Code);
        Assert.Equal(RecordStatus.Closed, incident.Status);
    }

    [Fact]
    public void The_one_step_reopen_stays_and_ends_a_request_still_waiting_as_approved()
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "The officer's reason.");
        incident.ClearDomainEvents();

        incident.Reopen("The lieutenant's own reason.", Ctx(Lieutenant), LockTimeout, approvalRequired: true);

        Assert.Equal(RecordStatus.Open, incident.Status);
        Assert.Equal("The lieutenant's own reason.", incident.ReopenReason);
        Assert.Equal((ReopenRequestOutcomes.Approved, Lieutenant), (request.Outcome, request.DecidedByUserId));
        Assert.True(Assert.Single(incident.DomainEvents.OfType<IncidentReopenRequestApprovedDomainEvent>()).ReopenedDirectly);
    }

    [Fact]
    public void A_requester_who_reopens_the_report_themselves_withdraws_their_request()
    {
        // They gained the permission to reopen reports after asking.
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "Reason.");
        incident.ClearDomainEvents();

        incident.Reopen("Reason.", Ctx(Officer), LockTimeout);

        Assert.Equal(ReopenRequestOutcomes.Withdrawn, request.Outcome);
        Assert.True(Assert.Single(incident.DomainEvents.OfType<IncidentReopenRequestWithdrawnDomainEvent>()).OnReopen);
        Assert.Empty(incident.DomainEvents.OfType<IncidentReopenRequestApprovedDomainEvent>());
    }

    [Fact]
    public void A_one_step_reopen_with_no_request_raises_nothing_about_requests()
    {
        var incident = Closed();
        incident.Reopen("Reason.", Ctx(Sergeant), LockTimeout);
        Assert.DoesNotContain(incident.DomainEvents, e => e.GetType().Name.Contains("ReopenRequest"));
    }

    [Fact]
    public void Voiding_ends_a_waiting_request()
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "Reason.");
        incident.ClearDomainEvents();

        incident.Void("Duplicate report.", Ctx(Sergeant), LockTimeout);

        Assert.Equal((ReopenRequestOutcomes.Withdrawn, Sergeant), (request.Outcome, request.DecidedByUserId));
        Assert.True(Assert.Single(incident.DomainEvents.OfType<IncidentReopenRequestWithdrawnDomainEvent>()).OnVoid);
    }

    [Fact]
    public void A_report_with_a_waiting_request_is_not_archived()
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "Reason.");

        Assert.Equal("incident.reopen-request.pending", Assert.Throws<DomainException>(() => incident.Archive(Ctx(Sergeant), Lifecycle())).Code);
        Assert.Equal(RecordStatus.Closed, incident.Status);

        incident.DeclineReopenRequest(request.Id, Ctx(Sergeant), "Nothing to change.");
        incident.Archive(Ctx(Sergeant), Lifecycle());
        Assert.Equal(RecordStatus.Archived, incident.Status);
    }

    [Fact]
    public void Approval_follows_the_reopen_rules_for_someone_else_editing()
    {
        var incident = Closed();
        var request = incident.RequestReopen(Ctx(Officer), [Officer], "Reason.");
        // A lock left on a closed report by someone with the closed-record override.
        typeof(LockableAggregateRoot<Incident>).GetProperty(nameof(Incident.LockedByUserId))!.SetValue(incident, Partner);
        typeof(LockableAggregateRoot<Incident>).GetProperty(nameof(Incident.LockedAtUtc))!.SetValue(incident, DateTime.UtcNow);

        Assert.Equal("record.locked", Assert.Throws<DomainException>(
            () => incident.ApproveReopenRequest(request.Id, Ctx(Sergeant), LockTimeout, true)).Code);
        Assert.True(request.IsPending);
        Assert.Equal(RecordStatus.Closed, incident.Status);
    }

    // ---- Helpers ----

    private static Incident Opened()
    {
        var incident = new IncidentFactory().Create(new CreateIncidentRequest
        {
            JurisdictionId = Guid.NewGuid(),
            AgencyId = Guid.NewGuid(),
            Details = new IncidentDetails { IncidentNum = "26-000001", LocalNum = "", Description = "Burglary", CFSNum = "" },
        });
        incident.Open(Ctx(Officer), Lifecycle());
        incident.ClearDomainEvents();
        return incident;
    }

    private static Incident Closed()
    {
        var incident = Opened();
        incident.Close(Ctx(Officer), Lifecycle(), approvalRequiredNow: false);
        incident.ClearDomainEvents();
        return incident;
    }

    private static IModificationContext Ctx(Guid userId) => new TestContext(userId);

    private static ILifecyclePolicy<Incident> Lifecycle() =>
        new DefaultLifecyclePolicy<Incident>(new DefaultClosePolicy<Incident>());

    private sealed record TestContext(Guid UserId) : IModificationContext
    {
        public bool CanOverrideLocks => false;
        public bool CanModifyClosedRecords => false;
        public bool IsSystem => false;
    }
}
