using System.Globalization;
using System.Text;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Whether an id or a file name another system gave a recording holds the details of a victim who has a pseudonym (roadmap 1.27
/// and 1.11, D22). Such a name is not prose: it runs a person's name together with a date, a number or other words
/// (<c>JDoe_20261201.mp4</c>, <c>OBRIEN-0012</c>), where the whole words <see cref="PseudonymText"/> looks for are not there. So the
/// letters are compared alone, without accents, case, digits or punctuation. It errs toward withholding: a victim called Mary hides
/// <c>PRIMARY-01</c>. It cannot find a nickname or a misspelling, as <see cref="PseudonymText"/> cannot.
/// </summary>
public static class PseudonymCodes
{
    /// <summary>A name this long is found inside other letters; a shorter one (Li, Ng) only as a word of its own.</summary>
    private const int FoundAnywhereLength = 3;

    /// <summary>Whether <paramref name="code"/> holds one of the names, phone numbers, street lines or dates of birth.</summary>
    public static bool Holds(string code, IReadOnlyCollection<ProtectedTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (code.Length == 0 || terms.Count == 0)
            return false;

        var folded = Fold(code);
        var letters = Letters(folded);
        var digits = new string(folded.Where(char.IsAsciiDigit).ToArray());
        var words = Words(folded);
        foreach (var term in terms)
        {
            if (term.IsPhone ? HoldsPhone(digits, term.Text)
                : term.IsDate ? HoldsDate(digits, term.Text)
                : HoldsName(letters, words, term.Text))
                return true;
        }

        // Street lines, and dates and names as a text writes them ("1 June 1980", "4418 Larkspur"): the words of the code, spaced.
        var written = terms.Where(t => t.IsDate || t.IsPhone || t.Text.Any(char.IsAsciiDigit)).ToList();
        return written.Count > 0 && (Found(code) || Found(string.Join(' ', words)));

        bool Found(string text) => !string.Equals(PseudonymText.Substitute(text, written), text, StringComparison.Ordinal);
    }

    /// <summary>
    /// A text with each code in it that holds a victim's details replaced by <see cref="PseudonymText.Withheld"/>: a word with a
    /// digit, an underscore or a capital inside it, as an id or a file name has. The rest is <see cref="PseudonymText"/>'s.
    /// </summary>
    public static string Substitute(string text, IReadOnlyCollection<ProtectedTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (terms.Count == 0)
            return text;
        var builder = new StringBuilder(text.Length);
        for (var at = 0; at < text.Length;)
        {
            var end = at;
            while (end < text.Length && char.IsWhiteSpace(text[end]) == char.IsWhiteSpace(text[at]))
                end++;
            var run = text[at..end];
            builder.Append(LooksLikeCode(run) && Holds(run, terms) ? PseudonymText.Withheld : run);
            at = end;
        }
        return builder.ToString();
    }

    private static bool LooksLikeCode(string run) =>
        run.Any(c => char.IsDigit(c) || c == '_') || run.Zip(run.Skip(1)).Any(p => char.IsLower(p.First) && char.IsUpper(p.Second));

    private static bool HoldsName(string letters, IReadOnlyList<string> words, string name)
    {
        var parts = Fold(name).Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries).Select(Letters).Where(p => p.Length > 0).ToList();
        if (parts.Count == 0)
            return false;
        // The name run together, and with its first or last part as an initial: JANEDOE, JDOE, DOEJ.
        IEnumerable<string> forms = [string.Concat(parts)];
        if (parts.Count > 1)
            forms = [.. forms, parts[0][..1] + string.Concat(parts.Skip(1)), string.Concat(parts.SkipLast(1)) + parts[^1][..1]];
        return forms.Any(form => form.Length >= FoundAnywhereLength
            ? letters.Contains(form, StringComparison.Ordinal)
            : form.Length > 1 && words.Any(w => string.Equals(w, form, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The last seven digits, as a phone is compared elsewhere: the area code is often left out.</summary>
    private static bool HoldsPhone(string digits, string phone)
    {
        var number = new string(phone.Where(char.IsAsciiDigit).ToArray());
        return number.Length >= 7 && digits.Contains(number[^7..], StringComparison.Ordinal);
    }

    /// <summary>A date of birth in figures with nothing between them: year first, month first or day first, the year in four digits or two.</summary>
    private static bool HoldsDate(string digits, string date) =>
        DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birth)
        && new[] { "yyyyMMdd", "MMddyyyy", "ddMMyyyy", "yyMMdd", "MMddyy" }
            .Any(form => digits.Contains(birth.ToString(form, CultureInfo.InvariantCulture), StringComparison.Ordinal));

    /// <summary>The words a code runs together, split at anything that is not a letter or digit, between the two, and at a capital after a small letter.</summary>
    private static List<string> Words(string folded)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        var last = ' ';
        foreach (var c in folded)
        {
            var joins = char.IsLetterOrDigit(c) && char.IsLetterOrDigit(last)
                        && char.IsDigit(c) == char.IsDigit(last) && !(char.IsLower(last) && char.IsUpper(c));
            if (!joins && word.Length > 0)
            {
                words.Add(word.ToString());
                word.Clear();
            }
            if (char.IsLetterOrDigit(c))
                word.Append(c);
            last = c;
        }
        if (word.Length > 0)
            words.Add(word.ToString());
        return words;
    }

    private static string Letters(string folded) => new string(folded.Where(char.IsLetter).ToArray()).ToUpperInvariant();

    /// <summary>The text without accents, in plain forms of its letters: Muñoz is Munoz, Đinh is Dinh.</summary>
    private static string Fold(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value.Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format)
                continue;
            builder.Append(c switch { 'đ' => 'd', 'Đ' => 'D', 'ł' => 'l', 'Ł' => 'L', 'ø' => 'o', 'Ø' => 'O', _ => c });
        }
        return builder.ToString();
    }
}
