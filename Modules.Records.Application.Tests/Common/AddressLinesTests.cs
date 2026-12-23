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
    [InlineData("901 N Larkspur, Austin", false)]
    [InlineData("Larkspur Ln NW, Austin", false)]
    [InlineData("Elm St & Oak Ave, Plano", false)]
    [InlineData("", false)]
    [InlineData("Haggard Park, Plano", true)]
    [InlineData("2 trailers behind the barn, Plano", true)]
    [InlineData("Trailer behind the barn on Larkspur Ln, Plano", true)]
    [InlineData("Garcia & Sons Garage, Plano", true)]
    public void Anything_not_plainly_a_street_may_be_words_somebody_typed(string address, bool typed) =>
        Assert.Equal(typed, AddressLines.MayLeadWithTypedText(address));
}
