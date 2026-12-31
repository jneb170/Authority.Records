using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Tests.Nibrs;

/// <summary>Whose name is kept off a paper for a person who is not a criminal justice agency, by the offense and by who the two were (roadmap 1.20 PR 7c-2).</summary>
public class ConfidentialVictimsTests
{
    [Theory]
    [InlineData("11A")] // rape
    [InlineData("11D")] // criminal sexual contact
    [InlineData("36B")] // statutory rape
    [InlineData("370")] // pornography
    [InlineData("40A")] // prostitution
    [InlineData("64A")] // trafficking, commercial sex acts
    [InlineData("64B")] // trafficking, involuntary servitude
    [InlineData("13C")] // intimidation, which stalking is reported under
    [InlineData("100")] // kidnapping
    [InlineData("90C")] // disorderly conduct, which indecent exposure is reported under
    [InlineData("90F")] // family offenses, nonviolent
    [InlineData("90Z")] // all other offenses
    [InlineData("")]    // a charge without a code
    [InlineData("ZZZ")] // a code nobody knows
    public void A_victim_of_one_of_them_or_of_what_can_be_one_is_never_named(string code)
    {
        Assert.True(ConfidentialVictims.AreConcealed([code], null));
        // Saying that it is no family violence says nothing of the other three, and one such offense is enough.
        Assert.True(ConfidentialVictims.AreConcealed([code], false));
        Assert.True(ConfidentialVictims.AreConcealed(["220", code], false));
    }

    [Fact]
    public void Of_the_codes_the_FBI_has_these_keep_the_victims_name_even_where_it_is_no_family_violence()
    {
        // A code that joins the list later is one of them until somebody says otherwise here.
        Assert.Equal(
            ["100", "11A", "11B", "11C", "11D", "13C", "210", "30C", "360", "36A", "36B", "370", "40A", "40B", "40C", "64A", "64B", "90C", "90F", "90Z"],
            NibrsOffenses.All.Select(o => o.Code).Where(code => ConfidentialVictims.AreConcealed([code], false)).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("13A")]
    [InlineData("13B")]
    [InlineData("120")]
    [InlineData("09A")]
    public void Violence_is_family_violence_until_somebody_says_it_is_not(string code)
    {
        Assert.True(ConfidentialVictims.AreConcealed([code], null));
        Assert.True(ConfidentialVictims.AreConcealed([code], true));
        Assert.False(ConfidentialVictims.AreConcealed([code], false));
    }

    [Theory]
    [InlineData("11A", false, true)]
    [InlineData("13C", null, true)]
    [InlineData("13B", null, true)]   // who they were to each other is not known
    [InlineData("13B", false, false)]
    [InlineData("220", null, false)]
    [InlineData("220", true, true)]
    [InlineData("90C", null, false)]  // can be an indecent exposure, and mostly is not
    [InlineData("90Z", null, false)]
    [InlineData("", null, false)]     // a traffic charge has no code
    [InlineData("ZZZ", null, false)]
    public void A_code_says_so_by_itself_only_where_it_leaves_nothing_open(string code, bool? familyViolence, bool says)
    {
        Assert.Equal(says, ConfidentialVictims.SaySo([code], familyViolence));
        Assert.Equal(familyViolence == true, ConfidentialVictims.SaySo([], familyViolence));
    }

    [Fact]
    public void A_victim_of_a_theft_is_named_unless_the_matter_is_family_violence_and_one_of_nothing_known_is_not()
    {
        Assert.False(ConfidentialVictims.AreConcealed(["220", "23h"], null));
        Assert.True(ConfidentialVictims.AreConcealed(["220"], true));
        Assert.True(ConfidentialVictims.AreConcealed([], false));
    }

    [Fact]
    public void The_reports_answer_decides_unless_something_on_it_says_otherwise()
    {
        IReadOnlyCollection<string>[] nobody = [];
        Assert.True(ConfidentialVictims.IsFamilyViolence(FamilyViolenceAnswers.Yes, null, nobody));
        Assert.True(ConfidentialVictims.IsFamilyViolence(FamilyViolenceAnswers.Possible, false, nobody));
        Assert.True(ConfidentialVictims.IsFamilyViolence(null, true, nobody));
        Assert.False(ConfidentialVictims.IsFamilyViolence(FamilyViolenceAnswers.No, null, nobody));
        Assert.False(ConfidentialVictims.IsFamilyViolence(null, false, nobody));
        Assert.Null(ConfidentialVictims.IsFamilyViolence(null, null, nobody));
        // The officer said no, and the crime data says that the victim is the offender's spouse, or was their girlfriend.
        Assert.True(ConfidentialVictims.IsFamilyViolence(FamilyViolenceAnswers.No, false, [["ST"], ["SE"]]));
        Assert.True(ConfidentialVictims.IsFamilyViolence(FamilyViolenceAnswers.No, false, [["BG"]]));
    }

    [Fact]
    public void Who_the_two_were_says_it_is_none_only_where_every_victim_was_a_stranger_or_the_like()
    {
        Assert.False(ConfidentialVictims.IsFamilyViolence(null, null, [["ST"], ["AQ", "NE"]]));
        Assert.Null(ConfidentialVictims.IsFamilyViolence(null, null, [["ST"], []]));
        Assert.Null(ConfidentialVictims.IsFamilyViolence(null, null, [["ST", "RU"]]));
        Assert.Null(ConfidentialVictims.IsFamilyViolence(null, null, [["OK"]]));
        Assert.Null(ConfidentialVictims.IsFamilyViolence(null, null, [["VO"]]));
    }

    [Fact]
    public void One_yes_among_the_report_and_its_charges_is_enough_and_a_no_needs_them_all()
    {
        Assert.True(ConfidentialVictims.Together(true, false, [null, true]));
        Assert.True(ConfidentialVictims.Together(false, null, [false, true]));
        Assert.True(ConfidentialVictims.Together(true, true, [false]));
        Assert.False(ConfidentialVictims.Together(true, false, [null]));
        Assert.Null(ConfidentialVictims.Together(true, null, [false]));
        Assert.False(ConfidentialVictims.Together(false, null, [false, false]));
        Assert.Null(ConfidentialVictims.Together(false, null, [false, null]));
        Assert.Null(ConfidentialVictims.Together(false, null, []));
    }
}
