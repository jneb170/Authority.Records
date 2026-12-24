using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Tests.Release;

/// <summary>
/// Which names of a protected person's own place are hers (roadmap 1.12 PR 4): a search by a place's name finds it wherever the typed
/// letters stand, so in the name of her address hers counts there too, and in that of a place where only a record of hers is, as a word.
/// Which places are looked at is <c>LocationSearchFlowTests</c>'.
/// </summary>
public sealed class PlacesNamedForTests
{
    private static readonly ReleaseDecideReads.NameFacts Person = new(
        "Person", "Van Dyke", "Lee", "Q", null, [], null, null, [], [], [], [("Garcia-Jones", "Alma", null), ("Fox", null, null)]);

    [Theory]
    [InlineData("Van Dyke residence")]
    [InlineData("VanDyke's")]
    [InlineData("The Van Dykes")]
    [InlineData("The Joneses")]
    [InlineData("Al Ma's Place")]
    [InlineData("Garcia y Asociados")]
    [InlineData("Alma\u2019s Place")]
    [InlineData("Lee's Landing")]
    [InlineData("The Lees")]
    [InlineData("Foxes' den")]
    public void A_name_of_hers_counts_as_a_word_plural_possessive_or_however_it_is_spaced(string place) =>
        Assert.All(new[] { true, false }, isAddress => Assert.True(ScreenPseudonyms.IsNamedFor(place, Person, isAddress), place));

    [Theory]
    [InlineData("The Vandykehaus")]
    [InlineData("Jonesborough Market")]
    public void Inside_a_longer_word_it_counts_only_in_the_name_of_an_address_of_hers(string place)
    {
        Assert.True(ScreenPseudonyms.IsNamedFor(place, Person, isAddress: true), place);
        Assert.False(ScreenPseudonyms.IsNamedFor(place, Person, isAddress: false), place);
    }

    /// <summary>Each word of a compound name names her, a short one too; a particle, a suffix and what stands in the place of a name do not.</summary>
    [Theory]
    [InlineData("Kim-Nguyen", "Mary Ann", "Kim residence", true)]
    [InlineData("Kim-Nguyen", "Mary Ann", "The Kims", true)]
    [InlineData("Kim-Nguyen", "Mary Ann", "Ann's house", true)]
    [InlineData("Kim-Nguyen", "Mary Ann", "Kimono House", false)]
    [InlineData("De La Cruz Jr", "Ana", "Plaza De La Raza", false)]
    [InlineData("De La Cruz Jr", "Ana", "Jr's Diner", false)]
    [InlineData("Van Der Berg", "Ana", "Van Lot", false)]
    [InlineData("Lee", "Baby Girl", "Baby World", false)]
    // A name of one character, and one in a script that does not part its words; and a name past where a key is cut.
    [InlineData("\u738b", "Ana", "\u738b residence", true)]
    [InlineData("\u738b", "Ana", "\u738b\u5bb6", true)]
    [InlineData("Quellinger", "Ana", "LONG Quellinger", true)]
    public void Each_word_of_a_compound_name_and_the_whole_of_any_name_counts(string last, string first, string place, bool expected)
    {
        var filler = string.Join(' ', Enumerable.Repeat("house", 60));
        var person = Person with { LastOrBusinessName = last, FirstName = first, MiddleName = null, Aliases = [] };
        Assert.Equal(expected, ScreenPseudonyms.IsNamedFor(place.Replace("LONG ", filler + " ", StringComparison.Ordinal), person, isAddress: true));
    }

    [Theory]
    [InlineData("Fleet St Diner")]
    [InlineData("Foxglove Inn")]
    [InlineData("Q Mart")]
    [InlineData("Dyk House")]
    [InlineData("---")]
    public void A_short_name_inside_another_word_an_initial_and_part_of_a_name_do_not(string place) =>
        Assert.All(new[] { true, false }, isAddress => Assert.False(ScreenPseudonyms.IsNamedFor(place, Person, isAddress), place));
}
