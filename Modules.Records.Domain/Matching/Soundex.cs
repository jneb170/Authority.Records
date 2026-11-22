namespace Modules.Records.Domain.Matching;

/// <summary>
/// American Soundex (the NARA rules): keep the first letter, code the rest as digits, drop
/// vowels, collapse adjacent letters with the same code (also across H and W), pad to four.
/// "ROBERT" and "RUPERT" are both R163. Coarse on purpose: it finds candidates for a person to
/// review, it never decides a match on its own.
/// </summary>
public static class Soundex
{
    /// <summary>The four-character code, or an empty string when the input has no letters A-Z.</summary>
    public static string Encode(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        Span<char> result = stackalloc char[4];
        var length = 0;
        var previousCode = '\0';

        foreach (var raw in value)
        {
            var letter = char.ToUpperInvariant(raw);
            if (letter is < 'A' or > 'Z')
                continue;

            var code = CodeFor(letter);
            if (length == 0)
            {
                result[length++] = letter;
                previousCode = code;
                continue;
            }

            if (code == '0')
            {
                // A vowel separates two letters with the same code; H and W do not.
                if (letter is not ('H' or 'W'))
                    previousCode = '0';
                continue;
            }

            if (code != previousCode)
            {
                result[length++] = code;
                if (length == 4)
                    break;
            }

            previousCode = code;
        }

        if (length == 0)
            return string.Empty;

        while (length < 4)
            result[length++] = '0';

        return new string(result);
    }

    private static char CodeFor(char letter) => letter switch
    {
        'B' or 'F' or 'P' or 'V' => '1',
        'C' or 'G' or 'J' or 'K' or 'Q' or 'S' or 'X' or 'Z' => '2',
        'D' or 'T' => '3',
        'L' => '4',
        'M' or 'N' => '5',
        'R' => '6',
        _ => '0' // A E I O U Y H W
    };
}
