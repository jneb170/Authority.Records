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

    /// <summary>Whether <paramref name="code"/> holds one of the names, phone numbers, street lines, dates of birth or vehicle numbers.</summary>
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
                : term.IsVehicleNumber ? HoldsVehicleNumber(folded, term.Text)
                : term.IsExact ? HoldsName(letters, words, term.Text)
                : HoldsStreet(folded, term.Text))
                return true;
        }

        // Street lines, and dates and names as a text writes them ("1 June 1980", "4418 Larkspur"): the words of the code, spaced.
        var written = terms.Where(t => t.IsDate || t.IsPhone || t.Text.Any(char.IsAsciiDigit)).ToList();
        return written.Count > 0 && (Found(code) || Found(string.Join(' ', words)));

        bool Found(string text) => !string.Equals(PseudonymText.Substitute(text, written), text, StringComparison.Ordinal);
    }

    /// <summary>
    /// A text with each code in it that holds a victim's details replaced by <see cref="PseudonymText.Withheld"/>: a word with a
    /// digit, an underscore, a capital, or a dot, dash or slash inside it, as an id or a file name has. Any other word is one only
    /// when it is the whole name run together (<c>janedoe</c>, <c>JDOE</c>), so an ordinary word with a name inside it stays. The
    /// rest is <see cref="PseudonymText"/>'s.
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
            builder.Append((LooksLikeCode(run) ? Holds(run, terms) : IsNameRunTogether(run, terms)) ? PseudonymText.Withheld : run);
            at = end;
        }
        return builder.ToString();
    }

    private static bool LooksLikeCode(string run)
    {
        for (var i = 0; i < run.Length; i++)
        {
            if (char.IsDigit(run[i]) || run[i] == '_')
                return true;
            if (i == 0 || i == run.Length - 1)
                continue;
            if ((char.IsLower(run[i - 1]) && char.IsUpper(run[i])) || (char.IsLower(run[i]) && char.IsUpper(run[i + 1]))
                || (run[i] is '.' or '-' or '/' or '\\' && char.IsLetter(run[i - 1]) && char.IsLetter(run[i + 1])))
                return true;
        }
        return false;
    }

    private static bool IsNameRunTogether(string word, IReadOnlyCollection<ProtectedTerm> terms)
    {
        var folded = Fold(word);
        var letters = Letters(folded);
        // "janedoe's" is Jane Doe's.
        var owner = folded.LastIndexOfAny(['\'', '\u2019']) is > 0 and var at && Letters(folded[at..]) == "S" ? Letters(folded[..at]) : letters;
        return terms.Any(t => t.IsExact && NameForms(t.Text) is { Count: > 1 } forms
                              && (forms.Contains(letters, StringComparer.Ordinal) || forms.Contains(owner, StringComparer.Ordinal)));
    }

    private static bool HoldsName(string letters, IReadOnlyList<string> words, string name) =>
        NameForms(name).Any(form => form.Length >= FoundAnywhereLength
            ? letters.Contains(form, StringComparison.Ordinal)
            : form.Length > 1 && words.Any(w => string.Equals(w, form, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// A name's letters run together, and, when it has more than one part, with the first or last as an initial: JANEDOE, JDOE,
    /// JANED. An umlaut is looked for as a plain letter and as the two letters it is often written with (MULLER, MUELLER).
    /// </summary>
    private static List<string> NameForms(string name)
    {
        var forms = new List<string>();
        foreach (var spelled in new[] { name, SpellUmlauts(name) }.Distinct(StringComparer.Ordinal))
        {
            var parts = Fold(spelled).Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries).Select(Letters).Where(p => p.Length > 0).ToList();
            if (parts.Count == 0)
                continue;
            forms.Add(string.Concat(parts));
            if (parts.Count > 1)
                forms.AddRange([parts[0][..1] + string.Concat(parts.Skip(1)), string.Concat(parts.SkipLast(1)) + parts[^1][..1]]);
        }
        return forms;
    }

    private static string SpellUmlauts(string name) =>
        string.Concat(Readable(name).Normalize(NormalizationForm.FormC).Select(c => char.ToLowerInvariant(c) switch { 'ä' => "ae", 'ö' => "oe", 'ü' => "ue", _ => c.ToString() }));

    /// <summary>A street line's number and name run together (4418LARKSPURLN), not after another digit; without a number it is no address.</summary>
    private static bool HoldsStreet(string folded, string street)
    {
        var line = LettersAndDigits(Fold(street));
        if (!line.Any(char.IsDigit) || !line.Any(char.IsLetter))
            return false;
        var code = LettersAndDigits(folded);
        for (var at = code.IndexOf(line, StringComparison.Ordinal); at >= 0; at = code.IndexOf(line, at + 1, StringComparison.Ordinal))
            if (at == 0 || !char.IsDigit(code[at - 1]) || !char.IsDigit(line[0]))
                return true;
        return false;
    }

    /// <summary>A plate, VIN or owner-applied number run together with other words (ABC1234_front.jpg); one of fewer than five characters, or of letters alone, is too common.</summary>
    private static bool HoldsVehicleNumber(string folded, string number)
    {
        var wanted = LettersAndDigits(Fold(number));
        return wanted.Length >= 5 && wanted.Any(char.IsDigit) && LettersAndDigits(folded).Contains(wanted, StringComparison.Ordinal);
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
        && new[] { "yyyyMMdd", "MMddyyyy", "ddMMyyyy", "yyMMdd", "MMddyy", "ddMMyy" }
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

    private static string LettersAndDigits(string folded) => new string(folded.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();

    private static string Letters(string folded) => new string(folded.Where(char.IsLetter).ToArray()).ToUpperInvariant();

    /// <summary>The text with what Unicode calls no character (half of a pair, U+FFFE) replaced: normalizing refuses those.</summary>
    private static string Readable(string value) =>
        string.Concat(value.EnumerateRunes().Select(r => (r.Value & 0xFFFE) == 0xFFFE || r.Value is >= 0xFDD0 and <= 0xFDEF ? "\uFFFD" : r.ToString()));

    /// <summary>The text without accents, in plain forms of its letters: Muñoz is Munoz, Đinh is Dinh, Weiß is Weiss.</summary>
    private static string Fold(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in Readable(value).Normalize(NormalizationForm.FormKD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format)
                continue;
            builder.Append(c switch
            {
                'đ' => "d", 'Đ' => "D", 'ł' => "l", 'Ł' => "L", 'ø' => "o", 'Ø' => "O", 'ı' => "i",
                'ß' => "ss", 'ẞ' => "SS", 'æ' => "ae", 'Æ' => "AE", 'œ' => "oe", 'Œ' => "OE", _ => c.ToString(),
            });
        }
        return builder.ToString();
    }
}
