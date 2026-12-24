using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Tests.Release;

/// <summary>How a protected person's name is taken out of what somebody typed about their own place (roadmap 1.12, 1.27). Whose place it is, is <c>PlaceWordsFlowTests</c>'.</summary>
public sealed class PlaceWordsTests
{
    private static readonly Guid Home = Guid.NewGuid();

    private static readonly PlaceWords Words = new(new Dictionary<Guid, PlaceWords.Place>
    {
        [Home] = new(["Van Dyke's place", "Blue house"], [["VAN DYKE", "DYKE", "LEE", "GARCIA JONES", "GARCIA", "JONES"]], []),
    });

    [Theory]
    [InlineData("Ask for Lee.", "Ask for [Withheld].")]
    [InlineData("Lee Van Dyke's dog bites", "[Withheld] dog bites")]
    [InlineData("the VanDyke barn, behind Fleet St", "the [Withheld] barn, behind Fleet St")]
    [InlineData("Garcia-Jones y Garcia Jones", "[Withheld] y [Withheld]")]
    [InlineData("Key with Jones,\nor Garcia", "Key with [Withheld],\nor [Withheld]")]
    [InlineData("Belongs to G a r c i a", "[Withheld]")]
    [InlineData("Gate code 1200#", "Gate code 1200#")]
    [InlineData("  ", "  ")]
    [InlineData(null, null)]
    public void Her_name_is_replaced_in_a_text_and_nothing_else(string? text, string? shown)
    {
        Assert.Equal(shown, Words.Text(Home, text));
        Assert.Equal(text, Words.Text(Guid.NewGuid(), text));
        Assert.Equal(text, PlaceWords.AsRecorded.Text(Home, text));
    }

    [Theory]
    // A hidden name the address begins with goes as the name does; her name elsewhere is replaced.
    [InlineData("Van Dyke's place, 12 Oak St, Austin, TX 78701", "12 Oak St, Austin, TX 78701")]
    [InlineData("VAN DYKE'S PLACE", null)]
    [InlineData("Lee's trailer, 12 Oak St, Austin", "[Withheld] trailer, 12 Oak St, Austin")]
    [InlineData("Blue house, 12 Oak St, Austin", "Blue house, 12 Oak St, Austin")]
    // Her name in a street or a city is the street's or the city's.
    [InlineData("12 Garcia St, Van Dyke, TX", "12 Garcia St, Van Dyke, TX")]
    [InlineData(null, null)]
    public void An_address_keeps_its_street_and_city(string? address, string? shown) => Assert.Equal(shown, Words.Address(Home, address));

    [Fact]
    public void The_first_name_shown_is_the_first_that_is_not_hers()
    {
        Assert.Equal("Blue house", Words.FirstName(Home, "Van Dyke's place"));
        Assert.Equal("Fleet Diner", Words.FirstName(Home, "Fleet Diner"));
        Assert.Equal(["Blue house"], Words.Names(Home, ["Van Dyke's place", "Blue house"]));
        Assert.Null(PlaceWords.NoneShown.FirstName(Home, "Blue house"));
    }
}
