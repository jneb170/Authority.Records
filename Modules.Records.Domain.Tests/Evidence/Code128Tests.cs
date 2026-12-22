using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 7a (D3, D10, D20): the Code 128 set B symbol a label's bars draw. Read back here by an independent rule (each
/// symbol's 11 modules looked up by the character it was built from), checked against a published check character, and refused for
/// what set B cannot say.
/// </summary>
public sealed class Code128Tests
{
    [Theory]
    [InlineData("Wikipedia", 88)] // the worked example of the check character on Wikipedia's "Code 128" page
    [InlineData("A", 34)] // 104 + 33, less 103
    public void The_check_character_is_the_published_one(string text, int check) => Assert.Equal(check, Code128.CheckValue(text));

    [Theory]
    [InlineData("EV-2026-000001")]
    [InlineData("LOC:MAIN-VAULT")]
    public void A_symbol_is_the_start_each_character_the_check_and_the_stop(string text)
    {
        var widths = Code128.Encode(text);

        // Start, the characters, check: six widths and 11 modules each; the stop has seven and 13.
        Assert.Equal(6 * (text.Length + 2) + 7, widths.Count);
        Assert.Equal(11 * (text.Length + 2) + 13, widths.Sum());
        Assert.Equal([2, 1, 1, 2, 1, 4], widths.Take(6)); // start B
        Assert.Equal([2, 3, 3, 1, 1, 1, 2], widths.TakeLast(7)); // stop
        Assert.All(widths, w => Assert.InRange(w, 1, 4));
    }

    [Fact]
    public void Every_character_of_set_B_has_its_own_pattern_of_11_modules_with_an_even_width_of_bars()
    {
        var patterns = Enumerable.Range(' ', '~' - ' ' + 1)
            .Select(c => Code128.Encode(((char)c).ToString()).Skip(6).Take(6).ToList())
            .ToList();

        Assert.Equal(95, patterns.Select(p => string.Concat(p)).Distinct().Count());
        Assert.All(patterns, p =>
        {
            Assert.Equal(11, p.Sum());
            Assert.Equal(0, (p[0] + p[2] + p[4]) % 2); // the symbology's own parity: a misprinted table breaks it
        });
    }

    [Theory]
    [InlineData("")]
    [InlineData("EV\n1")]
    [InlineData("ÉV-1")]
    public void Text_set_B_cannot_say_is_refused(string text) => Assert.Throws<ArgumentException>(() => Code128.Encode(text));
}
