using Modules.Records.Application.Common;

namespace Modules.Records.Application.Tests.Common;

public class AddressLinesTests
{
    [Theory]
    [InlineData("901 Larkspur Ln, Austin, TX 78701", new[] { "901 Larkspur Ln" })]
    [InlineData("901 Larkspur Ln, Austin 78701", new[] { "901 Larkspur Ln" })]
    [InlineData("901 Larkspur Ln", new[] { "901 Larkspur Ln" })]
    [InlineData("901 Larkspur Ln, Apt 4, Austin", new[] { "901 Larkspur Ln" })]
    [InlineData("901 Larkspur Ln, 2nd Floor, Austin", new[] { "901 Larkspur Ln" })]
    [InlineData("Broadway, Plano, Collin County, TX 75074", new[] { "Broadway" })]
    [InlineData("Elm St & Oak Ave, Plano", new[] { "Elm St & Oak Ave" })]
    [InlineData("Shady Pines, 901 Larkspur Ln, Austin", new[] { "Shady Pines", "901 Larkspur Ln" })]
    [InlineData("Shady Pines, 901 Larkspur Ln", new[] { "Shady Pines", "901 Larkspur Ln" })]
    [InlineData("Shady Pines, Larkspur, Austin, Texas", new[] { "Shady Pines", "Larkspur" })]
    [InlineData("Shady Pines Trailer Park, Lot 14, 901 Larkspur Ln, Austin", new[] { "Shady Pines Trailer Park", "901 Larkspur Ln" })]
    [InlineData("Harbor Place, 901 Larkspur Ln, Austin", new[] { "Harbor Place", "901 Larkspur Ln" })]
    [InlineData("30.2672, -97.7431, Austin", new[] { "30.2672, -97.7431" })]
    [InlineData("Shady Pines, Austin", new[] { "Shady Pines" })]
    [InlineData("Shady Pines, 2nd Floor, Austin", new[] { "Shady Pines" })]
    [InlineData("Apt 4, 901 Larkspur Ln, Austin", new[] { "901 Larkspur Ln" })]
    [InlineData("901 Larkspur Ln, Bldg 2 Apt 4, Austin, Tex.", new[] { "901 Larkspur Ln" })]
    [InlineData("Shady Pines, 12 House Rd", new[] { "Shady Pines", "12 House Rd" })]
    [InlineData("RR 2, Box 45, Austin", new[] { "RR 2, Box 45" })]
    [InlineData("Hwy 21, Austin", new[] { "Hwy 21" })]
    // A unit with no comma before it: the house is found with it and without.
    [InlineData("901 Larkspur Ln #4, Austin", new[] { "901 Larkspur Ln #4", "901 Larkspur Ln" })]
    [InlineData("Shady Pines, 901 Broadway Suite 300, Austin", new[] { "Shady Pines", "901 Broadway Suite 300", "901 Broadway" })]
    [InlineData("100 Space Dr, Austin", new[] { "100 Space Dr" })]
    [InlineData("4521 N Avenue K, Plano", new[] { "4521 N Avenue K" })]
    // The country however it is written: the city before it is no line.
    [InlineData("Shady Pines, Austin, TX 78701 USA", new[] { "Shady Pines" })]
    [InlineData("Legacy West, Plano, TX 75024, U.S.A.", new[] { "Legacy West" })]
    [InlineData("Legacy West, Plano, TX 75024, United States of America", new[] { "Legacy West" })]
    // Words every address could have are no line of their own: each line is looked for in every text about the person.
    [InlineData("House, north side of the lake, Austin", new[] { "House, north side of the lake, Austin" })]
    [InlineData("2 miles south, behind the barn, Austin, TX 78701", new[] { "2 miles south, behind the barn, Austin" })]
    [InlineData("Trailer, Austin", new[] { "Trailer, Austin" })]
    [InlineData("House", new string[0])]
    [InlineData("", new string[0])]
    [InlineData(null, new string[0])]
    public void The_lines_that_find_an_address_are_what_it_leads_with_and_its_street_and_never_its_city_or_unit(string? address, string[] lines) =>
        Assert.Equal(lines, AddressLines.Of(address));

    [Theory]
    [InlineData("Shady Pines Trailer Park, Lot 14, Austin", "Shady Pines Trailer Park, Lot 14")]
    [InlineData("30.2672, -97.7431, Austin", "30.2672, -97.7431")]
    [InlineData("Larkspur Apartments, 901 Larkspur Ln, Austin", "901 Larkspur Ln")]
    public void An_address_is_compared_by_each_line_and_by_a_name_that_holds_commas(string address, string recorded) =>
        Assert.Contains(recorded, AddressLines.Leads(address));

    [Fact]
    public void An_address_in_the_same_city_is_not_compared_by_the_city() =>
        Assert.DoesNotContain("Austin", AddressLines.Leads("901 Larkspur Ln, Austin, TX"));

    [Theory]
    [InlineData("901 Larkspur Ln, Austin", false)]
    [InlineData("901 Larkspur Ln, Apt 4, Austin, TX 78701-1234, USA", false)]
    [InlineData("901 Larkspur Ln, Austin 78701", false)]
    [InlineData("12 House Rd, Round Rock, Texas", false)]
    [InlineData("Apt 4, 901 Larkspur Ln, St. Louis, MO", false)]
    [InlineData("4521 County Road 12, Plano", false)]
    [InlineData("State Highway 121 N, Plano", false)]
    [InlineData("PO Box 12, Plano", false)]
    [InlineData("RR 2, Box 45, Plano", false)]
    [InlineData("30.2672, -97.7431, Austin", false)]
    [InlineData("901 N Larkspur, Austin", false)]
    [InlineData("Larkspur Ln NW, Austin", false)]
    [InlineData("Elm St & Oak Ave, Plano", false)]
    [InlineData("3001 E Plano Pkwy #400, Plano, TX 75074, USA", false)]
    [InlineData("901 Larkspur Ln Apt 4, Austin TX 78701 USA", false)]
    [InlineData("901 N Larkspur Blvd Unit 12B, Austin", false)]
    [InlineData("901 Broadway St Suite 300 Bldg B, Austin", false)]
    [InlineData("4521 FM 1460 #4, Georgetown", false)]
    [InlineData("901 Larkspur Ln Rear, Austin", false)]
    [InlineData("4521 N Martin Luther King Jr Blvd, Austin", false)]
    [InlineData("4521 N Avenue K, Plano", false)]
    [InlineData("4521 N Cedar Springs, Dallas", false)]
    [InlineData("901 Larkspur Ln, The Colony, TX", false)]
    [InlineData("", false)]
    [InlineData("Haggard Park, Plano", true)]
    [InlineData("2 doors down Rhea Oak Ln, Plano", true)]
    [InlineData("901 Larkspur Ln Unit Rhea, Plano", true)]
    [InlineData("901 Larkspur Ln, The barn", true)]
    [InlineData("2 trailers behind the barn, Plano", true)]
    [InlineData("Trailer behind the barn on Larkspur Ln, Plano", true)]
    [InlineData("Garcia & Sons Garage, Plano", true)]
    [InlineData("2 miles south, behind Rhea's barn, Plano", true)]
    [InlineData("Oak St, trailer behind Rhea's, Plano", true)]
    [InlineData("Elm St & Oak Ave, by Rhea's, Plano", true)]
    [InlineData("901 Larkspur Ln, behind the shop", true)]
    [InlineData("Behind Rhea's Place, Plano", true)]
    [InlineData("Rhea's Place, Plano", true)]
    [InlineData("901 Larkspur Ln, Unit Rhea, Plano", true)]
    [InlineData("901 Larkspur Ln, Rhea Ranch, Plano", true)]
    public void Anything_not_plainly_a_street_may_be_words_somebody_typed(string address, bool typed) =>
        Assert.Equal(typed, AddressLines.MayHoldTypedText(address));

    [Theory]
    [InlineData("901 Larkspur Ln, Austin, TX", new[] { "901 Larkspur Ln", "Austin", "TX" })]
    [InlineData("Trailer behind the barn,901 Larkspur Ln , Austin, TX", new[] { "901 Larkspur Ln", "TX" })]
    [InlineData("30.2672,-97.7431, Austin", new[] { "30.2672,-97.7431", "Austin" })]
    public void The_plain_parts_are_where_they_stand_and_behind_a_description_the_city_is_not_one(string address, string[] plain) =>
        Assert.Equal(plain, AddressLines.PlainStretches(address).Select(p => address[p.Start..p.End]));
}
