using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Implementations;
using Modules.Records.Domain.DomainEvents;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Tests.Common;

public sealed class CitationIssueRequirementsTests
{
    private static readonly DateTime IssuedAt = new(2026, 11, 2, 14, 30, 0);

    private static readonly CitationIssueFacts Nothing = new(
        HasDefendantName: false,
        HasDefendantAddress: false,
        HasOffense: false,
        HasOffenseLocation: false,
        HasOfficerName: false,
        HasCourtAddress: false,
        CourtAppearanceDateTime: null);

    private static IReadOnlyList<string> Codes(IReadOnlyList<CitationIssueProblem> problems)
        => problems.Select(p => p.Code).ToList();

    [Fact]
    public void Evaluate_CompleteCitation_HasNoProblems()
    {
        var problems = CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, CitationIssueTestData.CompleteFacts(IssuedAt), CitationIssuePolicy.Default);

        Assert.Empty(problems);
    }

    [Fact]
    public void Evaluate_ADateWithoutItsTime_DoesNotMeetTheOffenseDateAndTime()
    {
        // The date and time of the offense is a legal element: a citation entered with its date only cannot be issued.
        var problem = Assert.Single(CitationIssueRequirements.Evaluate(
            Guid.NewGuid(), IssuedAt, CitationIssueTestData.CompleteFacts(IssuedAt), CitationIssuePolicy.LegalMinimum, issueTimeUnknown: true));

        Assert.Equal(CitationIssueRequirements.OffenseDateTime, problem.Code);
    }

    [Fact]
    public void Evaluate_EmptyCitation_ListsEveryLegalElementAndTheRecommendedOnes()
    {
        var problems = CitationIssueRequirements.Evaluate(null, IssuedAt, Nothing, CitationIssuePolicy.Default);

        var codes = Codes(problems);
        foreach (var (code, _) in CitationIssueRequirements.Legal.Where(l => l.Code != CitationIssueRequirements.OffenseDateTime))
            Assert.Contains(code, codes);
        Assert.Contains(CitationIssueRequirements.ViolationStatute, codes);
        Assert.Contains(CitationIssueRequirements.OfficerIdentifier, codes);
        Assert.DoesNotContain(CitationIssueRequirements.VehiclePlate, codes);
        Assert.DoesNotContain(CitationIssueRequirements.DefendantSignature, codes);
    }

    [Fact]
    public void Evaluate_NoOptionalElementsRequired_StillRequiresTheLegalMinimum()
    {
        var policy = new CitationIssuePolicy(new HashSet<string>(), 0);

        var codes = Codes(CitationIssueRequirements.Evaluate(null, IssuedAt, Nothing, policy));

        Assert.Equal(CitationIssueRequirements.Legal.Count - 1, codes.Count); // the issue date is set
        Assert.DoesNotContain(CitationIssueRequirements.ViolationStatute, codes);
    }

    [Fact]
    public void Evaluate_AgencyRequiresMore_AddsThoseElements()
    {
        var facts = CitationIssueTestData.CompleteFacts(IssuedAt) with { HasVehiclePlate = false, HasDefendantSignature = false };
        var policy = new CitationIssuePolicy(new HashSet<string> { CitationIssueRequirements.VehiclePlate, CitationIssueRequirements.DefendantSignature }, 10);

        var codes = Codes(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, policy));

        Assert.Equal([CitationIssueRequirements.VehiclePlate, CitationIssueRequirements.DefendantSignature], codes);
    }

    [Fact]
    public void Evaluate_BusinessDefendant_IsNotAskedForDateOfBirthOrLicence()
    {
        var facts = CitationIssueTestData.CompleteFacts(IssuedAt) with { HasDefendantDateOfBirth = false, HasDriversLicense = false, DefendantIsBusiness = true };
        var policy = new CitationIssuePolicy(new HashSet<string> { CitationIssueRequirements.DefendantDateOfBirth, CitationIssueRequirements.DriversLicense }, 10);

        Assert.Empty(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, policy));
    }

    [Fact]
    public void Evaluate_RaceOrEthnicity_IsAskedForOnlyWhenTheAgencyChoseIt()
    {
        // Not recommended: a citation issues without it until the agency adds it (citation-race-or-ethnicity.md, decision 4).
        var facts = CitationIssueTestData.CompleteFacts(IssuedAt) with { HasDefendantRaceOrEthnicity = false, HasDefendantRaceOrEthnicityStated = false };
        Assert.DoesNotContain(CitationIssueRequirements.DefendantRaceOrEthnicity, CitationIssueRequirements.RecommendedOptional);
        Assert.Empty(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, CitationIssuePolicy.Default));

        var policy = new CitationIssuePolicy(new HashSet<string> { CitationIssueRequirements.DefendantRaceOrEthnicity }, 10);
        var problem = Assert.Single(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, policy));
        Assert.Equal((CitationIssueRequirements.DefendantRaceOrEthnicity, "Defendant's race or ethnicity"), (problem.Code, problem.Message));

        Assert.Empty(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts with { HasDefendantRaceOrEthnicityStated = true }, policy));
        // A business has no race or ethnicity.
        Assert.Empty(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts with { DefendantIsBusiness = true }, policy));
        // Re-checking an issued citation holds it to the legal minimum only.
        Assert.Empty(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, CitationIssuePolicy.LegalMinimum));
    }

    [Fact]
    public void Evaluate_RaceOrEthnicity_NeedsACategory_OnlyWhereTheStateHasACombinedList()
    {
        // An agency's own race item, or not Hispanic or Latino with no race: stated, but none of Texas's five categories.
        var stated = CitationIssueTestData.CompleteFacts(IssuedAt) with { HasDefendantRaceOrEthnicity = false, HasDefendantRaceOrEthnicityStated = true };
        var required = new HashSet<string> { CitationIssueRequirements.DefendantRaceOrEthnicity };

        var texas = new CitationIssuePolicy(required, 10, RaceOrEthnicityFromStateList: true);
        Assert.Equal(CitationIssueRequirements.DefendantRaceOrEthnicity, Assert.Single(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, stated, texas)).Code);
        Assert.Empty(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, stated with { HasDefendantRaceOrEthnicity = true }, texas));

        var elsewhere = new CitationIssuePolicy(required, 10, RaceOrEthnicityFromStateList: false);
        Assert.Empty(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, stated, elsewhere));
    }

    [Fact]
    public void RaceOrEthnicity_IsAChoiceTheSettingAccepts_InFormOrder()
    {
        Assert.True(CitationIssueRequirements.TryParseOptional("DefendantRaceOrEthnicity", out var codes, out var error));
        Assert.Null(error);
        Assert.Equal([CitationIssueRequirements.DefendantRaceOrEthnicity], codes);

        var facts = Nothing with { HasDefendantName = true, HasDefendantAddress = true };
        var all = new CitationIssuePolicy(CitationIssueRequirements.Optional.Select(o => o.Code).ToHashSet(), 0);
        var missing = Codes(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, all)).ToList();
        // The form prints it between the date of birth and the licence.
        Assert.Equal(missing.IndexOf(CitationIssueRequirements.DefendantDateOfBirth) + 1, missing.IndexOf(CitationIssueRequirements.DefendantRaceOrEthnicity));
        Assert.Equal(missing.IndexOf(CitationIssueRequirements.DefendantRaceOrEthnicity) + 1, missing.IndexOf(CitationIssueRequirements.DriversLicense));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Evaluate_AppearanceNotAfterIssue_IsAProblem_EvenWithNoMinimum(int hoursAfterIssue)
    {
        var facts = CitationIssueTestData.CompleteFacts(IssuedAt) with { CourtAppearanceDateTime = IssuedAt.AddHours(hoursAfterIssue) };
        var policy = CitationIssuePolicy.Default with { MinimumDaysToAppearance = 0 };

        var problem = Assert.Single(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, policy));
        Assert.Equal(CitationIssueRequirements.AppearanceTooSoon, problem.Code);
    }

    [Fact]
    public void Evaluate_AppearanceSoonerThanTheMinimumDays_IsAProblem()
    {
        var facts = CitationIssueTestData.CompleteFacts(IssuedAt) with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(9).AddHours(9) };

        var problem = Assert.Single(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, CitationIssuePolicy.Default));

        Assert.Equal(CitationIssueRequirements.AppearanceTooSoon, problem.Code);
        Assert.Contains("10 days", problem.Message);
    }

    [Fact]
    public void Evaluate_AppearanceExactlyTheMinimumDaysLater_IsAccepted()
    {
        var facts = CitationIssueTestData.CompleteFacts(IssuedAt) with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(10).AddHours(9) };

        Assert.Empty(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, CitationIssuePolicy.Default));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void TryParseOptional_Blank_GivesTheRecommendedDefault(string? value)
    {
        Assert.True(CitationIssueRequirements.TryParseOptional(value, out var codes, out _));
        Assert.Equal(CitationIssueRequirements.RecommendedOptional.OrderBy(c => c), codes.OrderBy(c => c));
    }

    [Fact]
    public void TryParseOptional_None_RequiresNothingExtra()
    {
        Assert.True(CitationIssueRequirements.TryParseOptional("None", out var codes, out _));
        Assert.Empty(codes);
    }

    [Fact]
    public void TryParseOptional_AcceptsCodesInAnyCase_AndIgnoresLegalCodes()
    {
        Assert.True(CitationIssueRequirements.TryParseOptional("vehicleplate; DriversLicense, Court", out var codes, out _));
        Assert.Equal(new[] { CitationIssueRequirements.DriversLicense, CitationIssueRequirements.VehiclePlate }, codes.OrderBy(c => c));
    }

    [Fact]
    public void TryParseOptional_UnknownCode_Fails()
    {
        Assert.False(CitationIssueRequirements.TryParseOptional("ViolationStatute,ShoeSize", out _, out var error));
        Assert.Contains("ShoeSize", error);
    }

    // ---- The aggregate ----

    private static Citation NewCitation() => new(Guid.NewGuid(), Guid.NewGuid(), "Open container", IssuedAt, "CT-2026-000006");

    [Fact]
    public void Issue_IncompleteCitation_IsRefused_WithEverythingMissing()
    {
        var citation = NewCitation();
        var context = new UserModificationContext(Guid.NewGuid());
        citation.AcquireLock(context, TimeSpan.FromMinutes(15));

        var ex = Assert.Throws<CitationNotReadyToIssueException>(() =>
            citation.Issue(context, CitationIssueTestData.CompleteFacts(IssuedAt) with { HasOfficerName = false, HasViolationStatute = false }, CitationIssuePolicy.Default));

        Assert.False(citation.IsIssued);
        Assert.Equal(
            [CitationIssueRequirements.ViolationStatute, CitationIssueRequirements.Officer, CitationIssueRequirements.Court],
            ex.Problems.Select(p => p.Code));
        Assert.Contains("CT-2026-000006", ex.Message);
        Assert.Contains("Officer's name", ex.Message);
        Assert.Empty(citation.DomainEvents.OfType<CitationIssuedDomainEvent>());
    }

    [Fact]
    public void Issue_CompleteCitation_IsIssued()
    {
        var citation = NewCitation();
        var context = new UserModificationContext(Guid.NewGuid());
        citation.AcquireLock(context, TimeSpan.FromMinutes(15));
        citation.UpdateDetails(citation.Description, IssuedAt, Guid.NewGuid(), citation.CitationNum, null, context);

        citation.Issue(context, CitationIssueTestData.CompleteFacts(IssuedAt), CitationIssuePolicy.Default);

        Assert.True(citation.IsIssued);
        Assert.Single(citation.DomainEvents.OfType<CitationIssuedDomainEvent>());
    }

    [Fact]
    public void Issue_AndACorrectionOnceIssued_NeedTheCallersOwnLock()
    {
        // 1.25 slice C: issuing cannot be undone, and an issued citation is the charging document the defendant holds.
        // The page does both only in Modify; a draft no one holds may still be changed without the lock.
        var citation = NewCitation();
        var holder = new UserModificationContext(Guid.NewGuid());
        var other = new UserModificationContext(Guid.NewGuid());
        citation.UpdateDetails(citation.Description, IssuedAt, Guid.NewGuid(), citation.CitationNum, null, holder);

        Assert.Equal("record.lock.required", Assert.Throws<DomainException>(() =>
            citation.Issue(holder, CitationIssueTestData.CompleteFacts(IssuedAt), CitationIssuePolicy.Default)).Code);

        citation.AcquireLock(holder, TimeSpan.FromMinutes(15));
        Assert.Equal("record.lock.ownership", Assert.Throws<DomainException>(() =>
            citation.Issue(other, CitationIssueTestData.CompleteFacts(IssuedAt), CitationIssuePolicy.Default)).Code);
        citation.Issue(holder, CitationIssueTestData.CompleteFacts(IssuedAt), CitationIssuePolicy.Default);
        citation.ReleaseLock(holder);

        Assert.Equal("record.lock.required", Assert.Throws<DomainException>(() =>
            citation.UpdateDetails("Corrected", IssuedAt, citation.CourtId, citation.CitationNum, null, other)).Code);
        Assert.Equal("record.lock.required", Assert.Throws<DomainException>(() => citation.SetLocation(Guid.NewGuid(), other)).Code);
        citation.AcquireLock(other, TimeSpan.FromMinutes(15));
        citation.UpdateDetails("Corrected", IssuedAt, citation.CourtId, citation.CitationNum, null, other);
        Assert.Equal("Corrected", citation.Description);
    }

    [Fact]
    public void OnlyADraftThatWasNotIssued_IsDeleted_AndARestoreIsNotLimited()
    {
        // The owner's rule (2026-11-26): only a draft citation can be deleted, as only a draft incident can. A citation
        // stays a draft once issued, so an issued one is refused too.
        var draft = NewCitation();
        draft.SoftDelete(Guid.NewGuid());
        Assert.True(draft.IsDeleted);
        Assert.Single(draft.DomainEvents.OfType<CitationSoftDeletedDomainEvent>());

        var issued = NewCitation();
        var holder = new UserModificationContext(Guid.NewGuid());
        issued.UpdateDetails(issued.Description, IssuedAt, Guid.NewGuid(), issued.CitationNum, null, holder);
        issued.AcquireLock(holder, TimeSpan.FromMinutes(15));
        issued.Issue(holder, CitationIssueTestData.CompleteFacts(IssuedAt), CitationIssuePolicy.Default);
        Assert.Equal("citation.delete.not-draft", Assert.Throws<DomainException>(() => issued.SoftDelete(holder.UserId)).Code);
        Assert.False(issued.IsDeleted);
        Assert.Empty(issued.DomainEvents.OfType<CitationSoftDeletedDomainEvent>());

        draft.Restore(Guid.NewGuid());
        Assert.False(draft.IsDeleted);
    }

    [Fact]
    public void Issue_Twice_IsRefused()
    {
        var citation = NewCitation();
        var context = new UserModificationContext(Guid.NewGuid());
        citation.IssueComplete(context);

        var ex = Assert.Throws<DomainException>(() => citation.IssueComplete(context));

        Assert.Equal("citation.issue.already_issued", ex.Code);
        Assert.Single(citation.DomainEvents.OfType<CitationIssuedDomainEvent>());
    }
    [Theory]
    [InlineData(9, true)]   // under the Texas floor
    [InlineData(1, true)]
    [InlineData(10, false)] // exactly the floor
    [InlineData(21, false)]
    public void IssuedWarnings_InTexas_FlagAnAppearanceUnderTheTenDayFloor(int daysOut, bool warns)
    {
        var warnings = CitationIssueRequirements.IssuedWarnings(IssuedAt, IssuedAt.Date.AddDays(daysOut).AddHours(9), StateProfile.Texas, defendantDemandedEarlierHearing: false);

        if (!warns)
        {
            Assert.Empty(warnings);
            return;
        }

        var warning = Assert.Single(warnings);
        Assert.Equal(CitationIssueRequirements.AppearanceUnderStateFloor, warning.Code);
        Assert.Contains($"{daysOut} day", warning.Message);
        Assert.Contains("543.006(a)", warning.Message);
        Assert.Contains("earlier hearing", warning.Message);
    }

    [Fact]
    public void IssuedWarnings_AreClearedOnceTheDefendantsDemandForAnEarlierHearingIsRecorded()
    {
        var appearance = IssuedAt.Date.AddDays(3).AddHours(9);

        Assert.NotEmpty(CitationIssueRequirements.IssuedWarnings(IssuedAt, appearance, StateProfile.Texas, defendantDemandedEarlierHearing: false));
        Assert.Empty(CitationIssueRequirements.IssuedWarnings(IssuedAt, appearance, StateProfile.Texas, defendantDemandedEarlierHearing: true));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(9)]
    public void Evaluate_WhenTheDefendantDemandedAnEarlierHearing_DoesNotHoldTheAppearanceToTheMinimumDays(int daysOut)
    {
        var facts = CitationIssueTestData.CompleteFacts(IssuedAt) with { CourtAppearanceDateTime = IssuedAt.Date.AddDays(daysOut).AddHours(9) };
        // A Texas agency's minimum above the floor.
        var policy = new CitationIssuePolicy(new HashSet<string>(), 14, EarlierHearingDemandWaivesMinimum: true);

        var refused = Assert.Single(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, policy));
        Assert.Equal(CitationIssueRequirements.AppearanceTooSoon, refused.Code);
        Assert.Contains("unless the defendant demanded an earlier hearing", refused.Message);
        Assert.Empty(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts with { DefendantDemandedEarlierHearing = true }, policy));
    }

    [Fact]
    public void Evaluate_WhereTheStateHasNoDemandException_TheAgencyMinimumStillHolds()
    {
        var facts = CitationIssueTestData.CompleteFacts(IssuedAt) with
        {
            CourtAppearanceDateTime = IssuedAt.Date.AddDays(3).AddHours(9),
            DefendantDemandedEarlierHearing = true,
        };
        var policy = new CitationIssuePolicy(new HashSet<string>(), 14, EarlierHearingDemandWaivesMinimum: false);

        var problem = Assert.Single(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, policy));
        Assert.Equal(CitationIssueRequirements.AppearanceTooSoon, problem.Code);
        Assert.DoesNotContain("earlier hearing", problem.Message);
    }

    [Fact]
    public void OnlyTexas_LetsTheDefendantsDemandLiftTheMinimum()
    {
        Assert.True(StateProfile.Texas.CitationMinimumWaivedOnEarlierHearingDemand);
        Assert.False(StateProfile.FromConfigValue("OK").CitationMinimumWaivedOnEarlierHearingDemand);
    }

    [Fact]
    public void Evaluate_WhenTheDefendantDemandedAnEarlierHearing_StillNeedsTheAppearanceAfterTheIssueTime()
    {
        var facts = CitationIssueTestData.CompleteFacts(IssuedAt) with
        {
            CourtAppearanceDateTime = IssuedAt.AddHours(-1),
            DefendantDemandedEarlierHearing = true,
        };

        var problem = Assert.Single(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt, facts, CitationIssuePolicy.Default));

        Assert.Equal(CitationIssueRequirements.AppearanceTooSoon, problem.Code);
        Assert.Contains("after the citation is issued", problem.Message);
    }

    [Fact]
    public void IssuedWarnings_OutsideTexas_HaveNoFloor()
    {
        var warnings = CitationIssueRequirements.IssuedWarnings(IssuedAt, IssuedAt.Date.AddDays(2).AddHours(9), StateProfile.FromConfigValue("OK"), defendantDemandedEarlierHearing: false);

        Assert.Empty(warnings);
    }

    [Fact]
    public void IssuedWarnings_LeaveAnAppearanceBeforeIssueAndAMissingOneToTheProblems()
    {
        Assert.Empty(CitationIssueRequirements.IssuedWarnings(IssuedAt, IssuedAt.AddHours(-1), StateProfile.Texas, defendantDemandedEarlierHearing: false));
        Assert.Empty(CitationIssueRequirements.IssuedWarnings(IssuedAt, null, StateProfile.Texas, defendantDemandedEarlierHearing: false));
        Assert.Empty(CitationIssueRequirements.IssuedWarnings(default, IssuedAt.AddDays(3), StateProfile.Texas, defendantDemandedEarlierHearing: false));
    }

    [Fact]
    public void IssuedWarnings_UseTheSameDayCountAsTheIssueCheck()
    {
        // Issue refuses exactly the appearances the warning flags: same calendar-day rule, same floor.
        for (var days = 0; days <= 12; days++)
        {
            var appearance = IssuedAt.Date.AddDays(days).AddHours(16);
            var refused = Codes(CitationIssueRequirements.Evaluate(Guid.NewGuid(), IssuedAt,
                    CitationIssueTestData.CompleteFacts(IssuedAt) with { CourtAppearanceDateTime = appearance },
                    new CitationIssuePolicy(new HashSet<string>(), StateProfile.Texas.MinimumCitationDaysToAppearance)))
                .Contains(CitationIssueRequirements.AppearanceTooSoon);
            var warned = CitationIssueRequirements.IssuedWarnings(IssuedAt, appearance, StateProfile.Texas, defendantDemandedEarlierHearing: false).Count > 0;

            Assert.Equal(refused, warned);
        }
    }
}
