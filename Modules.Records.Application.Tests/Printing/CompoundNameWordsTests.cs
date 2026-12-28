using Modules.Records.Application.Printing;

namespace Modules.Records.Application.Tests.Printing;

/// <summary>Which words of a compound name part are looked for by themselves: in running text (roadmap 1.7) and, the short ones too, in a place's name (1.12 PR 4).</summary>
public sealed class CompoundNameWordsTests
{
    [Theory]
    [InlineData("Garcia Lopez", "GARCIA LOPEZ", "GARCIA LOPEZ")]
    [InlineData("Kim-Nguyen", "NGUYEN", "KIM NGUYEN")]
    [InlineData("Mary Ann", "MARY", "MARY ANN")]
    [InlineData("De La Cruz Jr.", "CRUZ", "CRUZ")]
    [InlineData("Littlewren", "", "")]
    [InlineData("Unknown Black Woman", "", "")]
    // Person is a surname only where a hyphen joins it to another.
    [InlineData("Person-Williams", "PERSON WILLIAMS", "PERSON WILLIAMS")]
    [InlineData("Person-1", "", "")]
    [InlineData("Garcia - Missing Person", "GARCIA", "GARCIA")]
    [InlineData("Missing-Person", "", "")]
    [InlineData("Unknown Person", "", "")]
    public void Each_word_that_names_somebody_and_no_other(string part, string inText, string inAPlaceName)
    {
        Assert.Equal(inText, string.Join(' ', PrintPseudonyms.WordsWithin(part)));
        Assert.Equal(inAPlaceName, string.Join(' ', PrintPseudonyms.AllWordsWithin(part)));
    }
}
