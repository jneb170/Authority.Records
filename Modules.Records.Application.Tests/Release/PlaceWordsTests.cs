using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Tests.Release;

/// <summary>How a protected person's name is taken out of what somebody typed about their own place (roadmap 1.12, 1.27). Whose place it is, is <c>PlaceWordsFlowTests</c>'.</summary>
public sealed class PlaceWordsTests
{
    private static readonly Guid Home = Guid.NewGuid();

    private static ScreenPseudonyms.NamesAtPlace Hers(params string[] names) => new(names, IsAddress: true);

    private static readonly PlaceWords Words = new(new Dictionary<Guid, PlaceWords.Place>
    {
        [Home] = new(["Van Dyke's place", "Blue house"], [Hers("VANDYKE", "DYKE", "LEE", "GARCIAJONES", "GARCIA", "JONES")], []),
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

    /// <summary>A home can be called what a street is called: "Quellinger Place". Its own street is the one that is recorded for it.</summary>
    [Theory]
    [InlineData("Harborview Ln", "Plano", "Quellinger Place, 4512 Harborview Ln, Plano, TX 75074", "4512 Harborview Ln, Plano, TX 75074")]
    [InlineData("Harborview Ln", "Plano", "4512 Harborview Lane, Quellinger Place, Plano, TX", "4512 Harborview Lane, [Withheld] Place, Plano, TX")]
    [InlineData("Harborview Ln", "Plano", "Quellinger Court Apt 2, 4512 Harborview Ln, Plano", "[Withheld] Court Apt 2, 4512 Harborview Ln, Plano")]
    [InlineData("Harborview Ln", "Plano", "Quellinger Place, 4512 Harbourview, Plano", "4512 Harbourview, Plano")]
    [InlineData("", "Plano", "Quellinger Place, Plano, TX", "Plano, TX")]
    [InlineData("", "Plano", "Rhea's Farm, Quellinger Trail, Plano, TX", "Rhea's Farm, [Withheld] Trail, Plano, TX")]
    // Of a place with no street recorded, a street that is none of its names stays.
    [InlineData("", "Plano", "Quellinger Rd, Plano, TX", "Quellinger Rd, Plano, TX")]
    // On a street and in a city of the same name, only the name goes.
    [InlineData("Quellinger", "Quellinger", "Quellinger Place, 12 Quellinger Pl, Quellinger, TX", "12 Quellinger Pl, Quellinger, TX")]
    [InlineData("Quellinger", "Plano", "12 Quellinger Ln, Quellinger Place, Plano, TX", "12 Quellinger Ln, [Withheld] Place, Plano, TX")]
    [InlineData("Quellinger Pl", "Quellinger", "Quellinger Place, Quellinger, TX", "Quellinger Place, Quellinger, TX")]
    [InlineData("Oak St", "Quellinger Cove", "12 Oak St, Quellinger Cove, TX 76522", "12 Oak St, Quellinger Cove, TX 76522")]
    [InlineData("15th St", "Plano", "15th St & Quellinger Ave, Plano, TX", "15th St & Quellinger Ave, Plano, TX")]
    public void A_name_that_reads_as_a_street_is_no_street_of_the_place(string street, string city, string address, string shown)
    {
        var words = new PlaceWords(new Dictionary<Guid, PlaceWords.Place>
        {
            [Home] = new(["Quellinger Place", "Rhea's Farm, Quellinger Trail", "Blue house"], [Hers("QUELLINGER", "ALMA")], [], street, city),
        });
        Assert.Equal(shown, words.Address(Home, address));
    }

    [Theory]
    [InlineData("Quellinger Place, 4512 Harborview Ln, Plano, TX 75074", "[Withheld], 4512 Harborview Ln, Plano, TX 75074")]
    [InlineData("12 Oak St, Copperas Cove, TX 76522", "12 Oak St, Copperas Cove, TX 76522")]
    public void Whoever_is_shown_nothing_typed_is_shown_no_name_that_reads_as_a_street(string address, string shown) =>
        Assert.Equal(shown, PlaceWords.NoneShown.Address(Home, address));

    [Fact]
    public void The_first_name_shown_is_the_first_that_is_not_hers()
    {
        Assert.Equal("Blue house", Words.FirstName(Home, "Van Dyke's place"));
        Assert.Equal("Fleet Diner", Words.FirstName(Home, "Fleet Diner"));
        Assert.Equal(["Blue house"], Words.Names(Home, ["Van Dyke's place", "Blue house"]));
        Assert.Null(PlaceWords.NoneShown.FirstName(Home, "Blue house"));
    }
}
