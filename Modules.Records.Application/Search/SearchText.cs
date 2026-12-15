namespace Modules.Records.Application.Search;

/// <summary>
/// How a search word becomes a <c>LIKE</c> pattern (roadmap 1.14, decision D10). Display text is compared as
/// <c>lower(column) LIKE pattern</c> with the word lower-cased here; a stored normal form (a match key, plate, VIN or
/// serial) is compared with the word already in that normal form, so it is escaped but not lower-cased. Either way the
/// pattern is passed to <c>EF.Functions.Like</c> with <see cref="Escape"/>, so a <c>%</c>, <c>_</c> or <c>\</c> typed
/// in a word matches only itself.
/// </summary>
/// <remarks>
/// <see cref="Lower"/> folds every letter, not only A to Z, as PostgreSQL's <c>lower()</c> does under the ICU
/// collation production uses (<c>.claude/skills/production-operations/references/postgresql.md</c>, "Case and
/// sorting"), but for two cases where ICU looks at more than the letter: a capital sigma ending a word, which
/// <c>lower()</c> makes a final sigma and this a plain one, and a capital I with a dot, which <c>lower()</c> makes an i
/// and a combining dot and this leaves as it is. So a word holding either letter does not find a stored name that
/// holds it in capitals, unless the sigma is typed as a final sigma (ς) or the word leaves the dotted I out. SQLite,
/// the tests' database, folds A to Z only, so a non-ASCII letter's match is proven on PostgreSQL.
/// The PostgreSQL indexes that serve these patterns are the trigram ones of D11 (migration <c>AddSearchIndexes</c>).
/// </remarks>
public static class SearchText
{
    /// <summary>The escape character every pattern built here uses: pass it as <c>EF.Functions.Like</c>'s third argument.</summary>
    public const string Escape = "\\";

    /// <summary>The word lower-cased as <c>lower()</c> does it on PostgreSQL: every letter, by invariant rules (see remarks).</summary>
    public static string Lower(string value) => value.ToLowerInvariant();

    /// <summary>
    /// The text with <c>LIKE</c>'s two wildcards and the escape character escaped, so it matches only itself.
    /// PostgreSQL and SQLite have no other wildcard.
    /// </summary>
    public static string EscapeLike(string value) =>
        value.Replace(Escape, Escape + Escape, StringComparison.Ordinal)
             .Replace("%", Escape + "%", StringComparison.Ordinal)
             .Replace("_", Escape + "_", StringComparison.Ordinal);

    /// <summary>For display text: <c>lower(column)</c> contains the word, ignoring case.</summary>
    public static string ContainsLowered(string word) => Contains(Lower(word));

    /// <summary>For display text: <c>lower(column)</c> starts with the word, ignoring case.</summary>
    public static string StartsWithLowered(string word) => StartsWith(Lower(word));

    /// <summary>For a stored normal form: the column contains the value, which the caller has already normalised.</summary>
    public static string Contains(string normalized) => "%" + EscapeLike(normalized) + "%";

    /// <summary>For a stored normal form: the column starts with the value, which the caller has already normalised.</summary>
    public static string StartsWith(string normalized) => EscapeLike(normalized) + "%";
}
