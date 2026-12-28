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

    [Theory]
    // A street number typed into the street name, with no street number (spec Review, PR 3, item 12): still its block.
    [InlineData(null, null, "1234 Main", "St", null, "1200 block of Main St")]
    [InlineData("", "N", "1234-1240 Lamar", "Blvd", null, "1200 block of N Lamar Blvd")]
    [InlineData(" ", null, "12A Oak", "St", null, "0 block of Oak St")]
    [InlineData("N/A", null, "4521 Maple", "Ave", null, "4500 block of Maple Ave")]
    [InlineData(null, null, "#1234 Main", "St", null, "1200 block of Main St")]
    // An ordinal names a street, as does a name that starts with a letter; typed in both, the name's copy of the number is dropped.
    [InlineData(null, "W", "5th", "St", null, "W 5th St")]
    [InlineData(null, null, "21st Avenue", null, null, "21st Avenue")]
    [InlineData(null, null, "2nd", "St", null, "2nd St")]
    [InlineData(null, null, "I-35 Frontage", "Rd", null, "I-35 Frontage Rd")]
    [InlineData("300", null, "1234 Main", "St", null, "300 block of Main St")]
    public void A_number_typed_into_the_street_name_is_masked_too(string? number, string? pre, string street, string? type, string? post, string expected)
    {
        Assert.Equal(expected, HundredBlock.Mask(number, pre, street, type, post));
    }

    [Theory]
    // An apartment, suite or other unit typed after the street's name is dropped (D42: never printed).
    [InlineData(null, "1234 Main St #400", null, "1200 block of Main St")]
    [InlineData("1234", "Main St Apt 4B", null, "1200 block of Main St")]
    [InlineData("1234", "Main Suite 200", "St", "1200 block of Main St")]
    [InlineData("1234", "Main#12", "St", "1200 block of Main St")]
    [InlineData("1234", "Oak Ste. 5", "Ave", "1200 block of Oak Ave")]
    // A designator that ends the name, or begins it, is a word of the name.
    [InlineData("1234", "Parking Lot", "Rd", "1200 block of Parking Lot Rd")]
    [InlineData("1234", "Unit", "Rd", "1200 block of Unit Rd")]
    public void A_unit_typed_into_the_street_name_is_dropped(string? number, string street, string? type, string expected) =>
        Assert.Equal(expected, HundredBlock.Mask(number, null, street, type, null));

    [Theory]
    // A street name that starts with a number the rule cannot read fails closed: no street, so only the area is shown.
    [InlineData(null, "1234½ Main")]
    [InlineData(null, "1234, Main")]
    [InlineData(null, "1234-B Main")]
    [InlineData(null, "12AB Main")]
    [InlineData("300", "1234½ Main")]
    [InlineData(null, "100")]
    [InlineData(null, "#")]
    public void A_street_name_that_starts_with_an_unreadable_number_gives_no_street(string? number, string street)
    {
        Assert.Null(HundredBlock.Mask(number, null, street, "St", null));
    }

    /// <summary>Roadmap 1.12, D24: an intersection is its two streets. A corner is no one's address, so nothing is rounded.</summary>
    [Theory]
    [InlineData("15th", "St", "K", "Ave", "15th St & K Ave")]
    [InlineData("Main", "St", "Elm", null, "Main St & Elm")]
    // A house number or a unit typed into either name never reaches the public.
    [InlineData("1234 Main", "St", "1520 K", "Ave", "Main St & K Ave")]
    [InlineData("Main St #400", null, "K Apt 4B", "Ave", "Main St & K Ave")]
    // A name that cannot be read gives nothing at all, not the other street alone.
    [InlineData("1234½ Main", "St", "K", "Ave", null)]
    [InlineData("15th", "St", "12AB K", "Ave", null)]
    [InlineData("15th", "St", " ", null, null)]
    [InlineData("", null, "K", "Ave", null)]
    public void An_intersection_is_masked_to_its_two_streets(string street, string? type, string cross, string? crossType, string? expected) =>
        Assert.Equal(expected, HundredBlock.MaskIntersection((null, street, type, null), (null, cross, crossType, null)));

    [Fact]
    public void An_intersections_directions_are_kept_and_the_line_is_cut_to_its_column()
    {
        Assert.Equal("E 15th St & N K Ave", HundredBlock.MaskIntersection(("E", "15th", "St", null), ("N", "K", "Ave", null)));
        Assert.Equal(HundredBlock.MaxLength,
            HundredBlock.MaskIntersection((null, new string('a', 150), null, null), (null, new string('b', 150), null, null))!.Length);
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
