using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>
/// The combined race-or-ethnicity category of a Texas citation (Transportation Code sec. 543.202(a)), worked out from the
/// record's NCIC race and ethnicity codes (Documents/specs/citation-race-or-ethnicity.md, decision 2).
/// </summary>
public sealed class CitationRaceOrEthnicityTests
{
    [Theory]
    // Hispanic or Latino ethnicity gives Hispanic or Latino, whatever the race.
    [InlineData("W", "H", RaceOrEthnicityCategory.HispanicOrLatino)]
    [InlineData("B", "H", RaceOrEthnicityCategory.HispanicOrLatino)]
    [InlineData("A", "H", RaceOrEthnicityCategory.HispanicOrLatino)]
    [InlineData("I", "H", RaceOrEthnicityCategory.HispanicOrLatino)]
    [InlineData("P", "H", RaceOrEthnicityCategory.HispanicOrLatino)]
    [InlineData("U", "H", RaceOrEthnicityCategory.HispanicOrLatino)]
    [InlineData(null, "H", RaceOrEthnicityCategory.HispanicOrLatino)]
    [InlineData("X", "H", RaceOrEthnicityCategory.HispanicOrLatino)]
    // Otherwise the race decides, whether the ethnicity is not Hispanic, unknown or unanswered.
    [InlineData("A", "N", RaceOrEthnicityCategory.AsianOrPacificIslander)]
    [InlineData("P", "U", RaceOrEthnicityCategory.AsianOrPacificIslander)]
    [InlineData("I", null, RaceOrEthnicityCategory.AlaskaNativeOrAmericanIndian)]
    [InlineData("B", "N", RaceOrEthnicityCategory.Black)]
    [InlineData("W", "N", RaceOrEthnicityCategory.White)]
    [InlineData("W", "U", RaceOrEthnicityCategory.White)]
    [InlineData("W", null, RaceOrEthnicityCategory.White)]
    // An agency's own ethnicity item is not Hispanic or Latino: the race still decides.
    [InlineData("B", "X", RaceOrEthnicityCategory.Black)]
    public void Category_FromTheTwoCodes(string? race, string? ethnicity, RaceOrEthnicityCategory expected)
        => Assert.Equal(expected, CitationRaceOrEthnicity.Category(race, ethnicity));

    [Theory]
    [InlineData("U", "N")]
    [InlineData("U", "U")]
    [InlineData("U", null)]
    [InlineData(null, "N")]
    [InlineData(null, null)]
    // An item an agency added to its race list gives no category: the form prints it as the agency labelled it.
    [InlineData("O", "N")]
    [InlineData("X", null)]
    // The codes are NCIC's, upper case, as the picklist holds them.
    [InlineData("w", "h")]
    public void Category_None_ForUnknownUnansweredOrAnAgencysOwnRace(string? race, string? ethnicity)
        => Assert.Null(CitationRaceOrEthnicity.Category(race, ethnicity));

    [Theory]
    [InlineData("W", null, true)]
    [InlineData("P", "N", true)]
    [InlineData(null, "H", true)]
    [InlineData("U", "H", true)]
    [InlineData("O", "H", true)]
    [InlineData("O", null, false)]
    [InlineData("O", "N", false)]
    [InlineData("U", "N", false)]
    [InlineData(null, "N", false)]
    [InlineData(null, "U", false)]
    [InlineData("U", null, false)]
    [InlineData(null, null, false)]
    public void GivesCategory_ARaceOfTheFive_OrHispanicOrLatino(string? race, string? ethnicity, bool expected)
        => Assert.Equal(expected, CitationRaceOrEthnicity.GivesCategory(race, ethnicity));

    [Theory]
    [InlineData("O", null, true)]
    [InlineData("W", null, true)]
    [InlineData(null, "N", true)]
    [InlineData("U", "H", true)]
    [InlineData("U", "U", false)]
    [InlineData("U", null, false)]
    [InlineData(null, "U", false)]
    [InlineData(null, null, false)]
    public void IsStated_AnyRaceButUnknown_OrAKnownEthnicity(string? race, string? ethnicity, bool expected)
        => Assert.Equal(expected, CitationRaceOrEthnicity.IsStated(race, ethnicity));

    [Fact]
    public void CategoryRaces_AreTheRacesThatGiveACategoryOnTheirOwn() =>
        Assert.Equal(
            CitationRaceOrEthnicity.NcicRaces.Where(r => CitationRaceOrEthnicity.Category(r, null) is not null).OrderBy(r => r),
            CitationRaceOrEthnicity.CategoryRaces.OrderBy(r => r));

    [Fact]
    public void IsNcicRace_TheSixCodes_NotAnAgencysOwn()
    {
        Assert.All(PicklistDefaults.For(PicklistTypes.Race), item => Assert.True(CitationRaceOrEthnicity.IsNcicRace(item.Value)));
        Assert.False(CitationRaceOrEthnicity.IsNcicRace("H"));
        Assert.False(CitationRaceOrEthnicity.IsNcicRace(null));
    }

    [Fact]
    public void TheCodesTheRuleReads_AreThePicklistDefaults()
    {
        Assert.Contains(PicklistDefaults.For(PicklistTypes.Ethnicity), item => item.Value == CitationRaceOrEthnicity.HispanicOrLatinoEthnicity
            && item.Label == "Hispanic or Latino");
        Assert.Contains(PicklistDefaults.For(PicklistTypes.Race), item => item.Value == CitationRaceOrEthnicity.UnknownRace && item.Label == "Unknown");
    }

    [Fact]
    public void Labels_AreTheStatutesFiveCategories()
    {
        Assert.Equal(
            ["Alaska native or American Indian", "Asian or Pacific Islander", "Black", "White", "Hispanic or Latino"],
            Enum.GetValues<RaceOrEthnicityCategory>().Select(CitationRaceOrEthnicity.Label));
    }

    [Fact]
    public void PrintedForms_AreShortAndDistinct()
    {
        var printed = Enum.GetValues<RaceOrEthnicityCategory>().Select(CitationRaceOrEthnicity.PrintedForm).ToList();

        Assert.Equal(["Am Ind/AK", "Asian/PI", "Black", "White", "Hispanic"], printed);
        Assert.Equal(printed.Count, printed.Distinct().Count());
    }

    [Fact]
    public void OnlyTexas_HasTheCombinedList()
    {
        Assert.True(StateProfile.Texas.HasCitationRaceOrEthnicityList);
        Assert.Equal("Transportation Code sec. 543.202(a)", StateProfile.Texas.CitationRaceOrEthnicityAuthority);

        var other = StateProfile.FromConfigValue("CA");
        Assert.False(other.HasCitationRaceOrEthnicityList);
        Assert.Null(other.CitationRaceOrEthnicityAuthority);
        Assert.False(StateProfile.Unknown.HasCitationRaceOrEthnicityList);
    }
}
