using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Tests.Common;

/// <summary>The hundred-block rule (roadmap 1.21, D42) and the FBI categories and family violence rule (D5).</summary>
public sealed class ReportClassificationTests
{
    [Theory]
    [InlineData("1234", "N", "Main", "St", null, "1200 block of N Main St")]
    [InlineData("1200", null, "Congress", "Ave", null, "1200 block of Congress Ave")]
    [InlineData("1299", null, "Congress", "Ave", "S", "1200 block of Congress Ave S")]
    [InlineData("1234-1240", null, "Lamar", "Blvd", null, "1200 block of Lamar Blvd")]
    [InlineData("12A", null, "Oak", "St", null, "0 block of Oak St")]
    [InlineData("99", null, "Oak", "St", null, "0 block of Oak St")]
    [InlineData("100", null, "Oak", "St", null, "100 block of Oak St")]
    [InlineData(" 4521 ", null, "Maple", "Ave", null, "4500 block of Maple Ave")]
    [InlineData(null, null, "Main", "St", null, "Main St")]
    [InlineData("", "N", "Main", "St", null, "N Main St")]
    [InlineData("N/A", null, "Main", "St", null, "Main St")]
    public void A_location_is_masked_to_its_hundred_block(string? number, string? pre, string street, string? type, string? post, string expected)
    {
        Assert.Equal(expected, HundredBlock.Mask(number, pre, street, type, post));
    }

    [Fact]
    public void A_location_with_no_street_gives_nothing()
    {
        Assert.Null(HundredBlock.Mask("1234", null, "  ", null, null));
        Assert.Null(HundredBlock.Mask(null, null, null, null, null));
    }

    [Theory]
    [InlineData("09A", NibrsOffenseGroups.Violent)]
    [InlineData("11A", NibrsOffenseGroups.Violent)]
    [InlineData("120", NibrsOffenseGroups.Violent)]
    [InlineData("13A", NibrsOffenseGroups.Violent)]
    [InlineData("13B", NibrsOffenseGroups.Other)]
    [InlineData("09C", NibrsOffenseGroups.Other)]
    [InlineData("11D", NibrsOffenseGroups.Other)]
    [InlineData("200", NibrsOffenseGroups.Property)]
    [InlineData("220", NibrsOffenseGroups.Property)]
    [InlineData("23H", NibrsOffenseGroups.Property)]
    [InlineData("240", NibrsOffenseGroups.Property)]
    [InlineData("35A", NibrsOffenseGroups.Other)]
    public void Each_offense_falls_in_the_fbis_category(string code, string category)
    {
        Assert.Equal(category, NibrsOffenseGroups.CategoryOf(code));
    }

    [Theory]
    [InlineData("13B", "SE", true)]
    [InlineData("13B", "XR", true)]
    [InlineData("120", "CH", true)]
    [InlineData("13B", "BE", false)]
    [InlineData("13B", "ST", false)]
    [InlineData("220", "SE", false)]
    public void Family_violence_outside_texas_is_a_person_crime_or_robbery_against_family_or_a_partner(string offense, string relationship, bool expected)
    {
        Assert.Equal(expected, NibrsOffenseGroups.IsFamilyViolence([offense], [relationship]));
    }
}
