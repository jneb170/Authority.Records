using Modules.Records.Application.Locations;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Tests.Locations;

/// <summary>Roadmap 1.12, D31: one street, city, unit or name has one key however it was written.</summary>
public sealed class LocationMatchKeyBuilderTests
{
    [Theory]
    [InlineData("1234", 1234)]
    [InlineData(" 1234 ", 1234)]
    [InlineData("1234-1240", 1234)]
    [InlineData("1234B", 1234)]
    [InlineData("1234 1/2", 1234)]
    [InlineData("91-1030", 91)]
    [InlineData("0", 0)]
    [InlineData("007", 7)]
    [InlineData("N54W16164", null)]
    [InlineData("B12", null)]
    [InlineData("1234567890", null)]
    [InlineData("\u0661\u0662", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_street_number_counts_by_the_digits_it_begins_with(string? number, int? expected) =>
        Assert.Equal(expected, LocationMatchKeyBuilder.StreetNumberValue(number));

    [Theory]
    // The parts as picklist items, as the street's own text, and both.
    [InlineData("N", "Main", "ST", null, "N MAIN ST")]
    [InlineData(null, "North Main Street", null, null, "N MAIN ST")]
    [InlineData(null, "n. main st.", null, null, "N MAIN ST")]
    [InlineData("N", "N Main St", "ST", null, "N MAIN ST")]
    [InlineData("North", "Main", "Street", null, "N MAIN ST")]
    [InlineData(null, "Oak Avenue NW", null, null, "OAK AVE NW")]
    [InlineData(null, "Oak", "AVE", "NW", "OAK AVE NW")]
    // A part that says something else than the text is kept beside it.
    [InlineData("N", "East Ridge", "RD", null, "N EAST RIDGE RD")]
    [InlineData(null, "Park Lane", "DR", null, "PARK LANE DR")]
    // Words that look like a direction or a type and are the name.
    [InlineData(null, "North St", null, null, "NORTH ST")]
    [InlineData(null, "Avenue N", null, null, "AVE N")]
    [InlineData(null, "Avenue", null, null, "AVENUE")]
    [InlineData(null, "K", "AVE", null, "K AVE")]
    [InlineData(null, "North", null, null, "NORTH")]
    // Punctuation, accents, ordinals and routes.
    [InlineData(null, "O'Brien", "LN", null, "OBRIEN LN")]
    [InlineData(null, "O\u2019Brien Ln", null, null, "OBRIEN LN")]
    [InlineData(null, "O\u2018Brien", "LN", null, "OBRIEN LN")]
    [InlineData(null, "O\u02bcBrien", "LN", null, "OBRIEN LN")]
    [InlineData(null, "Kapi\u02bbolani", "BLVD", null, "KAPIOLANI BLVD")]
    [InlineData(null, "Ca\u00f1on", "RD", null, "CANON RD")]
    [InlineData(null, "\u0141\u00f3d\u017a", "ST", null, "LODZ ST")]
    [InlineData(null, "Stra\u00dfe", null, null, "STRASSE")]
    [InlineData(null, "15th", "ST", null, "15TH ST")]
    [InlineData(null, "FM 544", null, null, "FM 544")]
    [InlineData(null, "US-75", null, null, "US 75")]
    [InlineData(null, "Highway 75", null, null, "HWY 75")]
    [InlineData(null, "State Hwy. 121", null, null, "STATE HWY 121")]
    [InlineData(null, "County Road 5", null, null, "COUNTY RD 5")]
    [InlineData(null, "IH 35 North", null, null, "IH 35 N")]
    [InlineData(null, "IH 35", null, "North", "IH 35 N")]
    [InlineData(null, "IH 35E", null, "N", "IH 35E N")]
    [InlineData(null, "15th N", "ST", null, "15TH ST N")]
    [InlineData("W", "Avenue K", null, null, "W AVE K")]
    [InlineData(null, "Avenue K", "AVE", null, "AVE K")]
    [InlineData(null, "State Highway 121", "HWY", null, "STATE HWY 121")]
    [InlineData(null, "Highway 75", "RD", null, "HWY 75 RD")]
    [InlineData(null, "75", "HWY", "N", "HWY 75 N")]
    [InlineData(null, "75 Highway", null, null, "HWY 75")]
    [InlineData(null, "15", "ST", null, "15 ST")]
    [InlineData(null, "  Main   ", "ST", null, "MAIN ST")]
    // No name, no key: a type or a direction alone is no street.
    [InlineData("N", "", "ST", null, null)]
    [InlineData("N", null, "ST", null, null)]
    [InlineData(null, "---", null, null, null)]
    public void A_street_has_one_key_however_it_was_recorded(string? pre, string? name, string? type, string? post, string? expected) =>
        Assert.Equal(expected, LocationMatchKeyBuilder.Street(pre, name, type, post));

    [Theory]
    [InlineData("north main street", new[] { "N MAIN ST", "NORTH MAIN STREET", "N MAIN STREET" })]
    [InlineData("North Loop", new[] { "NORTH LOOP", "N LOOP" })]
    [InlineData("West Bend", new[] { "WEST BND", "WEST BEND", "W BEND" })]
    [InlineData("north main", new[] { "N MAIN", "NORTH MAIN" })]
    [InlineData("main", new[] { "MAIN" })]
    [InlineData("North", new[] { "NORTH" })]
    [InlineData("highway", new[] { "HIGHWAY", "HWY " })]
    [InlineData("highway 7", new[] { "HWY 7", "HIGHWAY 7" })]
    [InlineData("%", new string[0])]
    [InlineData(null, new string[0])]
    public void A_typed_street_is_looked_for_in_its_standard_form_and_as_typed(string? typed, string[] expected) =>
        Assert.Equal(expected, LocationMatchKeyBuilder.TypedStreet(typed));

    [Theory]
    [InlineData("H.E.B. & Joe's", "HEB AND JOES")]
    [InlineData("Walmart  Neighborhood-Market", "WALMART NEIGHBORHOOD MARKET")]
    [InlineData("San Jos\u00e9", "SAN JOSE")]
    [InlineData("***", null)]
    [InlineData(null, null)]
    public void A_name_or_city_is_its_words(string? text, string? expected) => Assert.Equal(expected, LocationMatchKeyBuilder.Text(text));

    [Fact]
    public void A_code_unit_that_is_no_character_parts_two_words_and_never_throws()
    {
        // Not InlineData: such a string does not survive being written into the test's name.
        Assert.Equal("ELM CREEK", LocationMatchKeyBuilder.Text("Elm\uFFFECreek"));
        Assert.Equal("ELM CREEK", LocationMatchKeyBuilder.Text("Elm\uD83DCreek"));
        Assert.Equal("ELM CREEK", LocationMatchKeyBuilder.Text("Elm \U0001F600 Creek"));
        Assert.Null(LocationMatchKeyBuilder.Text("\uFFFE"));
        Assert.Equal(["ELM CREEK"], LocationMatchKeyBuilder.TypedStreet("Elm\uFFFECreek"));
    }

    [Theory]
    [InlineData("4", "4")]
    [InlineData("#4", "4")]
    [InlineData("Apt. 4", "4")]
    [InlineData("apartment 4", "4")]
    [InlineData("Ste 400-B", "400 B")]
    [InlineData("Bldg 2 Apt 4", "2 4")]
    [InlineData("Trailer", "TRAILER")]
    [InlineData(null, null)]
    public void A_unit_is_its_number_without_the_word_for_it(string? unit, string? expected) =>
        Assert.Equal(expected, LocationMatchKeyBuilder.Unit(unit));

    [Fact]
    public void An_intersection_has_a_key_for_each_street_and_every_name_has_its_own()
    {
        Guid street = Guid.NewGuid(), avenue = Guid.NewGuid(), gone = Guid.NewGuid();
        var keys = LocationMatchKeyBuilder.Of(
            new LocationKeyParts(null, null, "15th", street, null, gone, "K", avenue, null, "Plano", null, ["The Corner", "---"]),
            new Dictionary<Guid, string> { [street] = "ST", [avenue] = "AVE" });

        Assert.Equal(("15TH ST", "K AVE", "PLANO", null, null), (keys.StreetKey, keys.CrossStreetKey, keys.CityKey, keys.UnitKey, keys.StreetNumberValue));
        Assert.Equal(["THE CORNER", null], keys.NameKeys);
    }

    [Fact]
    public void A_key_is_never_longer_than_its_column()
    {
        var key = LocationMatchKeyBuilder.Text(new string('a', 249) + " " + new string('b', 100))!;
        Assert.Equal(249, key.Length);
        Assert.True(LocationMatchKeyBuilder.Street("N", new string('x', 400), "ST", null)!.Length <= LocationMatchKeys.MaxLength);
    }
}
