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

    private static readonly PlaceWords HereOnARecord = new(new Dictionary<Guid, PlaceWords.Place>
    {
        [Home] = new([], [new(["VANDYKE", "DYKE", "LEE", "GARCIAJONES", "GARCIA", "JONES"], IsAddress: false)], []),
    });

    [Theory]
    [InlineData("Ask for Lee.", "Ask for [Withheld].")]
    [InlineData("Lee Van Dyke's dog bites", "[Withheld] dog bites")]
    [InlineData("the VanDyke barn, behind Fleet St", "the [Withheld] barn, behind Fleet St")]
    [InlineData("Garcia-Jones y Garcia Jones", "[Withheld] y [Withheld]")]
    [InlineData("Key with Jones,\nor Garcia", "Key with [Withheld],\nor [Withheld]")]
    [InlineData("Belongs to G a r c i a", "[Withheld]")]
    // A full stop with no space behind it parts two words, as in any other text.
    [InlineData("Dog in yard.Garcia lives here", "Dog in yard.[Withheld] lives here")]
    [InlineData("Ask Mr.Lee or L.Garcia.She works nights", "Ask Mr.[Withheld] or L.[Withheld].She works nights")]
    [InlineData("Key at the N.W. door", "Key at the N.W. door")]
    [InlineData("Gate code 1200#", "Gate code 1200#")]
    [InlineData("  ", "  ")]
    [InlineData(null, null)]
    public void Her_name_is_replaced_in_a_text_and_nothing_else(string? text, string? shown)
    {
        Assert.Equal(shown, Words.Text(Home, text));
        // Where only a record of hers is, no name inside a longer word counts, and these are none.
        Assert.Equal(shown, HereOnARecord.Text(Home, text));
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
    // Nor is one that stands where its street should.
    [InlineData("Harborview Ln", "Plano", "Quellinger Court, Plano, TX", "[Withheld] Court, Plano, TX")]
    [InlineData("Harborview", "Plano", "Harborview Ln, Plano, TX", "Harborview Ln, Plano, TX")]
    // Nor one that holds the street's own name too.
    [InlineData("Harborview Ln", "Plano", "Quellinger Harborview Place, Plano, TX", "[Withheld] Harborview Place, Plano, TX")]
    [InlineData("Harborview", "Plano", "Quellinger Harborview Ln, Plano, TX", "[Withheld] Harborview Ln, Plano, TX")]
    [InlineData("Quellinger", "Plano", "N Quellinger Ln, Plano, TX", "N Quellinger Ln, Plano, TX")]
    [InlineData("Quellinger", "Plano", "Oak St & Quellinger Ln, Plano, TX", "Oak St & Quellinger Ln, Plano, TX")]
    // Of a place with no street recorded, a street that is none of its names stays.
    [InlineData("", "Plano", "Quellinger Rd, Plano, TX", "Quellinger Rd, Plano, TX")]
    // On a street and in a city of the same name, only the name goes.
    [InlineData("Quellinger", "Quellinger", "Quellinger Place, 12 Quellinger Pl, Quellinger, TX", "12 Quellinger Pl, Quellinger, TX")]
    [InlineData("Quellinger", "Plano", "12 Quellinger Ln, Quellinger Place, Plano, TX", "12 Quellinger Ln, [Withheld] Place, Plano, TX")]
    [InlineData("Quellinger Pl", "Quellinger", "Quellinger Place, Quellinger, TX", "Quellinger Place, Quellinger, TX")]
    [InlineData("Oak St", "Quellinger Cove", "12 Oak St, Quellinger Cove, TX 76522", "12 Oak St, Quellinger Cove, TX 76522")]
    [InlineData("15th St", "Plano", "15th St & Quellinger Ave, Plano, TX", "15th St & Quellinger Ave, Plano, TX")]
    // Nor is one behind the street its city, when another is recorded.
    [InlineData("Harborview", "Plano", "4512 Harborview Ln, Alma Quellinger", "4512 Harborview Ln, [Withheld]")]
    [InlineData("Harborview", "Plano", "4512 Harborview Ln, Quellinger Farm", "4512 Harborview Ln, [Withheld] Farm")]
    [InlineData("Harborview", "Plano", "4512 Harborview Ln, Quellinger Ranch, TX 75074", "4512 Harborview Ln, [Withheld] Ranch, TX 75074")]
    [InlineData("Harborview", "", "4512 Harborview Ln, Quellinger Farm", "4512 Harborview Ln, Quellinger Farm")]
    [InlineData("Harborview", "", "4512 Harborview Ln, Blue house", "4512 Harborview Ln, Blue house")]
    [InlineData("Harborview", "Quellinger", "4512 Harborview Ln, Quellinger TX 75074-1234", "4512 Harborview Ln, Quellinger TX 75074-1234")]
    [InlineData("Harborview", "St. Alma", "4512 Harborview Ln, St Alma, Texas", "4512 Harborview Ln, St Alma, Texas")]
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
    [InlineData("4512 Harborview Ln, Quellinger Farm", "4512 Harborview Ln, [Withheld]")]
    [InlineData("4512 Harborview Ln, Plano, TX 75074", "4512 Harborview Ln, Plano, TX 75074")]
    public void Whoever_is_shown_nothing_typed_is_shown_no_name_that_reads_as_a_street_or_a_city(string address, string shown) =>
        Assert.Equal(shown, PlaceWords.NoneShown([At("Harborview", "Plano", address)]).Address(Home, address));

    [Theory]
    [InlineData("4512 Harborview Ln, Plano", "Plano", false)]
    [InlineData("4512 Harborview Ln, Plano, TX 75074", "Plano", false)]
    [InlineData("4512 Harborview Ln, Apt 2, Plano TX 75074", "Plano", false)]
    [InlineData("4512 Harborview Ln, Quellinger Farm", "Plano", true)]
    [InlineData("4512 Harborview Ln, Quellinger Ranch, TX 75074", "Plano", true)]
    [InlineData("Quellinger Place, 4512 Harborview Ln, Plano", "Plano", true)]
    public void A_plain_address_asks_nobody_who_is_protected_there(string address, string city, bool asks) =>
        Assert.Equal(asks, At("Harborview", city, address).MayNameSomebody);

    private static PlaceTyped At(string street, string city, string address) => new(Home, null, null, null, address, street, city);

    /// <summary>At her address a name of four letters counts inside a longer word, and not across two.</summary>
    [Theory]
    [InlineData("Normal maintenance", "Normal maintenance")]
    [InlineData("The Almahaus", "The [Withheld]")]
    [InlineData("Key with A l m a", "Key with [Withheld]")]
    public void An_ordinary_text_is_not_hers_for_the_letters_of_two_words(string text, string shown)
    {
        var words = new PlaceWords(new Dictionary<Guid, PlaceWords.Place> { [Home] = new([], [Hers("ALMA")], []) });
        Assert.Equal(shown, words.Text(Home, text));
    }

    [Fact]
    public void The_first_name_shown_is_the_first_that_is_not_hers()
    {
        Assert.Equal("Blue house", Words.FirstName(Home, "Van Dyke's place"));
        Assert.Equal("Fleet Diner", Words.FirstName(Home, "Fleet Diner"));
        Assert.Equal(["Blue house"], Words.Names(Home, ["Van Dyke's place", "Blue house"]));
        Assert.Null(PlaceWords.NoneShown([]).FirstName(Home, "Blue house"));
    }
}
