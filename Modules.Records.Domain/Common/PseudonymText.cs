using System.Text;
using System.Text.RegularExpressions;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Free text as an internal print or export gives it when a victim on the record has a pseudonym in force (roadmap 1.19
/// PR 6, decision D26; Texas: Code Crim. Proc. arts. 58.103(d)(1), 58.153(c)(1), 58.253(c)(1)). Every whole-word,
/// case-insensitive occurrence of the victim's recorded names, aliases and full name becomes the term's replacement (the
/// pseudonym, or "Name withheld" where the caller may not see it) in brackets,
/// and their recorded phone numbers and street line become <see cref="Withheld"/>, found as a release copy finds them
/// (<see cref="ReleaseSpanFinder"/>). Nothing else in the text is touched: an internal copy keeps the identifiers a
/// release copy withholds. Which terms it gets is the caller's choice (the internal prints leave out a name word someone
/// else on the record carries); it cannot find a nickname, a misspelling or a description that identifies the victim.
/// </summary>
public static class PseudonymText
{
    /// <summary>What replaces a protected phone or street line, or a stretch where two victims' names overlap.</summary>
    public const string Withheld = "[Withheld]";

    public static string Substitute(string text, IReadOnlyCollection<ProtectedTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0 || terms.Count == 0)
            return text;

        var search = ReleaseSpanFinder.FoldApostrophes(text);
        var found = new List<(int Start, int End, string? Replacement)>();
        foreach (var term in terms.DistinctBy(t => (t.Text.Trim().ToUpperInvariant(), t.IsPhone, t.Replacement)))
            foreach (var pattern in ReleaseSpanFinder.TermPatterns(term))
                foreach (Match m in pattern.Matches(search))
                {
                    // A name's pattern takes a closing full stop with it; on an internal copy it is the sentence's, so it stays.
                    var end = m.Index + m.Length;
                    if (!term.IsPhone && m.Length > 1 && text[end - 1] == '.')
                        end--;
                    found.Add((m.Index, end, term.IsPhone ? null : term.Replacement));
                }
        if (found.Count == 0)
            return text;

        // Overlapping or touching finds become one, which keeps the pseudonym only when every find in it carried the same one.
        var merged = new List<(int Start, int End, string? Replacement)>();
        foreach (var span in found.OrderBy(f => f.Start).ThenByDescending(f => f.End))
        {
            if (merged.Count > 0 && span.Start <= merged[^1].End)
            {
                var last = merged[^1];
                merged[^1] = (last.Start, Math.Max(last.End, span.End),
                    last.Replacement is not null && last.Replacement == span.Replacement ? last.Replacement : null);
            }
            else
                merged.Add(span);
        }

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
}
