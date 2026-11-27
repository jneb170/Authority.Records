using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed partial class CaseTests
{
    private static readonly Guid SergeantB = Guid.NewGuid();

    // ---- One step ----

    [Fact]
    public void Suspend_BySupervisor_RecordsApprovedRequest_WithoutRequestEvents()
    {
        var c = AssignedCase();

        c.Suspend(CaseDispositions.LeadsExhausted, "Canvass negative.", Sergeant, Now, openTaskCount: 0);

        var request = Assert.Single(c.ClosureRequests);
        Assert.Equal(CaseClosureRequests.Suspend, request.Kind);
        Assert.Equal(CaseClosureRequests.Approved, request.Outcome);
        Assert.Equal(Sergeant, request.RequestedByUserId);
        Assert.Equal(Sergeant, request.DecidedByUserId);
        Assert.True(request.WasSelfDecided);
        Assert.Null(c.PendingClosureRequest);
        Assert.IsType<CaseStatusChangedDomainEvent>(Assert.Single(c.DomainEvents));
    }

    [Fact]
    public void Suspend_ByOwnInvestigator_NeedsApproval_UnlessAgencyAllowsIt()
    {
        var c = AssignedCase();

        var ex = Assert.Throws<DomainException>(() =>
            c.Suspend(CaseDispositions.LeadsExhausted, "Canvass negative.", DetectiveA, Now, openTaskCount: 0));
        Assert.Equal("case.approve.own-case", ex.Code);
        Assert.Empty(c.ClosureRequests);
        Assert.Equal(CaseStatus.Active, c.Status);

        c.Suspend(CaseDispositions.LeadsExhausted, "Canvass negative.", DetectiveA, Now, openTaskCount: 0, selfApprovalAllowed: true);
        Assert.Equal(CaseStatus.Suspended, c.Status);
        Assert.Equal(DetectiveA, Assert.Single(c.ClosureRequests).DecidedByUserId);
    }

    [Fact]
    public void Close_BySupervisorHoldingTheCase_NeedsAnotherApprover()
    {
        var c = AssignedCase(to: Sergeant);

        var ex = Assert.Throws<DomainException>(() =>
            c.Close(CaseDispositions.Unfounded, "No offense occurred.", false, Sergeant, Now, openTaskCount: 0));

        Assert.Equal("case.approve.own-case", ex.Code);
    }

    [Fact]
    public void Close_UnassignedCase_BySupervisor_InOneStep()
    {
        var c = OpenCase();
        c.ScreenIn(unitId: null, Sergeant, Now);

        c.Close(CaseDispositions.ReferredToOtherAgency, "Sent to the sheriff's office.", false, Sergeant, Now, openTaskCount: 0);

        Assert.Equal(CaseStatus.Closed, c.Status);
        Assert.Equal(CaseClosureRequests.Close, Assert.Single(c.ClosureRequests).Kind);
    }

    // ---- Request ----

    [Fact]
    public void RequestSuspension_WaitsForApproval_CaseUnchanged()
    {
        var c = AssignedCase();
        var historyRows = c.StatusChanges.Count;

        var request = c.RequestSuspension(CaseDispositions.LeadsExhausted, "  Canvass and pawn checks negative.  ", DetectiveA, Now, openTaskCount: 0);

        Assert.Same(request, c.PendingClosureRequest);
        Assert.True(request.IsPending);
        Assert.Equal("Canvass and pawn checks negative.", request.Reason);
        Assert.Equal(CaseStatus.Active, c.Status);
        Assert.Null(c.Disposition);
        Assert.Equal(historyRows, c.StatusChanges.Count);

        var evt = Assert.IsType<CaseClosureRequestedDomainEvent>(Assert.Single(c.DomainEvents));
        Assert.Equal(request.Id, evt.RequestId);
        Assert.Equal(CaseClosureRequests.Suspend, evt.Kind);
        Assert.Equal(CaseDispositions.LeadsExhausted, evt.Disposition);
    }

    [Theory]
    [InlineData(CaseDispositions.Unfounded, "", 0, "case.reason.required")]
    [InlineData("Whatever", "Done.", 0, "case.close.disposition")]
    [InlineData(CaseDispositions.ClosedAtIntake, "Done.", 0, "case.close.intake-screen")]
    [InlineData(CaseDispositions.ClearedByArrest, "Done.", 0, "case.close.no-arrest")]
    [InlineData(CaseDispositions.Unfounded, "Done.", 1, "case.open-tasks")]
    public void RequestClosure_AppliesTheClosingRules(string disposition, string reason, int openTasks, string code)
    {
        var c = AssignedCase();

        var ex = Assert.Throws<DomainException>(() =>
            c.RequestClosure(disposition, reason, incidentHasLinkedArrest: false, DetectiveA, Now, openTasks));

        Assert.Equal(code, ex.Code);
        Assert.Empty(c.ClosureRequests);
    }

    [Fact]
    public void RequestSuspension_UnassignedCase_Throws()
    {
        var ex = Assert.Throws<DomainException>(() =>
            OpenCase().RequestSuspension(CaseDispositions.LeadsExhausted, "No leads.", Sergeant, Now, openTaskCount: 0));
        Assert.Equal("case.suspend.not-working", ex.Code);
    }

    [Fact]
    public void RequestClosure_OfSuspendedCase_IsAllowed()
    {
        var c = AssignedCase();
        c.Suspend(CaseDispositions.LeadsExhausted, "No leads.", Sergeant, Now, openTaskCount: 0);

        c.RequestClosure(CaseDispositions.ProsecutionDeclined, "DA declined on review.", false, DetectiveA, Now.AddDays(30), openTaskCount: 0);

        Assert.Equal(CaseClosureRequests.Close, c.PendingClosureRequest!.Kind);
    }

    [Fact]
    public void Request_WhileAnotherWaits_Throws_AndOneStepCloseIsBlockedToo()
    {
        var c = AssignedCase();
        c.RequestSuspension(CaseDispositions.LeadsExhausted, "No leads.", DetectiveA, Now, openTaskCount: 0);

        Assert.Equal("case.request.pending", Assert.Throws<DomainException>(() =>
            c.RequestClosure(CaseDispositions.Unfounded, "No offense.", false, DetectiveA, Now, openTaskCount: 0)).Code);
        Assert.Equal("case.request.pending", Assert.Throws<DomainException>(() =>
            c.Close(CaseDispositions.Unfounded, "No offense.", false, Sergeant, Now, openTaskCount: 0)).Code);
    }

    // ---- Approve ----

    [Fact]
    public void ADecision_NamesTheRequestItDecides_AndOneReadThenAskedAgainIsRefused()
    {
        // The conductor's ruling (1.25 slice D): request A is read, withdrawn and asked again as B with another
        // disposition; approving or returning A is refused as a change made since it was read, and changes nothing.
        var c = AssignedCase();
        var read = c.RequestClosure(CaseDispositions.Unfounded, "Victim recanted.", incidentHasLinkedArrest: false, DetectiveA, Now, openTaskCount: 0);
        c.WithdrawClosureRequest(DetectiveA, Now.AddMinutes(1));
        var askedAgain = c.RequestSuspension(CaseDispositions.LeadsExhausted, "No leads.", DetectiveA, Now.AddMinutes(2), openTaskCount: 0);

        Assert.Equal(RecordVersionConflictException.ConflictCode, Assert.Throws<RecordVersionConflictException>(() =>
            c.ApproveClosureRequest(null, Sergeant, selfApprovalAllowed: false, incidentHasLinkedArrest: false, openTaskCount: 0, Now.AddDays(1),
                expectedRequestId: read.Id)).Code);
        Assert.Throws<RecordVersionConflictException>(() => c.ReturnClosureRequest("Not this one.", Sergeant, Now.AddDays(1), read.Id));
        Assert.Equal((askedAgain, CaseStatus.Active), (c.PendingClosureRequest, c.Status));

        c.ApproveClosureRequest(null, Sergeant, selfApprovalAllowed: false, incidentHasLinkedArrest: false, openTaskCount: 0, Now.AddDays(1),
            expectedRequestId: askedAgain.Id);
        Assert.Equal(CaseStatus.Suspended, c.Status);
        // Decided, it is no longer the one waiting.
        Assert.Throws<RecordVersionConflictException>(() => c.EnsurePendingRequestIs(askedAgain.Id));
    }

    [Fact]
    public void Approve_SuspendsWithWhatWasAsked_ByTheApprover()
    {
        var c = AssignedCase();
        var request = c.RequestSuspension(CaseDispositions.VictimUnreachable, "Three calls, letter sent.", DetectiveA, Now, openTaskCount: 0);
        c.ClearDomainEvents();

        c.ApproveClosureRequest("  Agreed.  ", Sergeant, selfApprovalAllowed: false, incidentHasLinkedArrest: false, openTaskCount: 0, Now.AddDays(1));

        Assert.Equal(CaseStatus.Suspended, c.Status);
        Assert.Equal(CaseDispositions.VictimUnreachable, c.Disposition);
        Assert.Equal("Three calls, letter sent.", c.DispositionReason);
        Assert.Equal(DetectiveA, c.PrimaryInvestigatorUserId);
        Assert.Equal(CaseClosureRequests.Approved, request.Outcome);
        Assert.Equal(Sergeant, request.DecidedByUserId);
        Assert.Equal("Agreed.", request.DecisionNote);
        Assert.False(request.WasSelfDecided);
        Assert.Null(c.PendingClosureRequest);

        var last = c.StatusChanges[^1];
        Assert.Equal(Sergeant, last.ByUserId);
        Assert.Equal(CaseStatus.Suspended, last.ToStatus);

        Assert.Collection(c.DomainEvents,
            e => Assert.Equal(CaseClosureRequests.Approved, Assert.IsType<CaseClosureRequestDecidedDomainEvent>(e).Outcome),
            e => Assert.Equal(CaseStatus.Suspended, Assert.IsType<CaseStatusChangedDomainEvent>(e).NewStatus));
    }

    [Fact]
    public void Approve_Closure_ClosesWithDisposition()
    {
        var c = AssignedCase();
        c.RequestClosure(CaseDispositions.ClearedByArrest, "Suspect arrested.", incidentHasLinkedArrest: true, DetectiveA, Now, openTaskCount: 0);

        c.ApproveClosureRequest(null, Sergeant, false, incidentHasLinkedArrest: true, openTaskCount: 0, Now.AddDays(1));

        Assert.Equal(CaseStatus.Closed, c.Status);
        Assert.Equal(CaseDispositions.ClearedByArrest, c.Disposition);
        Assert.Equal(Now.AddDays(1), c.ClosedAtUtc);
    }

    [Fact]
    public void Approve_ByTheInvestigatorOrRequester_Throws_UnlessSelfApprovalAllowed()
    {
        var c = AssignedCase();
        c.RequestSuspension(CaseDispositions.LeadsExhausted, "No leads.", DetectiveA, Now, openTaskCount: 0);

        Assert.Equal("case.approve.own-case", Assert.Throws<DomainException>(() =>
            c.ApproveClosureRequest(null, DetectiveA, false, false, 0, Now)).Code);

        c.ApproveClosureRequest(null, DetectiveA, selfApprovalAllowed: true, false, 0, Now);
        Assert.Equal(CaseStatus.Suspended, c.Status);
    }

    [Fact]
    public void Approve_RechecksTheRules_AsTheCaseStandsNow()
    {
        var c = AssignedCase();
        c.RequestClosure(CaseDispositions.ClearedByArrest, "Suspect arrested.", incidentHasLinkedArrest: true, DetectiveA, Now, openTaskCount: 0);

        Assert.Equal("case.open-tasks", Assert.Throws<DomainException>(() =>
            c.ApproveClosureRequest(null, Sergeant, false, true, openTaskCount: 1, Now)).Code);
        Assert.Equal("case.close.no-arrest", Assert.Throws<DomainException>(() =>
            c.ApproveClosureRequest(null, Sergeant, false, incidentHasLinkedArrest: false, 0, Now)).Code);

        Assert.NotNull(c.PendingClosureRequest);
        Assert.Equal(CaseStatus.Active, c.Status);
    }

    [Fact]
    public void Approve_WithNothingWaiting_Throws()
    {
        Assert.Equal("case.request.none", Assert.Throws<DomainException>(() =>
            AssignedCase().ApproveClosureRequest(null, Sergeant, false, false, 0, Now)).Code);
    }

    // ---- Return and withdraw ----

    [Fact]
    public void Return_KeepsTheCaseOpen_WithTheNote_AndAllowsANewRequest()
    {
        var c = AssignedCase();
        var first = c.RequestSuspension(CaseDispositions.LeadsExhausted, "No leads.", DetectiveA, Now, openTaskCount: 0);
        c.ClearDomainEvents();

        c.ReturnClosureRequest("  Check the pawn database first.  ", Sergeant, Now.AddHours(2));

        Assert.Equal(CaseClosureRequests.Returned, first.Outcome);
        Assert.Equal("Check the pawn database first.", first.DecisionNote);
        Assert.Equal(CaseStatus.Active, c.Status);
        Assert.Null(c.PendingClosureRequest);
        Assert.Same(first, c.LatestClosureRequest);
        Assert.Equal(CaseClosureRequests.Returned,
            Assert.IsType<CaseClosureRequestDecidedDomainEvent>(Assert.Single(c.DomainEvents)).Outcome);

        var second = c.RequestSuspension(CaseDispositions.LeadsExhausted, "Pawn check negative too.", DetectiveA, Now.AddDays(2), openTaskCount: 0);
        Assert.Same(second, c.LatestClosureRequest);
        Assert.Equal(2, c.ClosureRequests.Count);
    }

    [Fact]
    public void Return_NeedsANote_AndNotByTheRequester()
    {
        var c = AssignedCase();
        c.RequestSuspension(CaseDispositions.LeadsExhausted, "No leads.", DetectiveA, Now, openTaskCount: 0);

        Assert.Equal("case.reason.required", Assert.Throws<DomainException>(() => c.ReturnClosureRequest(" ", Sergeant, Now)).Code);
        Assert.Equal("case.request.own", Assert.Throws<DomainException>(() => c.ReturnClosureRequest("No.", DetectiveA, Now)).Code);
        Assert.NotNull(c.PendingClosureRequest);
    }

    [Fact]
    public void Withdraw_EndsTheRequest()
    {
        var c = AssignedCase();
        var request = c.RequestClosure(CaseDispositions.Unfounded, "Victim recanted.", false, DetectiveA, Now, openTaskCount: 0);

        c.WithdrawClosureRequest(DetectiveA, Now.AddHours(1));

        Assert.Equal(CaseClosureRequests.Withdrawn, request.Outcome);
        Assert.Null(c.PendingClosureRequest);
        Assert.Equal(CaseStatus.Active, c.Status);
    }

    [Fact]
    public void Reassign_WithdrawsTheWaitingRequest_ButAUnitChangeDoesNot()
    {
        var c = AssignedCase();
        var request = c.RequestSuspension(CaseDispositions.LeadsExhausted, "No leads.", DetectiveA, Now, openTaskCount: 0);

        c.Assign(DetectiveA, unitId: Guid.NewGuid(), reason: null, Sergeant, Now);
        Assert.True(request.IsPending);

        c.Assign(DetectiveB, unitId: null, reason: "Transfer.", SergeantB, Now.AddHours(1));
        Assert.Equal(CaseClosureRequests.Withdrawn, request.Outcome);
        Assert.Equal("The case was reassigned.", request.DecisionNote);
        Assert.Equal(SergeantB, request.DecidedByUserId);
    }

    [Fact]
    public void Unassign_WithdrawsTheWaitingRequest()
    {
        var c = AssignedCase();
        var request = c.RequestSuspension(CaseDispositions.LeadsExhausted, "No leads.", DetectiveA, Now, openTaskCount: 0);

        c.Unassign("Detective on leave.", Sergeant, Now);

        Assert.Equal(CaseClosureRequests.Withdrawn, request.Outcome);
    }

    [Fact]
    public void Reopen_SuspendedCase_WithdrawsAWaitingClosureRequest()
    {
        var c = AssignedCase();
        c.Suspend(CaseDispositions.LeadsExhausted, "No leads.", Sergeant, Now, openTaskCount: 0);
        var request = c.RequestClosure(CaseDispositions.ProsecutionDeclined, "DA declined.", false, DetectiveA, Now.AddDays(1), openTaskCount: 0);

        c.Reopen("Pawn hit.", previousInvestigatorCanHoldCases: true, Sergeant, Now.AddDays(2));

        Assert.Equal(CaseClosureRequests.Withdrawn, request.Outcome);
        Assert.Equal(CaseStatus.Active, c.Status);
    }

    // ---- Setting ----

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("Supervisor", false)]
    [InlineData(" SelfApproval ", true)]
    [InlineData("selfapproval", false)]
    public void ApprovalMode_FromConfig(string? value, bool allowsSelf)
        => Assert.Equal(allowsSelf, CaseClosureApprovalModes.AllowsSelfApproval(value));
}
