using Modules.Records.Application.Release.Copies;
using Modules.Records.Application.Release.Pseudonyms;

namespace Modules.Records.Application.Tests.Release;

/// <summary>
/// Which names of a protected person's own place are hers (roadmap 1.12 PR 4): a search by a place's name finds it wherever the typed
/// letters stand, so her name counts there too. Which places are looked at is <c>LocationSearchFlowTests</c>'.
/// </summary>
public sealed class PlacesNamedForTests
{
    private static readonly ReleaseDecideReads.NameFacts Person = new(
        "Person", "Van Dyke", "Lee", "Q", null, [], null, null, [], [], [], [("Garcia-Jones", "Alma", null), ("Fox", null, null)]);

    [Theory]
    [InlineData("Van Dyke residence")]
    [InlineData("VanDyke's")]
    [InlineData("The Joneses")]
    [InlineData("Garcia y Asociados")]
    [InlineData("Alma\u2019s Place")]
    [InlineData("Lee's Landing")]
    [InlineData("The Lees")]
    [InlineData("Foxes' den")]
    public void A_name_of_hers_counts_whole_plural_joined_or_inside_a_longer_word(string place) =>
        Assert.True(ScreenPseudonyms.IsNamedFor(place, Person), place);

    [Theory]
    [InlineData("Fleet St Diner")]
    [InlineData("Foxglove Inn")]
    [InlineData("Q Mart")]
    [InlineData("Dyk House")]
    [InlineData("---")]
    public void A_short_name_inside_another_word_an_initial_and_part_of_a_name_do_not(string place) =>
        Assert.False(ScreenPseudonyms.IsNamedFor(place, Person), place);
}
