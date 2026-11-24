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
        citation.UpdateDetails(citation.Description, IssuedAt, Guid.NewGuid(), citation.CitationNum, null, context);

        citation.Issue(context, CitationIssueTestData.CompleteFacts(IssuedAt), CitationIssuePolicy.Default);

        Assert.True(citation.IsIssued);
        Assert.Single(citation.DomainEvents.OfType<CitationIssuedDomainEvent>());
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
}
