using System.Globalization;
using System.Text.RegularExpressions;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Charges.Queries.SearchCharges;

/// <summary>
/// One row of the catalog, as light as ranking needs it. <paramref name="OtherText"/> is what a word may also be found in
/// (the NIBRS code and its candidates, the level, the crime-against group): rows are found by it and never ordered by it, so
/// the order cannot steer a state report.
/// </summary>
internal sealed record ChargeRankRow(
    Guid Id, string Name, string? StatuteCode, string? StatuteCitation, string? StateCode, string OtherText)
{
    public bool CitesStatute => ChargeStatutes.Cites(StatuteCode, StatuteCitation);
    public string Key => ChargeKey.Of(StateCode, StatuteCode, StatuteCitation, Name);
}

/// <summary>What the order is worked out from, besides the rows: the state's list, and the agency's own.</summary>
/// <param name="Shorthands">Every shorthand in force, by <see cref="ChargeShorthand.Normalize"/>: the supplied ones the agency left on, and its own.</param>
/// <param name="MovedUp">The charges the agency moved up, by <see cref="ChargeKey"/>, with their place from 1.</param>
/// <param name="UseSteps">The agency's own use, by <see cref="ChargeKey"/>: a step from 1 for a charge used enough (<see cref="ChargeUse.Step"/>).</param>
internal sealed record ChargeRankContext(
    ChargeSearchProfile Profile,
    IReadOnlyDictionary<string, IReadOnlyList<ChargeTarget>> Shorthands,
    IReadOnlyDictionary<string, int> MovedUp,
    IReadOnlyDictionary<string, int> UseSteps)
{
    public static ChargeRankContext Empty { get; } = new(
        ChargeSearchProfile.None,
        new Dictionary<string, IReadOnlyList<ChargeTarget>>(),
        new Dictionary<string, int>(),
        new Dictionary<string, int>());

    /// <summary>
    /// The shorthands in force: the state's, then the agency's lines over them. A line with the same words replaces the
    /// supplied one; a line switched off takes its words out.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<ChargeTarget>> InForce(
        ChargeSearchProfile profile, IEnumerable<ChargeSearchEntry> agencyShorthands)
    {
        var all = profile.Shorthands.ToDictionary(s => ChargeShorthand.Normalize(s.Words), s => s.Finds, StringComparer.Ordinal);
        foreach (var entry in agencyShorthands.Where(e => e.Kind == ChargeSearchEntryKind.Shorthand))
        {
            var finds = entry.FindList;
            if (entry.IsEnabled && finds.Count > 0)
                all[entry.Key] = finds;
            else
                all.Remove(entry.Key);
        }
        return all;
    }
}

/// <summary>A row of the answer, in order, with what the search adds to it.</summary>
/// <param name="ReadableName">A name easier to read than the state's literal, where the state's list gives one.</param>
/// <param name="SuggestedForValue">The value typed, on the row that grades it by value alone.</param>
/// <param name="NotForValue">The value typed, on a row graded by value where no row offered is for that value.</param>
/// <param name="GradedByValue">The row is one step of a ladder by value.</param>
internal sealed record RankedCharge(Guid Id, string? ReadableName, decimal? SuggestedForValue, decimal? NotForValue, bool GradedByValue);

/// <summary>
/// The order a picker lists charges in (post-MVP item 11, <c>Documents/specs/charge-search.md</c>, "Order"): pure, over the
/// agency's catalog already filtered by state, active, citation-eligible and offense date, so nothing here can offer a row
/// those filters refused. In steps: a statute's section or a state code typed exactly; what a shorthand finds; rows whose
/// name has every word at the start of a word; the rest. Within a step the agency's order (its own use, then the charges it
/// moved up, then the state's starting order), then rows that cite a statute, then the name. A term is literal text and case
/// is ignored. No count leaves this class: a step of use only places a row.
/// </summary>
internal static partial class ChargeRanking
{
    private const int Exact = 1, Shorthand = 2, NameStart = 3, Rest = 4;
    private const int None = int.MaxValue;

    public static IReadOnlyList<RankedCharge> Rank(
        string? term, IReadOnlyList<ChargeRankRow> rows, ChargeRankContext context, int maxResults, int noStatuteReserve)
    {
        var search = new Search(rows, context);
        var hits = search.Find((term ?? string.Empty).Trim());
        var ordered = hits.Values.OrderBy(h => h, search).ToList();
        return Capped(ordered, maxResults, noStatuteReserve)
            .Select(h => new RankedCharge(h.Row.Id, search.ReadableName(h.Row), h.SuggestedFor, h.NotFor, search.IsGraded(h.Row)))
            .ToList();
    }

    /// <summary>
    /// The first <paramref name="maxResults"/>, with up to <paramref name="noStatuteReserve"/> places kept for rows that cite
    /// no statute when more rows that cite one match: a broad word such as "theft" finds more rows with a statute than the
    /// answer holds, and the rows without one include the only Class C codes of the state's list.
    /// </summary>
    private static IEnumerable<Hit> Capped(List<Hit> ordered, int maxResults, int noStatuteReserve)
    {
        if (ordered.Count <= maxResults)
            return ordered;

        var cited = ordered.Count(h => h.Row.CitesStatute);
        var keepNotCited = Math.Min(ordered.Count - cited, maxResults - Math.Min(cited, maxResults - noStatuteReserve));
        var keepCited = maxResults - keepNotCited;
        var kept = new List<Hit>(maxResults);
        foreach (var hit in ordered)
        {
            if (hit.Row.CitesStatute ? keepCited-- > 0 : keepNotCited-- > 0)
                kept.Add(hit);
        }
        return kept;
    }

    private sealed class Hit(ChargeRankRow row, int step, int targetOrder)
    {
        public ChargeRankRow Row { get; } = row;
        public int Step { get; } = step;
        public int TargetOrder { get; } = targetOrder;

        /// <summary>The row of the grade a typed value is in: listed before every other.</summary>
        public bool IsGradeTyped { get; set; }

        /// <summary>The value typed, on that row; null for "under $750", which names no value.</summary>
        public decimal? SuggestedFor { get; set; }

        /// <summary>The value typed, on a row of another grade where no row offered is for it: a citation takes Class C alone.</summary>
        public decimal? NotFor { get; set; }
    }

    private sealed class Search(IReadOnlyList<ChargeRankRow> rows, ChargeRankContext context) : IComparer<Hit>
    {
        private readonly ChargeSearchProfile _profile = context.Profile;
        private readonly Dictionary<Guid, int> _supplied = [];

        public string? ReadableName(ChargeRankRow row) =>
            row.StateCode is { Length: > 0 } code ? _profile.ReadableNames.GetValueOrDefault(code) : null;

        public bool IsGraded(ChargeRankRow row) =>
            _profile.Ladders.Any(l => IsOn(l, row));

        private static bool IsOn(ChargeValueLadder ladder, ChargeRankRow row) =>
            ladder.Steps.Any(s => IsRowOf(s, row) || (s.Else is { } other && Fits(other, row)));

        private static bool IsRowOf(ChargeValueStep step, ChargeRankRow row) =>
            step.Holds(row.StateCode, row.StatuteCode, row.StatuteCitation);

        public Dictionary<Guid, Hit> Find(string typed)
        {
            var hits = new Dictionary<Guid, Hit>();
            if (typed.Length == 0)
            {
                foreach (var row in rows)
                    hits[row.Id] = new Hit(row, Rest, None);
                return hits;
            }

            var words = Words(typed);

            // The whole term as a shorthand, before anything else reads it: "911" is one, and so may be whatever an agency made.
            if (context.Shorthands.TryGetValue(ChargeShorthand.Normalize(typed), out var whole))
            {
                AddTargets(hits, whole, rows);
                AddWordMatches(hits, words);
                return hits;
            }

            // A state code typed in full.
            if (words.Count == 1 && rows.Any(r => SameText(r.StateCode, typed)))
            {
                foreach (var row in rows.Where(r => SameText(r.StateCode, typed)))
                    Add(hits, new Hit(row, Exact, 0));
                AddWordMatches(hits, words);
                return hits;
            }

            // A statute: its rows alone, as before.
            if (StatuteRows(typed) is { Count: > 0 } statute)
            {
                foreach (var (row, order) in statute)
                    Add(hits, new Hit(row, Exact, order));
                return hits;
            }

            // "theft 450" or "theft under 750": the words without the number, and the row that grades that value first. A
            // number that grades nothing found (no ladder among the rows), or that is the section or the state code of a row
            // found ("theft 31.03"), was a word after all, and is searched as one.
            if (Value(words) is { } value)
            {
                AddShorthandAndWords(hits, value.Others);
                if (!(value.MayBeCode && hits.Values.Any(h => IsCodeOf(h.Row, value.Typed))) && Suggest(hits, value))
                    return hits;
                hits.Clear();
            }

            AddShorthandAndWords(hits, words);
            return hits;
        }

        /// <summary>A step first, then the agency's order, then rows that cite a statute, then the name. The same on every database.</summary>
        public int Compare(Hit? x, Hit? y)
        {
            var (a, b) = (x!, y!);
            int c;
            if ((c = b.IsGradeTyped.CompareTo(a.IsGradeTyped)) != 0) return c;
            if ((c = a.Step.CompareTo(b.Step)) != 0) return c;
            if ((c = UseStep(b.Row).CompareTo(UseStep(a.Row))) != 0) return c;
            if ((c = MovedUpPlace(a.Row).CompareTo(MovedUpPlace(b.Row))) != 0) return c;
            if ((c = a.TargetOrder.CompareTo(b.TargetOrder)) != 0) return c;
            if ((c = SuppliedPlace(a.Row).CompareTo(SuppliedPlace(b.Row))) != 0) return c;
            if ((c = _profile.IsListedLater(a.Row.Name).CompareTo(_profile.IsListedLater(b.Row.Name))) != 0) return c;
            if ((c = b.Row.CitesStatute.CompareTo(a.Row.CitesStatute)) != 0) return c;
            if ((c = StringComparer.OrdinalIgnoreCase.Compare(a.Row.Name, b.Row.Name)) != 0) return c;
            if ((c = StringComparer.Ordinal.Compare(a.Row.Name, b.Row.Name)) != 0) return c;
            if ((c = StringComparer.Ordinal.Compare(a.Row.StateCode, b.Row.StateCode)) != 0) return c;
            return a.Row.Id.CompareTo(b.Row.Id);
        }

        private int UseStep(ChargeRankRow row) => context.UseSteps.GetValueOrDefault(row.Key);

        private int MovedUpPlace(ChargeRankRow row) => context.MovedUp.TryGetValue(row.Key, out var place) ? place : None;

        /// <summary>The row's place in the state's starting order: the first common charge it is, a section's own row before its parts.</summary>
        private int SuppliedPlace(ChargeRankRow row)
        {
            if (_supplied.TryGetValue(row.Id, out var known))
                return known;
            var place = None;
            for (var i = 0; i < _profile.CommonCharges.Count && place == None; i++)
            {
                if (_profile.CommonCharges[i].Fit(row.StateCode, row.StatuteCode, row.StatuteCitation) is { } fit)
                    place = i * 2 + fit;
            }
            return _supplied[row.Id] = place;
        }

        private static bool Fits(ChargeTarget target, ChargeRankRow row) =>
            target.Matches(row.StateCode, row.StatuteCode, row.StatuteCitation);

        private static void Add(Dictionary<Guid, Hit> hits, Hit hit)
        {
            // The first step a row reached is its best: the steps are tried in order.
            if (!hits.TryGetValue(hit.Row.Id, out var known)
                || hit.Step < known.Step || (hit.Step == known.Step && hit.TargetOrder < known.TargetOrder))
                hits[hit.Row.Id] = hit;
        }

        private static void AddTargets(Dictionary<Guid, Hit> hits, IReadOnlyList<ChargeTarget> targets, IEnumerable<ChargeRankRow> among)
        {
            foreach (var row in among)
            {
                for (var i = 0; i < targets.Count; i++)
                {
                    if (targets[i].Fit(row.StateCode, row.StatuteCode, row.StatuteCitation) is { } fit)
                    {
                        Add(hits, new Hit(row, Shorthand, i * 2 + fit));
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// The longest run of words from the start that is a shorthand, the later words narrowing what it finds ("BMV rail"):
        /// a narrowing that leaves nothing is no shorthand. Then the ordinary matches of every word, which shorthand never hides.
        /// </summary>
        private void AddShorthandAndWords(Dictionary<Guid, Hit> hits, IReadOnlyList<string> words)
        {
            for (var count = words.Count; count >= 1; count--)
            {
                if (!context.Shorthands.TryGetValue(ChargeShorthand.Normalize(string.Join(' ', words.Take(count))), out var targets))
                    continue;
                var later = words.Skip(count).Select(Lower).ToList();
                var narrowed = rows.Where(r => later.All(w => Text(r).Contains(w, StringComparison.Ordinal))).ToList();
                var before = hits.Count;
                AddTargets(hits, targets, narrowed);
                if (hits.Count > before)
                    break;
            }
            AddWordMatches(hits, words);
        }

        private void AddWordMatches(Dictionary<Guid, Hit> hits, IReadOnlyList<string> words)
        {
            var lowered = words.Select(Lower).ToList();
            foreach (var row in rows)
            {
                var text = Text(row);
                if (!lowered.All(w => text.Contains(w, StringComparison.Ordinal)))
                    continue;
                var names = Names(row);
                Add(hits, new Hit(row, lowered.All(w => StartsAWord(names, w)) ? NameStart : Rest, None));
            }
        }

        /// <summary>
        /// Puts the row that grades <paramref name="value"/> first on each ladder found, and marks it with the value; false when
        /// no ladder was found. A step with no row of its own in the catalog is the state list's general one, where it has one.
        /// Where nothing offered is for the value (a citation takes Class C alone), the rows of the other grades stay listed and
        /// say so: the officer finds the charge, and it is not taken for the value's. "Under $750" names no value, so it marks none.
        /// </summary>
        private bool Suggest(Dictionary<Guid, Hit> hits, TypedValue value)
        {
            var graded = false;
            foreach (var ladder in _profile.Ladders)
            {
                if (!hits.Values.Any(h => IsOn(ladder, h.Row)))
                    continue;
                graded = true;
                if ((value.IsUnder ? ladder.StepUnder(value.Amount) : ladder.StepFor(value.Amount)) is not { } step)
                    continue;

                var typed = rows.Where(r => IsRowOf(step, r)).ToList();
                if (typed.Count == 0 && step.Else is { } general)
                    typed = rows.Where(r => Fits(general, r)).ToList();
                foreach (var row in typed)
                {
                    // Its name may hold none of the words: "DAMAGE PROPERTY CLASS C" is what "criminal mischief 50" is.
                    Add(hits, new Hit(row, Rest, None));
                    hits[row.Id].IsGradeTyped = true;
                    hits[row.Id].SuggestedFor = value.IsUnder ? null : value.Amount;
                }

                if (typed.Count == 0 && !value.IsUnder)
                {
                    foreach (var hit in hits.Values.Where(h => IsOn(ladder, h.Row)))
                        hit.NotFor = value.Amount;
                }
            }
            return graded;
        }

        private static bool IsCodeOf(ChargeRankRow row, string typed) =>
            SameText(row.StateCode, typed) || (row.CitesStatute && ChargeTarget.SectionFit(typed, row.StatuteCitation) is not null);

        /// <summary>
        /// The rows of a statute typed as "PC 31.03", "31.03", "31.03(e)" or "Sec. 31.03": those that cite the section or a
        /// part of it, never 31.035, then those a section leads to (Texas: TRC 545.352 to 545.351). When none does and a code
        /// was typed, the rows whose section starts as typed, so "PC 31.0" still lists the 31.0x sections. A code that finds
        /// nothing is tried as the state's other spelling of it (Texas: TC as TRC).
        /// </summary>
        private List<(ChargeRankRow Row, int Order)>? StatuteRows(string typed)
        {
            string? code = null;
            string section;
            typed = SpaceBeforePart().Replace(typed, string.Empty);
            if (BareSection().Match(typed) is { Success: true } bare)
                section = bare.Groups["section"].Value;
            else if (CodeAndSection().Match(typed) is { Success: true } both)
                (code, section) = (both.Groups["code"].Value.ToUpperInvariant(), both.Groups["section"].Value);
            else
                return null;

            IReadOnlyList<string?> codes = code is null
                ? [null]
                : _profile.StatuteCodeFallbacks.TryGetValue(code, out var other) ? [code, other] : [code];

            foreach (var tried in codes)
            {
                var found = new List<(ChargeRankRow, int)>();
                foreach (var row in rows.Where(r => r.CitesStatute && (tried is null || SameText(r.StatuteCode, tried))))
                {
                    if (ChargeTarget.SectionFit(section, row.StatuteCitation) is { } fit)
                        found.Add((row, fit));
                    else if (_profile.SectionAliases.FirstOrDefault(a => SameText(a.StatuteCode, row.StatuteCode)
                                 && ChargeTarget.SectionFit(a.Section, section) is not null
                                 && ChargeTarget.SectionFit(a.LeadsTo, row.StatuteCitation) is not null) is not null)
                        found.Add((row, 2));
                }
                if (found.Count > 0)
                    return found;
            }

            foreach (var tried in codes.Where(c => c is not null))
            {
                var found = rows
                    .Where(r => SameText(r.StatuteCode, tried)
                                && ChargeTarget.Compact(r.StatuteCitation).StartsWith(section, StringComparison.OrdinalIgnoreCase))
                    .Select(r => (r, 3))
                    .ToList();
                if (found.Count > 0)
                    return found;
            }

            return null;
        }

        private string Text(ChargeRankRow row) =>
            Lower(string.Join('\n', row.Name, ReadableName(row), row.StatuteCitation, row.StateCode, row.OtherText));

        private string Names(ChargeRankRow row) => Lower(string.Join('\n', row.Name, ReadableName(row)));
    }

    /// <summary>Whether <paramref name="word"/> is found in <paramref name="names"/> where a word begins.</summary>
    private static bool StartsAWord(string names, string word)
    {
        for (var at = names.IndexOf(word, StringComparison.Ordinal); at >= 0; at = names.IndexOf(word, at + 1, StringComparison.Ordinal))
        {
            if (at == 0 || !char.IsLetterOrDigit(names[at - 1]))
                return true;
        }
        return false;
    }

    /// <summary>A value among the words typed.</summary>
    /// <param name="Others">The words without the value, and without the "under" that came before it.</param>
    /// <param name="IsUnder">Less than the amount was typed ("under $750"), not the amount.</param>
    /// <param name="Typed">The word as typed.</param>
    private sealed record TypedValue(IReadOnlyList<string> Others, decimal Amount, bool IsUnder, string Typed)
    {
        /// <summary>Without a dollar sign the number may be a section ("31.03") or a state code instead.</summary>
        public bool MayBeCode => !Typed.Contains('$');
    }

    /// <summary>
    /// The value, when one of several words is one: the last word as a number ("450", "1,200", "450.00"), or any word with a
    /// dollar sign. "Under", "below", "less than" or "&lt;" before it makes it the end of a grade: "Theft Under $100" is the
    /// charge for less than $100, not for $100. A number alone is not a value: there is nothing to grade.
    /// </summary>
    private static TypedValue? Value(IReadOnlyList<string> words)
    {
        for (var i = words.Count - 1; i >= 0; i--)
        {
            var match = Amount().Match(words[i]);
            if (!match.Success || (i != words.Count - 1 && !words[i].Contains('$')))
                continue;
            if (!decimal.TryParse(match.Groups["number"].Value.Replace(",", string.Empty), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var amount))
                continue;

            bool Is(int at, params string[] any) => at >= 0 && any.Contains(words[at], StringComparer.OrdinalIgnoreCase);
            var saidBefore = Is(i - 1, "under", "below", "<") ? 1 : Is(i - 1, "than") && Is(i - 2, "less") ? 2 : 0;
            var others = words.Where((_, at) => at < i - saidBefore || at > i).ToList();
            return others.Count == 0 ? null : new TypedValue(others, amount, saidBefore > 0 || match.Groups["under"].Success, words[i]);
        }
        return null;
    }

    private static IReadOnlyList<string> Words(string typed) =>
        typed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string Lower(string value) => value.ToLowerInvariant();

    private static bool SameText(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"^(?:sec(?:tion|\.)?\s*|§\s*)?(?<section>\d+[A-Za-z]?\.\d[\w().\-]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareSection();

    [GeneratedRegex(@"^(?<code>[A-Za-z]{2,4})\s+(?:sec(?:tion|\.)?\s*|§\s*)?(?<section>\d+[A-Za-z]?\.[\w().\-]*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CodeAndSection();

    /// <summary>The space the DPS list writes before some parts of a section, and an officer may: "42.06 (b)".</summary>
    [GeneratedRegex(@"(?<=[\w)])\s+(?=\()", RegexOptions.CultureInvariant)]
    private static partial Regex SpaceBeforePart();

    [GeneratedRegex(@"^(?<under><)?\$?(?<number>(?:\d{1,3}(?:,\d{3})+|\d{1,12})(?:\.\d{1,2})?)$", RegexOptions.CultureInvariant)]
    private static partial Regex Amount();
}
