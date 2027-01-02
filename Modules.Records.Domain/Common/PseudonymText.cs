using System.Text;
using System.Text.RegularExpressions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Free text as an internal print, export or screen gives it when a victim on the record has a pseudonym in force (roadmap
/// 1.19 PR 6 and 1.27, decision D26; Texas: Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1), 58.253(c)(1)). Every
/// whole-word, case-insensitive occurrence of the victim's recorded names, aliases and full name becomes the term's
/// replacement (the pseudonym, or "Name withheld" where the caller may not see it) in brackets; a word of the victim's name
/// that someone else on the record carries too becomes <see cref="Withheld"/> except inside that person's full name; and
/// their recorded phone numbers, street lines (in their other written forms) and dates of birth (in figures or words)
/// become <see cref="Withheld"/>, found as a release copy finds them (<see cref="ReleaseSpanFinder"/>), as do the plate, VIN and
/// owner-applied number of a vehicle that is theirs (the owner's ruling of 23 December 2026). Nothing else in the
/// text is touched: an internal copy keeps the identifiers a release copy withholds. It cannot find a nickname, a
/// misspelling, a plural ("the Smiths"), a date with its day in words, or a description that identifies the victim.
/// </summary>
public static class PseudonymText
{
    /// <summary>What replaces a protected phone or street line, or a stretch where two victims' names overlap.</summary>
    public const string Withheld = "[Withheld]";

    /// <param name="kept">
    /// Other people's full names, as recorded: a find of a shared word or of a former name (<see cref="ProtectedTerm.CanBeAnothers"/>) inside one of
    /// them is left as written ("John Smith" stays when the victim, Mary, shares his surname).
    /// </param>
    /// <param name="leaves">Whether the find of a term from one place in the text to another is left as written.</param>
    public static string Substitute(
        string text, IReadOnlyCollection<ProtectedTerm> terms, IReadOnlyCollection<string>? kept = null, Func<ProtectedTerm, int, int, bool>? leaves = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var merged = Find(text, terms, kept, leaves);
        if (merged.Count == 0)
            return text;

        var builder = new StringBuilder(text.Length);
        var at = 0;
        foreach (var (start, end, replacement) in merged)
        {
            builder.Append(text, at, start - at);
            builder.Append(replacement is { } pseudonym ? $"[{pseudonym}]" : Withheld);
            at = end;
        }
        builder.Append(text, at, text.Length - at);
        return builder.ToString();
    }

    /// <summary>What stands in, character for character, for what <see cref="Mask"/> hides.</summary>
    public const char MaskCharacter = '\u2588';

    /// <summary>
    /// The text with every stretch <see cref="Substitute"/> would replace overwritten by <see cref="MaskCharacter"/>, one
    /// for each character, so every other character keeps its offset (roadmap 1.27: the release workbench, whose spans
    /// are offsets into the record's text, shown to a preparer who may not see the victim's name). Line breaks inside a
    /// stretch are kept.
    /// </summary>
    public static string Mask(string text, IReadOnlyCollection<ProtectedTerm> terms, IReadOnlyCollection<string>? kept = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        var merged = Find(text, terms, kept);
        if (merged.Count == 0)
            return text;
        var chars = text.ToCharArray();
        foreach (var (start, end, _) in merged)
            for (var i = start; i < end; i++)
                if (chars[i] is not ('\n' or '\r'))
                    chars[i] = MaskCharacter;
        return new string(chars);
    }

    /// <summary>The stretches to replace, in order and apart, each with its pseudonym or null for <see cref="Withheld"/>.</summary>
    private static List<(int Start, int End, string? Replacement)> Find(
        string text, IReadOnlyCollection<ProtectedTerm> terms, IReadOnlyCollection<string>? kept, Func<ProtectedTerm, int, int, bool>? leaves = null)
    {
        if (text.Length == 0 || terms.Count == 0)
            return [];

        var search = ReleaseSpanFinder.FoldApostrophes(text);
        List<(int Start, int End)>? keptSpans = null;
        if (kept is { Count: > 0 } && terms.Any(t => t.CanBeAnothers))
            keptSpans = kept.Distinct(StringComparer.OrdinalIgnoreCase)
                .SelectMany(k => ReleaseSpanFinder.ExactPattern(ReleaseSpanFinder.FoldApostrophes(k), isKept: true))
                .SelectMany(p => p.Matches(search).Select(m => (m.Index, m.Index + m.Length)))
                .ToList();

        var found = new List<(int Start, int End, string? Replacement, bool Shared)>();
        foreach (var term in terms.DistinctBy(t => (t.Text.Trim().ToUpperInvariant(), t.IsPhone, t.IsDate, t.IsVehicleNumber, t.Replacement, t.CanBeAnothers)))
            foreach (var pattern in ReleaseSpanFinder.TermPatterns(term))
                foreach (Match m in pattern.Matches(search))
                {
                    // A name's pattern takes a closing full stop with it; on an internal copy it is the sentence's, so it stays.
                    var end = m.Index + m.Length;
                    if (!term.IsPhone && m.Length > 1 && text[end - 1] == '.')
                        end--;
                    if (term.CanBeAnothers && keptSpans is not null && keptSpans.Any(k => k.Start <= m.Index && end <= k.End))
                        continue;
                    if (leaves?.Invoke(term, m.Index, end) == true)
                        continue;
                    found.Add((m.Index, end, term.IsPhone || term.CanBeAnothers ? null : term.Replacement, term.CanBeAnothers));
                }
        if (found.Count == 0)
            return [];

        // Overlapping or touching finds become one, which keeps the pseudonym only when every find in it carried the same
        // one. A shared word inside a find of the victim's full name ("Smith" in "Mary Smith") is part of it, not a
        // reason to withhold the whole name; nor is a surname they had that is a part of the one they have.
        var merged = new List<(int Start, int End, string? Replacement)>();
        // Of two finds of one stretch, the shared one comes first, so the stretch is withheld rather than given a pseudonym.
        foreach (var span in found.OrderBy(f => f.Start).ThenByDescending(f => f.End).ThenByDescending(f => f.Shared))
        {
            if (merged.Count > 0 && span.Start <= merged[^1].End)
            {
                var last = merged[^1];
                if (span.Shared && span.End <= last.End)
                    continue;
                merged[^1] = (last.Start, Math.Max(last.End, span.End),
                    last.Replacement is not null && last.Replacement == span.Replacement ? last.Replacement : null);
            }
            else
                merged.Add((span.Start, span.End, span.Replacement));
        }
        return merged;
    }
}
