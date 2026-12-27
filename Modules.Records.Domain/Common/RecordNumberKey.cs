using System.Globalization;
using System.Text;

namespace Modules.Records.Domain.Common;

/// <summary>
/// A record number as it is compared (roadmap 3.10, <c>Documents/specs/3.10-record-numbers.md</c>, rule 2): without the blanks around it, its
/// letters in capitals. "26-a7" and "26-A7 " are one number, as NIBRS sends an incident's (data element 2, trimmed and in capitals).
/// </summary>
/// <remarks>
/// The blanks and the letters are few on purpose: the databases that bring the list of numbers up to date at a start
/// (<c>RecordNumberList.SyncAsync</c>) compute the same key in SQL, and must agree with this on every number. Letters outside
/// a to z are compared as they are.
/// </remarks>
public static class RecordNumberKey
{
    /// <summary>What counts as a blank: space, tab, line feed, carriage return and the no-break space that pasted text brings.</summary>
    public const string Blanks = " \t\n\r\u00A0";

    private static readonly char[] BlankCharacters = Blanks.ToCharArray();

    /// <summary>The key of <paramref name="number"/>, or null when there is no number.</summary>
    public static string? Of(string? number)
    {
        var trimmed = number?.Trim(BlankCharacters);
        return string.IsNullOrEmpty(trimmed)
            ? null
            : string.Create(trimmed.Length, trimmed, static (key, text) =>
            {
                for (var i = 0; i < key.Length; i++)
                    key[i] = char.IsAsciiLetterLower(text[i]) ? (char)(text[i] - ('a' - 'A')) : text[i];
            });
    }

    /// <summary>
    /// Whether everything in <paramref name="number"/>, blanks around it aside, is a letter, a digit, a sign or an ordinary space. Anything else (a zero-width
    /// or a wide space, a control character) would make another number of one that looks the same on screen and on paper.
    /// </summary>
    public static bool IsPlain(string? number) => (Of(number) ?? string.Empty).EnumerateRunes().All(rune => rune.Value == ' ' || Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
        or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber
        or UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
        or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation
        or UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol);
}
