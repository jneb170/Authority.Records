namespace Modules.Records.Domain.Evidence;

/// <summary>
/// A Code 128 barcode in code set B (ISO/IEC 15417): what an evidence label's bars say (roadmap 1.11, D3, D10 and D20). A pure
/// function from the text to the widths of its bars and spaces, so the label's drawing holds no encoding and the encoding can be
/// tested against published symbols. Set B alone covers a tag (capital letters, digits, dashes) and a location's <c>LOC:</c> code.
/// </summary>
public static class Code128
{
    /// <summary>The blank a symbol needs on each side, in modules, for a scanner to find its ends.</summary>
    public const int QuietZoneModules = 10;

    /// <summary>Set B holds the printable ASCII characters, the space first.</summary>
    private const char First = ' ';
    private const char Last = '~';

    private const int StartB = 104;
    private const int Stop = 106;
    private const int CheckModulus = 103;

    /// <summary>
    /// The bar and space widths of each symbol by its value, bar first: 0 to 102 the characters, 103 to 105 the starts of sets A,
    /// B and C, 106 the stop with its closing bar. Every symbol but the stop is 11 modules wide.
    /// </summary>
    private static readonly string[] Patterns =
    [
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    ];

    /// <summary>
    /// The symbol for <paramref name="text"/>: the widths in modules of its bars and spaces in turn, a bar first and last, from the
    /// start character through the check character to the stop. The quiet zones are the drawing's to leave.
    /// </summary>
    /// <exception cref="ArgumentException">The text is empty, or holds a character set B does not have.</exception>
    public static IReadOnlyList<int> Encode(string text)
    {
        var widths = new List<int>();
        foreach (var value in (int[])[StartB, .. Values(text), CheckValue(text), Stop])
            widths.AddRange(Patterns[value].Select(w => w - '0'));
        return widths;
    }

    /// <summary>The value of the check character: the start's value and each character's times its place, modulo 103.</summary>
    /// <exception cref="ArgumentException">The text is empty, or holds a character set B does not have.</exception>
    public static int CheckValue(string text) =>
        (StartB + Values(text).Select((value, index) => value * (index + 1)).Sum()) % CheckModulus;

    private static int[] Values(string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        return text.Select(c => c is >= First and <= Last
            ? c - First
            : throw new ArgumentException($"Code 128 set B has no character U+{(int)c:X4}.", nameof(text))).ToArray();
    }
}
