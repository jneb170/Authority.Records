using Modules.Records.Domain.Common;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Domain.Tests.Matching;

/// <summary>Organization matching (roadmap 1.13 PR 3b, D9, A5, A9): the name form, premises and identifiers.</summary>
public sealed class OrganizationMatcherTests
{
    private static readonly Guid StoreA = Guid.Parse("3f0c2a7e-0000-4000-8000-00000000000a");
    private static readonly Guid StoreB = Guid.Parse("3f0c2a7e-0000-4000-8000-00000000000b");

    private static NameMatchProfile Org(
        string name,
        Guid? primary = null,
        Guid[]? premisesRows = null,
        NameMatchOrganizationIdentifier[]? identifiers = null,
        NameMatchAlias[]? aliases = null,
        string? phone = null) => new()
    {
        NameType = NameTypes.Business,
        LastOrBusinessName = name,
        LocationIds = primary is { } p ? [p] : [],
        PremisesLocationIds = premisesRows ?? [],
        OrganizationIdentifiers = identifiers ?? [],
        Aliases = aliases ?? [],
        Phones = [phone]
    };

    private static NameMatchOrganizationIdentifier Fein(string number) => new(OrganizationIdentifierTypes.Fein, number, null);

    private static NameMatchOrganizationIdentifier StateTaxpayer(string number, string? issuer) =>
        new(OrganizationIdentifierTypes.StateTaxpayerId, number, issuer);

    private static NameMatchOrganizationIdentifier SalesTax(string number, string? issuer) =>
        new(OrganizationIdentifierTypes.SalesTaxPermit, number, issuer);

    private static IReadOnlyList<string> Codes(NameMatchResult result) => result.Evidence.Select(e => e.Code).ToList();

    // ---- the organization form of a name (D10, A9) ----

    [Theory]
    [InlineData("WALGREEN CO.", "WALGREEN")]
    [InlineData("Walgreens", "WALGREEN")]
    [InlineData("Walgreens #4412", "WALGREEN")]
    [InlineData("The Home Depot, Inc.", "HOMEDEPOT")]
    [InlineData("Acme Co", "ACME")]
    [InlineData("Smith Plumbing LLC", "SMITHPLUMBING")]
    [InlineData("Macy's", "MACY")]
    [InlineData("7-Eleven", "ELEVEN")]
    [InlineData("Bar & Grill", "BARANDGRILL")]
    [InlineData("Bar and Grill", "BARANDGRILL")]
    [InlineData("S & S Tire", "SANDSTIRE")]
    public void OrganizationName_DropsLegalWordsAndTrailingS(string input, string expected) =>
        Assert.Equal(expected, MatchNormalizer.OrganizationName(input));

    [Fact]
    public void OrganizationName_KeepsLegalWordsWhenNothingElseIsLeft()
    {
        Assert.Equal("THECOMPANY", MatchNormalizer.OrganizationName("The Company"));
        Assert.Equal("INC", MatchNormalizer.OrganizationName("Inc."));
        Assert.Equal(string.Empty, MatchNormalizer.OrganizationName("  #12 "));
    }

    [Fact]
    public void OrganizationNameForms_GiveTheJoinedFormThenEachWord()
    {
        Assert.Equal(["HOMEDEPOT", "HOME", "DEPOT"], MatchNormalizer.OrganizationNameForms("The Home Depot, Inc."));
        Assert.Equal(["WALGREEN"], MatchNormalizer.OrganizationNameForms("Walgreen Co."));
        Assert.Empty(MatchNormalizer.OrganizationNameForms(" "));
    }

    [Fact]
    public void OrganizationName_IsCutAtTheWidthOfAKey_WhereItsAmpersandsMakeItLonger()
    {
        // The longest name (250 characters) of ampersands reads as AANDAAND... (over 600 letters): its form is cut to fit
        // the match key, alike wherever it is made, so the stored key and a probe's form still agree.
        var longest = string.Concat(Enumerable.Repeat("A&", 125));
        var form = MatchNormalizer.OrganizationName(longest);

        Assert.Equal(MatchNormalizer.MaxFormLength, form.Length);
        Assert.StartsWith("AANDAANDA", form, StringComparison.Ordinal);
        Assert.Equal(form, MatchNormalizer.OrganizationNameForms(longest)[0]);
        Assert.All(MatchNormalizer.OrganizationNameForms(longest), f => Assert.True(f.Length <= MatchNormalizer.MaxFormLength));
        var stored = Org("Ampersand Holdings", aliases: [new NameMatchAlias(form, null, IsKey: true)]);
        Assert.Contains("BUSINESS_NAME", Codes(NameMatcher.Compare(Org(longest), stored)));
    }

    // ---- names and premises ----

    [Fact]
    public void SameNameAtTheSamePremises_IsStrong_AndTheAddressIsNotCountedTwice()
    {
        var result = NameMatcher.Compare(Org("Walgreen Co.", primary: StoreA), Org("Walgreens #4412", primary: StoreA));

        Assert.Equal(MatchStrength.Strong, result.Strength);
        Assert.Equal(["ORG_NAME_PREMISES"], Codes(result));
    }

    [Fact]
    public void SameNameAtAnotherPlace_IsModerate_SoAChainsStoresAreNotStrongMatches()
    {
        var result = NameMatcher.Compare(Org("Walgreens", primary: StoreA), Org("Walgreens", primary: StoreB));

        Assert.Equal(MatchStrength.Moderate, result.Strength);
        Assert.Equal(["BUSINESS_NAME"], Codes(result));
    }

    [Fact]
    public void APremisesAddressRow_CountsAsThePremises()
    {
        var result = NameMatcher.Compare(Org("Walgreens", primary: StoreA), Org("Walgreens", premisesRows: [StoreA]));

        Assert.Equal(MatchStrength.Strong, result.Strength);
        Assert.Contains("ORG_NAME_PREMISES", Codes(result));
    }

    [Fact]
    public void ANameMatchedOnlyBeforeThisChange_StillMatches()
    {
        // "Bar & Grill" is BARANDGRILL now; the "&" was dropped before, so JOESBARGRILL still meets the old form.
        var result = NameMatcher.Compare(Org("Joe's Bar & Grill"), Org("JOES BAR GRILL"));

        Assert.Equal(["BUSINESS_NAME"], Codes(result));
    }

    [Fact]
    public void AStoredAliasKey_IsComparedAsItIs()
    {
        // ROSS is ROS in the organization form, and ROS would be RO: a stored key is never normalized again.
        var stored = Org("Patel Holdings", aliases: [new NameMatchAlias("ROS", null, IsKey: true)]);

        Assert.Contains("BUSINESS_NAME", Codes(NameMatcher.Compare(Org("Ross"), stored)));
        Assert.False(NameMatcher.Compare(Org("Ro"), stored).Evidence.Any(e => e.Code == "BUSINESS_NAME"));
    }

    [Fact]
    public void APersonIsNeverMatchedToAnOrganization_EvenAtItsPremises()
    {
        var person = new NameMatchProfile { NameType = NameTypes.Person, LastOrBusinessName = "Walgreens", LocationIds = [StoreA] };

        Assert.Same(NameMatchResult.None, NameMatcher.Compare(person, Org("Walgreens", primary: StoreA)));
        Assert.Same(NameMatchResult.None, NameMatcher.Compare(Org("Walgreens", primary: StoreA), person));
    }

    // ---- identifiers ----

    [Fact]
    public void SameEmployerNumberAtAnotherPlace_IsModerate_AtTheSamePremisesStrong()
    {
        var chain = NameMatcher.Compare(
            Org("Walgreens", primary: StoreA, identifiers: [Fein("36-1924025")]),
            Org("Walgreens", primary: StoreB, identifiers: [Fein("361924025")]));
        var samePlace = NameMatcher.Compare(
            Org("Walgreen Co.", primary: StoreA, identifiers: [Fein("36-1924025")]),
            Org("Duane Reade", premisesRows: [StoreA], identifiers: [Fein("361924025")]));

        Assert.Equal(MatchStrength.Moderate, chain.Strength);
        Assert.Contains("ORG_ID", Codes(chain));
        Assert.Equal(MatchStrength.Strong, samePlace.Strength);
        Assert.Equal(["ORG_ID_PREMISES"], Codes(samePlace));
    }

    [Fact]
    public void SameStateTaxpayerNumber_CountsWithinOneState_OrWithTheStateMissing()
    {
        Assert.Contains("ORG_ID", Codes(NameMatcher.Compare(
            Org("Acme", identifiers: [StateTaxpayer("12345678901", "TX")]),
            Org("Zenith", identifiers: [StateTaxpayer("12345678901", null)]))));
        Assert.Same(NameMatchResult.None, NameMatcher.Compare(
            Org("Acme", identifiers: [StateTaxpayer("12345678901", "TX")]),
            Org("Zenith", identifiers: [StateTaxpayer("12345678901", "OK")])));
    }

    [Fact]
    public void SamePerPlaceNumberFromTheSameIssuer_IsModerate_FromAnotherIssuerNothing()
    {
        var same = NameMatcher.Compare(
            Org("Acme", identifiers: [SalesTax("32012345678", "Texas Comptroller")]),
            Org("Zenith", identifiers: [SalesTax("32012345678", "TEXAS COMPTROLLER")]));
        var other = NameMatcher.Compare(
            Org("Acme", identifiers: [SalesTax("32012345678", "Texas Comptroller")]),
            Org("Zenith", identifiers: [SalesTax("32012345678", "Oklahoma Tax Commission")]));

        Assert.Equal(["ORG_PLACE_ID"], Codes(same));
        Assert.Equal(MatchStrength.Moderate, same.Strength);
        Assert.Same(NameMatchResult.None, other);
    }

    [Fact]
    public void DifferentEmployerNumbers_CountAgainst()
    {
        var result = NameMatcher.Compare(
            Org("Walgreens", primary: StoreA, identifiers: [Fein("361924025")]),
            Org("Walgreens", primary: StoreA, identifiers: [Fein("111111111")]));

        Assert.True(result.HasConflicts);
        Assert.Contains("ORG_ID_CONFLICT", Codes(result));
        Assert.Equal(30, result.Score); // 60 for the name at the premises, less 30
    }

    [Fact]
    public void ARecordHoldingTwoEmployerNumbers_IsNoConflict()
    {
        var result = NameMatcher.Compare(
            Org("Walgreens", identifiers: [Fein("361924025"), Fein("222222222")]),
            Org("Walgreens", identifiers: [Fein("111111111")]));

        Assert.False(result.HasConflicts);
    }

    [Fact]
    public void DifferentStateTaxpayerNumbers_CountAgainstOnlyFromTheSameState()
    {
        Assert.True(NameMatcher.Compare(
            Org("Acme", identifiers: [StateTaxpayer("111", "TX")]),
            Org("Acme", identifiers: [StateTaxpayer("222", "tx")])).HasConflicts);
        Assert.False(NameMatcher.Compare(
            Org("Acme", identifiers: [StateTaxpayer("111", "TX")]),
            Org("Acme", identifiers: [StateTaxpayer("222", null)])).HasConflicts);
        Assert.False(NameMatcher.Compare(
            Org("Acme", identifiers: [SalesTax("111", "TX")]),
            Org("Acme", identifiers: [SalesTax("222", "TX")])).HasConflicts);
    }

    [Fact]
    public void AnIdentifierOfNoOrganizationType_IsIgnored()
    {
        var passport = new NameMatchOrganizationIdentifier("Passport", "X1234567", null);

        Assert.Same(NameMatchResult.None, NameMatcher.Compare(Org("Acme", identifiers: [passport]), Org("Zenith", identifiers: [passport])));
    }

    [Fact]
    public void Identifiers_NeverReachToStringOrTheEvidence()
    {
        var result = NameMatcher.Compare(
            Org("Acme", identifiers: [Fein("987654321")]), Org("Acme", identifiers: [Fein("987654321")]));

        Assert.DoesNotContain("987654321", Fein("987654321").ToString());
        Assert.All(result.Evidence, e => Assert.DoesNotContain("987654321", e.Description));
    }
}
