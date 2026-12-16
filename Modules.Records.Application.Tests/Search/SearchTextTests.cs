using Modules.Records.Application.Search;

namespace Modules.Records.Application.Tests.Search;

/// <summary>
/// How a search word becomes a LIKE pattern (roadmap 1.14, D10): the wildcards and the escape character typed in a
/// word match only themselves, and display text is lowered by invariant rules, every letter, as PostgreSQL's ICU
/// <c>lower()</c> does (but for two context-sensitive cases, pinned in <c>PostgresSearchIndexTests</c>), not A to Z only
/// as SQLite's.
/// </summary>
public sealed class SearchTextTests
{
    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("50%", @"50\%")]
    [InlineData("a_b", @"a\_b")]
    [InlineData(@"c:\temp", @"c:\\temp")]
    [InlineData(@"\%_", @"\\\%\_")]
    [InlineData("[x]", "[x]")]
    [InlineData("", "")]
    public void EscapeLike_escapes_the_wildcards_and_the_escape_character(string word, string expected) =>
        Assert.Equal(expected, SearchText.EscapeLike(word));

    [Theory]
    [InlineData("SMITH", "smith")]
    [InlineData("NÚÑEZ", "núñez")]
    [InlineData("ÉLODIE", "élodie")]
    [InlineData("STRAßE", "straße")]
    [InlineData("26-004583", "26-004583")]
    public void Lower_folds_every_letter_not_only_A_to_Z(string word, string expected) =>
        Assert.Equal(expected, SearchText.Lower(word));

    [Fact]
    public void Lower_does_not_depend_on_the_current_culture()
    {
        var before = Thread.CurrentThread.CurrentCulture;
        try
        {
            // Turkish lowers I to dotless ı; the database does not.
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");
            Assert.Equal("illinois", SearchText.Lower("ILLINOIS"));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = before;
        }
    }

    [Fact]
    public void Display_text_patterns_are_lowered_and_escaped()
    {
        Assert.Equal(@"%garcía\_lópez%", SearchText.ContainsLowered("GARCÍA_LÓPEZ"));
        Assert.Equal(@"mary 50\%%", SearchText.StartsWithLowered("Mary 50%"));
    }

    [Fact]
    public void Stored_form_patterns_are_escaped_but_keep_their_case()
    {
        Assert.Equal("%ABC123%", SearchText.Contains("ABC123"));
        Assert.Equal(@"GARC\%%", SearchText.StartsWith("GARC%"));
    }

    [Fact]
    public void The_escape_character_is_a_backslash() => Assert.Equal(@"\", SearchText.Escape);
}
