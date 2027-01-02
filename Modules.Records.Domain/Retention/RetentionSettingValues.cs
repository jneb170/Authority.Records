using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.Retention;

/// <summary>
/// Values for <see cref="ConfigurationKeys.RetentionOffenseBands"/> (roadmap 1.20R, D4): the band of each NIBRS offense code, as
/// <c>D=13B 13C,E=23C</c>, or <c>None</c>. An incident's offense has a code and no level, so without a band every incident would be in the
/// gravest. A code in no band is.
/// </summary>
public static class RetentionOffenseBands
{
    public const string None = "None";

    /// <summary>Every code. An incident takes no Group B one today (error 264), but one that came with it is graded by it all the same.</summary>
    private static readonly IReadOnlyList<string> Codes = [.. NibrsOffenses.All.Select(o => o.Code).Order(StringComparer.Ordinal)];

    /// <summary>The stored form: the bands from the gravest, each with its codes in order; none for a code in no band.</summary>
    public static string Write(IReadOnlyDictionary<string, RetentionBand> bands)
    {
        var text = string.Join(",", bands.GroupBy(b => b.Value).OrderBy(g => g.Key)
            .Select(g => $"{g.Key}={string.Join(' ', g.Select(b => b.Key).Order(StringComparer.Ordinal))}"));
        return text.Length == 0 ? None : text;
    }

    /// <summary>Reads <c>Band=codes</c> pairs in any order and letter case; a code is in one band.</summary>
    public static bool TryParse(string? value, out IReadOnlyDictionary<string, RetentionBand> bands, out string? error)
    {
        var parsed = new Dictionary<string, RetentionBand>(StringComparer.Ordinal);
        bands = new Dictionary<string, RetentionBand>(StringComparer.Ordinal);
        error = null;
        var parts = (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 1 && string.Equals(parts[0], None, StringComparison.OrdinalIgnoreCase))
            return true;
        if (parts.Length == 0)
        {
            error = $"give Band=codes pairs separated by commas, for example D=13B 13C, or {None}.";
            return false;
        }
        foreach (var part in parts)
        {
            var equals = part.IndexOf('=');
            if (equals < 0 || RetentionBands.Find(part[..equals]) is not { } band || band == RetentionBand.N)
            {
                error = $"'{part}' does not name a band. Write Band=codes, where the band is one of {string.Join(", ", RetentionBands.OfOffenses)}.";
                return false;
            }
            var codes = part[(equals + 1)..].Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (codes.Length == 0)
            {
                error = $"{band} has no offense code.";
                return false;
            }
            foreach (var typed in codes)
            {
                if (Codes.FirstOrDefault(c => string.Equals(c, typed, StringComparison.OrdinalIgnoreCase)) is not { } code)
                {
                    error = $"'{typed}' is not a NIBRS offense code.";
                    return false;
                }
                if (!parsed.TryAdd(code, band))
                {
                    error = $"{code} is in two bands.";
                    return false;
                }
            }
        }
        bands = parsed;
        return true;
    }

    /// <summary>The agency's bands. None, which puts every offense in the gravest, when the value is unset or cannot be read.</summary>
    public static IReadOnlyDictionary<string, RetentionBand> FromSetting(string? value)
    {
        TryParse(value, out var bands, out _);
        return bands;
    }

    /// <summary>The band of <paramref name="code"/>: the gravest for one no table sorts.</summary>
    public static RetentionBand Of(IReadOnlyDictionary<string, RetentionBand> bands, string? code) =>
        code is not null && bands.TryGetValue(code, out var band) ? band : RetentionBand.A;

    /// <summary>
    /// The agency's bands with a state's: a code the state's table leaves out has the agency's, one it sorts is never in a lesser band than
    /// the state's, and one the agency left out has the state's.
    /// </summary>
    public static IReadOnlyDictionary<string, RetentionBand> AtLeast(
        IReadOnlyDictionary<string, RetentionBand> agency, IReadOnlyDictionary<string, RetentionBand> state) =>
        agency.Keys.Union(state.Keys, StringComparer.Ordinal).ToDictionary(c => c,
            c => !state.TryGetValue(c, out var least) ? agency[c] : agency.TryGetValue(c, out var own) && own < least ? own : least,
            StringComparer.Ordinal);

    /// <summary>The codes <paramref name="agency"/> has in a lesser band than the state's table, for a refusal.</summary>
    public static IReadOnlyList<string> Under(
        IReadOnlyDictionary<string, RetentionBand> agency, IReadOnlyDictionary<string, RetentionBand> state) =>
        [.. agency.Where(b => state.TryGetValue(b.Key, out var least) && b.Value > least).Select(b => b.Key).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The bands while a change waits (D6): each code in the graver of its two bands, a code in no band being in the gravest. The same as
    /// <paramref name="to"/> where no code moves to a lesser band.
    /// </summary>
    public static IReadOnlyDictionary<string, RetentionBand> WhileLooseningWaits(
        IReadOnlyDictionary<string, RetentionBand> from, IReadOnlyDictionary<string, RetentionBand> to) =>
        to.Where(b => from.ContainsKey(b.Key) || b.Value == RetentionBand.A)
            .ToDictionary(b => b.Key, b => (RetentionBand)Math.Min((int)b.Value, (int)Of(from, b.Key)), StringComparer.Ordinal);
}

/// <summary>Values for <see cref="ConfigurationKeys.RetentionApproval"/>.</summary>
public static class RetentionApprovals
{
    public const string AnotherUser = "AnotherUser";
    public const string SameUserMayApprove = "SameUserMayApprove";

    public static readonly IReadOnlyList<string> All = [AnotherUser, SameUserMayApprove];
}
