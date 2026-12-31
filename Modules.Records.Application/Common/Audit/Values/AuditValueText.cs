using Modules.Records.Application.Abstractions.Audit;

namespace Modules.Records.Application.Common.Audit.Values;

/// <param name="Old">The old text, or the part of it that changed.</param>
/// <param name="New">The new text, or the part of it that changed.</param>
/// <param name="OldLength">How long the whole old text was, when only a part is kept.</param>
/// <param name="NewLength">How long the whole new text is, when only a part is kept.</param>
/// <param name="Cut">The part that changed was itself too long to keep whole.</param>
public sealed record AuditTextChange(string? Old, string? New, int? OldLength = null, int? NewLength = null, bool Cut = false);

/// <summary>
/// What the audit log keeps of a changed text: both texts whole when they are short, and otherwise the part that changed with a few words around it, so that
/// one word corrected in a long narrative does not copy the narrative twice.
/// </summary>
public static class AuditValueText
{
    /// <summary>A text no longer than this is kept whole.</summary>
    public const int WholeLength = 500;

    /// <summary>How much of a part that changed is kept, old and new each: some four typed pages.</summary>
    public const int MaxLength = 10_000;

    /// <summary>How much of the unchanged text is kept on each side of the part that changed.</summary>
    private const int Around = 60;

    /// <summary>
    /// The change from <paramref name="before"/> to <paramref name="after"/>, or null when the two read alike once a person's numbers in them are replaced
    /// by their tokens. The whole texts are scrubbed before they are compared, so that a cut never leaves half a number that no longer looks like one.
    /// </summary>
    public static AuditTextChange? Of(string? before, string? after, IAuditIdentifierTokenizer tokenizer)
    {
        var old = before is null ? null : AuditCriteria.ScrubFreeText(before, tokenizer);
        var now = after is null ? null : AuditCriteria.ScrubFreeText(after, tokenizer);
        if (string.Equals(old, now, StringComparison.Ordinal))
            return null;
        if ((old?.Length ?? 0) <= WholeLength && (now?.Length ?? 0) <= WholeLength)
            return new(old, now);
        if (string.IsNullOrEmpty(old) || string.IsNullOrEmpty(now))
        {
            var given = (old ?? "") + (now ?? "");
            var kept = Cut(given, out var cut);
            return cut
                ? new(string.IsNullOrEmpty(old) ? old : kept, string.IsNullOrEmpty(now) ? now : kept, old?.Length, now?.Length, Cut: true)
                : new(old, now);
        }

        var shorter = Math.Min(old.Length, now.Length);
        var start = 0;
        while (start < shorter && old[start] == now[start])
            start++;
        var end = 0;
        while (end < shorter - start && old[old.Length - 1 - end] == now[now.Length - 1 - end])
            end++;

        // Out to the nearest break beyond the words around, so that no word, and no token, is kept in part.
        var from = Math.Max(0, start - Around);
        while (from > 0 && !IsBreak(old[from - 1]))
            from--;
        var tail = Math.Max(0, end - Around);
        while (tail > 0 && !IsBreak(old[old.Length - tail]))
            tail--;

        var oldPart = Cut(old[from..(old.Length - tail)], out var oldCut);
        var newPart = Cut(now[from..(now.Length - tail)], out var newCut);
        return new(oldPart, newPart, old.Length, now.Length, oldCut || newCut);
    }

    private static bool IsBreak(char c) => char.IsWhiteSpace(c) || c is ',' or ';' or '"';

    private static string Cut(string text, out bool cut)
    {
        cut = text.Length > MaxLength;
        if (!cut)
            return text;
        var kept = AuditCriteria.CutBeforeToken(text, MaxLength);
        return char.IsHighSurrogate(kept[^1]) ? kept[..^1] : kept;
    }
}
