using Modules.Records.Domain.Evidence;

namespace Modules.Records.Domain.Tests.Evidence;

/// <summary>
/// Roadmap 1.11 PR 7a (D3, D10, D20): the Code 128 set B symbol a label's bars draw, compared bar by bar with what another encoder
/// draws, its check character with a published example, and refused for what set B cannot say.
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

    // What ZXing (zxing-cpp 3.2, the library behind many scanner apps) draws for the same texts, as the width of each bar and space in
    // modules. Every character of set B is in the first, no two digits together, so that it stays in set B throughout.
    [Theory]
    [InlineData(EveryCharacter, EveryCharacterDrawn)]
    [InlineData("LOC:MAIN-VAULT", "2112141321311331211313213212211131231113232313111133211221323111231113232131311321312133113311212331112")]
    public void Each_bar_and_space_is_as_another_encoder_draws_it(string text, string drawn) => Assert.Equal(drawn, string.Concat(Code128.Encode(text)));

    private const string EveryCharacter = "a !\"b#$%c&'(d)*+e,-.f/:;g<=>h?@AiBCDjEFGkHIJlKLMmNOPnQRSoTUVpWXYqZ[\\r]^_s`{|t}~0u1v2w3x4y5z6a7b8c9";

    private const string EveryCharacterDrawn =
        "21121412112421222222212222222112142112122312132213122214112212221312231213221214122122121322131223121211221411" +
        "22321221321222311124121132223212213122121221143221123222112121231224112123212321211113231421121311231313211123" +
        "13142211132113132311211313241211231113231311112133221114112331132131113123413111113321133121313121241112211331" +
        "23113121311313411121331121313131112311124231132133112131211312114231231133211131411112124122141143111111122411" +
        "42121114224121211111431241121113411311411231221242111232214112122232114211122211324212112212312121412132122141" +
        "212231121211243121311214213112221411223211222321212331112";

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
