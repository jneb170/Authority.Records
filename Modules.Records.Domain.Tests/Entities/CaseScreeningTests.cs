using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Entities;

public sealed partial class CaseTests
{
    // ---- Solvability ----

    [Fact]
    public void AssessSolvability_NormalizesCodes_AndRaisesEventWithCodesOnly()
    {
        var c = OpenCase();

        var assessment = c.AssessSolvability(
            [" PhysicalEvidence ", SolvabilityFactors.WitnessExists, SolvabilityFactors.WitnessExists, ""],
            DetectiveA, Now);

        // Form order, no duplicates, blanks dropped.
        Assert.Equal([SolvabilityFactors.WitnessExists, SolvabilityFactors.PhysicalEvidence], assessment.FactorCodes);
        Assert.Equal("WitnessExists,PhysicalEvidence", assessment.Factors);
        Assert.Equal(c.Id, assessment.CaseId);
        Assert.Equal(c.IncidentId, assessment.IncidentId);
        Assert.Equal(AgencyId, assessment.AgencyId);
        Assert.Equal(DetectiveA, assessment.AssessedByUserId);
        Assert.Equal(Now, assessment.AssessedOnUtc);

        // The case row is not touched.
        Assert.Empty(c.DomainEvents);
        var evt = Assert.IsType<CaseSolvabilityAssessedDomainEvent>(Assert.Single(assessment.DomainEvents));
        Assert.Equal(assessment.Id, evt.AssessmentId);
        Assert.Equal(2, evt.FactorCount);
        Assert.Equal("WitnessExists,PhysicalEvidence", evt.Factors);
    }

    [Fact]
    public void AssessSolvability_NoFactors_IsAValidAnswer()
    {
        var assessment = OpenCase().AssessSolvability([], Sergeant, Now);

        Assert.Empty(assessment.FactorCodes);
        Assert.Equal(string.Empty, assessment.Factors);
    }

    [Fact]
    public void AssessSolvability_UnknownFactor_Throws()
    {
        var ex = Assert.Throws<DomainException>(() => OpenCase().AssessSolvability(["Hunch"], Sergeant, Now));
        Assert.Equal("case.solvability.unknown", ex.Code);
    }

    [Fact]
    public void AssessSolvability_ClosedCase_Throws()
    {
        var c = AssignedCase();
        c.Close(CaseDispositions.NonCriminal, "Civil dispute.", false, Sergeant, Now, openTaskCount: 0);

        var ex = Assert.Throws<DomainException>(() => c.AssessSolvability([SolvabilityFactors.SuspectNamed], Sergeant, Now));
        Assert.Equal("case.solvability.closed", ex.Code);
    }

    [Fact]
    public void AssessSolvability_SuspendedCase_IsAllowed()
    {
        var c = AssignedCase();
        c.Suspend(CaseDispositions.LeadsExhausted, "Canvass and pawn checks done.", Sergeant, Now, openTaskCount: 0);

        Assert.Single(c.AssessSolvability([SolvabilityFactors.TraceableProperty], Sergeant, Now).FactorCodes);
    }

    // ---- Screening ----

    [Fact]
    public void NewCase_AwaitsScreening_AssignedCaseDoesNot()
    {
        Assert.True(OpenCase().AwaitingScreening);
        Assert.False(AssignedCase().AwaitingScreening);
    }

    [Fact]
    public void ReturnedToQueue_DoesNotAwaitScreeningAgain()
    {
        var c = AssignedCase();
        c.Unassign("Detective transferred.", Sergeant, Now);

        Assert.Equal(CaseStatus.Unassigned, c.Status);
        Assert.False(c.AwaitingScreening);
    }

    [Fact]
    public void ScreenIn_RecordsDecision_RoutesToUnit_StaysUnassigned()
    {
        var c = OpenCase();
        var unit = Guid.NewGuid();

        c.ScreenIn(unit, Sergeant, Now);

        Assert.Equal(CaseScreening.Accepted, c.ScreeningDecision);
        Assert.Null(c.ScreeningDeclineReason);
        Assert.Equal(Now, c.ScreenedAtUtc);
        Assert.Equal(Sergeant, c.ScreenedByUserId);
        Assert.Equal(unit, c.AssignedUnitId);
        Assert.Equal(CaseStatus.Unassigned, c.Status);
        Assert.False(c.AwaitingScreening);

        var evt = Assert.IsType<CaseScreenedDomainEvent>(Assert.Single(c.DomainEvents));
        Assert.Equal(CaseScreening.Accepted, evt.Decision);
        Assert.Equal(unit, evt.UnitId);
        Assert.Null(evt.DeclineReason);
    }

    [Fact]
    public void ScreenIn_ThenAssign_GoesActive()
    {
        var c = OpenCase();
        c.ScreenIn(unitId: null, Sergeant, Now);

        c.Assign(DetectiveA, unitId: null, reason: null, Sergeant, Now);

        Assert.Equal(CaseStatus.Active, c.Status);
        Assert.Equal(CaseScreening.Accepted, c.ScreeningDecision);
    }

    [Fact]
    public void ScreenIn_Twice_Throws()
    {
        var c = OpenCase();
        c.ScreenIn(unitId: null, Sergeant, Now);

        var ex = Assert.Throws<DomainException>(() => c.ScreenIn(unitId: null, Sergeant, Now));
        Assert.Equal("case.screen.not-awaiting", ex.Code);
        Assert.Contains("already been screened", ex.Message);
    }

    [Fact]
    public void ScreenIn_AssignedCase_Throws()
    {
        var ex = Assert.Throws<DomainException>(() => AssignedCase().ScreenIn(unitId: null, Sergeant, Now));
        Assert.Equal("case.screen.not-awaiting", ex.Code);
    }

    [Fact]
    public void ScreenOut_ClosesAtIntake_WithReasonAndHistory()
    {
        var c = OpenCase();

        c.ScreenOut(CaseScreening.NoSolvabilityFactors, "  No witness, no suspect, no traceable property.  ", Sergeant, Now, openTaskCount: 0);

        Assert.Equal(CaseStatus.Closed, c.Status);
        Assert.Equal(CaseDispositions.ClosedAtIntake, c.Disposition);
        Assert.Equal("No witness, no suspect, no traceable property.", c.DispositionReason);
        Assert.Equal(Now, c.ClosedAtUtc);
        Assert.Equal(CaseScreening.Declined, c.ScreeningDecision);
        Assert.Equal(CaseScreening.NoSolvabilityFactors, c.ScreeningDeclineReason);
        Assert.Null(c.PrimaryInvestigatorUserId);

        var last = c.StatusChanges[^1];
        Assert.Equal(CaseStatus.Unassigned, last.FromStatus);
        Assert.Equal(CaseStatus.Closed, last.ToStatus);
        Assert.Equal(CaseDispositions.ClosedAtIntake, last.Disposition);

        Assert.Collection(c.DomainEvents,
            e => Assert.Equal(CaseScreening.NoSolvabilityFactors, Assert.IsType<CaseScreenedDomainEvent>(e).DeclineReason),
            e => Assert.Equal(CaseStatus.Closed, Assert.IsType<CaseStatusChangedDomainEvent>(e).NewStatus));
    }

    [Theory]
    [InlineData("", "Explained.", "case.screen.reason-code")]
    [InlineData("LeadsExhausted", "Explained.", "case.screen.reason-code")]
    [InlineData(CaseScreening.VictimDeclines, "  ", "case.reason.required")]
    public void ScreenOut_Invalid_Throws(string reason, string explanation, string code)
    {
        var c = OpenCase();

        var ex = Assert.Throws<DomainException>(() => c.ScreenOut(reason, explanation, Sergeant, Now, openTaskCount: 0));

        Assert.Equal(code, ex.Code);
        Assert.Equal(CaseStatus.Unassigned, c.Status);
        Assert.Null(c.ScreeningDecision);
    }

    [Fact]
    public void ScreenOut_WithOpenTask_Throws()
    {
        var ex = Assert.Throws<DomainException>(() =>
            OpenCase().ScreenOut(CaseScreening.HandledByPatrol, "Patrol recovered the bike.", Sergeant, Now, openTaskCount: 1));
        Assert.Equal("case.open-tasks", ex.Code);
    }

    [Fact]
    public void ScreenOut_ThenReopen_AwaitsScreeningAgain()
    {
        var c = OpenCase();
        c.ScreenOut(CaseScreening.NoSolvabilityFactors, "Nothing to work.", Sergeant, Now, openTaskCount: 0);

        c.Reopen("Pawn hit on the stolen drill.", previousInvestigatorCanHoldCases: false, Sergeant, Now.AddDays(20));

        Assert.Equal(CaseStatus.Unassigned, c.Status);
        Assert.Null(c.ScreeningDecision);
        Assert.Null(c.ScreeningDeclineReason);
        Assert.Null(c.Disposition);
        Assert.True(c.AwaitingScreening);
        // The earlier decision stays in the history.
        Assert.Contains(c.StatusChanges, h => h.Disposition == CaseDispositions.ClosedAtIntake);
    }

    // ---- Weights ----

    [Fact]
    public void Weights_Unset_CountEachFactorOnce()
    {
        Assert.True(SolvabilityWeights.TryParse("  ", out var weights, out var error));
        Assert.Null(error);
        Assert.False(weights.IsWeighted);
        Assert.Equal(2, weights.Score([SolvabilityFactors.SuspectNamed, SolvabilityFactors.WitnessExists]));
        Assert.Equal(SolvabilityFactors.All.Count, weights.MaxScore);
    }

    [Fact]
    public void Weights_Parsed_ScoreBySum_UnlistedFactorsCountZero()
    {
        Assert.True(SolvabilityWeights.TryParse("SuspectNamed=5; WitnessExists = 3,PhysicalEvidence=2", out var weights, out _));

        Assert.True(weights.IsWeighted);
        Assert.Equal(8, weights.Score([SolvabilityFactors.SuspectNamed, SolvabilityFactors.WitnessExists]));
        Assert.Equal(0, weights.Score([SolvabilityFactors.ModusOperandi]));
        Assert.Equal(10, weights.MaxScore);
    }

    [Theory]
    [InlineData("Hunch=4")]
    [InlineData("SuspectNamed")]
    [InlineData("SuspectNamed=-1")]
    [InlineData("SuspectNamed=101")]
    [InlineData("SuspectNamed=two")]
    [InlineData("SuspectNamed=1,SuspectNamed=2")]
    public void Weights_Invalid_AreRejected_AndFallBackToUnweighted(string value)
    {
        Assert.False(SolvabilityWeights.TryParse(value, out _, out var error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.False(SolvabilityWeights.FromConfigValue(value).IsWeighted);
    }
}
