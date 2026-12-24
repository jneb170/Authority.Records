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

    [Theory]
    [InlineData("Fleet St Diner")]
    [InlineData("Foxglove Inn")]
    [InlineData("Q Mart")]
    [InlineData("Dyk House")]
    [InlineData("---")]
    public void A_short_name_inside_another_word_an_initial_and_part_of_a_name_do_not(string place) =>
        Assert.All(new[] { true, false }, isAddress => Assert.False(ScreenPseudonyms.IsNamedFor(place, Person, isAddress), place));
}
