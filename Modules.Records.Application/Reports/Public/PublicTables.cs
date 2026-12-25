using System.Globalization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Domain.Common;

namespace Modules.Records.Application.Reports.Public;

/// <summary>One table of the fixed catalogue of public statistics (D41): its shape, its unit, the periods it is issued for, and what it reads.</summary>
/// <param name="Reads">The read permissions it needs (D37): with any of their modules off, the table is not offered.</param>
/// <param name="Demographic">A table of one person demographic, agency-wide, for a calendar year only (D43): every figure is under the small-number rules.</param>
/// <param name="Counting">"How this is counted", printed on every issue.</param>
public sealed record PublicTableDefinition(
    string Key, string Title, string Unit, string RowHeading, IReadOnlyList<string> Periods, IReadOnlyList<string> Reads,
    bool Demographic, string Counting);

/// <summary>
/// The fixed catalogue of public statistics (roadmap 1.21, D41): tables of a fixed shape, issued only for a complete
/// calendar period, never an arbitrary report, so two issued tables cannot be subtracted to recover a suppressed cell.
/// Fields are public-safe only (D23), never an officer. A table is added by a PR, with its test.
/// </summary>
public static class PublicTables
{
    public const string OffensesByMonth = "offenses-by-month";
    public const string OffensesByArea = "offenses-by-area";
    public const string ArrestsByMonth = "arrests-by-month";
    public const string ClearancesByCategory = "clearances-by-category";
    public const string VictimsBySex = "victims-by-sex";
    public const string VictimsByRace = "victims-by-race";
    public const string VictimsByEthnicity = "victims-by-ethnicity";
    public const string VictimsByAge = "victims-by-age";
    public const string ArrestsBySex = "arrests-by-sex";
    public const string ArrestsByRace = "arrests-by-race";
    public const string ArrestsByEthnicity = "arrests-by-ethnicity";
    public const string ArrestsByAge = "arrests-by-age";

    private static readonly IReadOnlyList<string> AnyPeriod = [PublicOutputs.Month, PublicOutputs.Quarter, PublicOutputs.Year];
    private static readonly IReadOnlyList<string> YearOnly = [PublicOutputs.Year];
    private static readonly IReadOnlyList<string> IncidentReads = [Permissions.IncidentRead];
    private static readonly IReadOnlyList<string> ArrestReads = [Permissions.ArrestRead, Permissions.CitationRead];

    private const string OffenseCounting =
        "Offenses: each NIBRS Group A offense on a report that has passed review and is neither voided nor removed, counted once " +
        "per offense (an incident with a burglary and an assault counts in both), by the month it occurred (the month it was " +
        "reported where the date it occurred is not known). Unfounded offenses are not counted. Violent crime is murder and " +
        "nonnegligent manslaughter, rape, sodomy, sexual assault with an object, robbery and aggravated assault; property crime is " +
        "burglary, larceny-theft, motor vehicle theft and arson.";

    /// <summary>What <see cref="AreaCounting"/> says an area is, which an agency's own layer takes the place of (<see cref="CountingBy"/>).</summary>
    private const string AreaIsTheZip = "The area is the ZIP code of the report's location.";

    private const string AreaCounting =
        "Incidents shown by place: each report that has passed review, is neither voided nor removed, and that the media blotter " +
        "shows in full with a place (its hundred block, or its area), by the month it occurred (the month it was reported where the " +
        "date it occurred is not known). A report counts once in each category of its NIBRS Group A offenses that are not unfounded, " +
        "and once in the total. " + AreaIsTheZip + " Reports the blotter leaves out, reduces to the " +
        "kind of crime or prints without a place are not counted here: among them every report with a sexual, family violence, " +
        "hate crime or child-victim offense, which are counted only for the whole agency. So these figures are not the agency's " +
        "offense counts: the table of offenses by category and month gives those, as the agency submits them to NIBRS. Violent " +
        "crime is murder and nonnegligent manslaughter, rape, sodomy, sexual assault with an object, robbery and aggravated " +
        "assault; property crime is burglary, larceny-theft, motor vehicle theft and arson.";

    private const string ArrestCounting =
        "Arrests: each person arrested or cited on a day counts once, as the agency's NIBRS submission counts arrestees, under " +
        "the most serious kind of offense charged (violent crime, then property crime, then other Group A offenses, then Group B " +
        "offenses). An arrest or citation whose charges are none that NIBRS reports (most traffic citations) is not counted, nor " +
        "an arrest another agency reports.";

    private const string VictimCounting =
        "Victims: each person (an individual or a law enforcement officer) who was a victim of a Group A offense that occurred in " +
        "the year, counted once per report, as recorded on the report's NIBRS victim segment.";

    public static readonly IReadOnlyList<PublicTableDefinition> All =
    [
        new(OffensesByMonth, "Offenses by category and month", "Offenses", "Category", AnyPeriod, IncidentReads, false, OffenseCounting),
        // The owner's ruling of 6 December (ruling 1): only what the media blotter shows by place, and labelled so.
        new(OffensesByArea, "Incidents shown by place, by offense category and area", "Incidents", "Category", AnyPeriod,
            [Permissions.IncidentRead, Permissions.LocationRead], false, AreaCounting),
        new(ArrestsByMonth, "Arrests by kind of offense and month", "Arrests", "Most serious offense", AnyPeriod, ArrestReads, false, ArrestCounting),
        new(ClearancesByCategory, "Offenses and clearances by category", "Offenses", "Category", AnyPeriod,
            [Permissions.IncidentRead, Permissions.ArrestRead, Permissions.CitationRead], false,
            OffenseCounting + " Cleared: the offenses on reports cleared in the period, by an arrest or citation, or by exceptional " +
            "means where none cleared it, as the FBI counts clearances. A report cleared in this period may have occurred in an " +
            "earlier one, so the cleared figures can pass the offenses of the period."),
        new(VictimsBySex, "Victims by sex", "Victims", "Sex", YearOnly, IncidentReads, true, VictimCounting),
        new(VictimsByRace, "Victims by race", "Victims", "Race", YearOnly, IncidentReads, true, VictimCounting),
        new(VictimsByEthnicity, "Victims by ethnicity", "Victims", "Ethnicity", YearOnly, IncidentReads, true, VictimCounting),
        new(VictimsByAge, "Victims by age", "Victims", "Age", YearOnly, IncidentReads, true, VictimCounting),
        new(ArrestsBySex, "Arrests by sex", "Arrests", "Sex", YearOnly, ArrestReads, true, ArrestCounting),
        new(ArrestsByRace, "Arrests by race", "Arrests", "Race", YearOnly, ArrestReads, true, ArrestCounting),
        new(ArrestsByEthnicity, "Arrests by ethnicity", "Arrests", "Ethnicity", YearOnly, ArrestReads, true, ArrestCounting),
        new(ArrestsByAge, "Arrests of juveniles and adults", "Arrests", "Age", YearOnly, ArrestReads, true, ArrestCounting),
    ];

    /// <summary>How a table counts, with what its areas are where the agency's outputs go by a layer of its own (1.12, D24).</summary>
    internal static string CountingBy(PublicTableDefinition table, PublicAreas areas) =>
        areas.IsLayer ? table.Counting.Replace(AreaIsTheZip, areas.Explained, StringComparison.Ordinal) : table.Counting;

    public static PublicTableDefinition? Find(string? key) => All.FirstOrDefault(t => t.Key == key);

    /// <summary>The year's victim tables: each prints the same total, the year's victims.</summary>
    public static readonly IReadOnlyList<string> VictimTables = [VictimsBySex, VictimsByRace, VictimsByEthnicity, VictimsByAge];

    /// <summary>The year's arrest tables of one demographic: each prints the same total, the year's apprehensions.</summary>
    public static readonly IReadOnlyList<string> ArrestDemographicTables = [ArrestsBySex, ArrestsByRace, ArrestsByEthnicity, ArrestsByAge];

    /// <summary>
    /// The demographic tables of a year that print the same total as <paramref name="key"/> (the owner's ruling of 6 December,
    /// ruling 3: shared totals are suppressed together across a year's tables), itself included; just itself for any other.
    /// </summary>
    public static IReadOnlyList<string> SharedTotalGroup(string key) =>
        VictimTables.Contains(key) ? VictimTables : ArrestDemographicTables.Contains(key) ? ArrestDemographicTables : [key];

    /// <summary>
    /// Whether a table's total is always printed by another public table, so it can never be withheld: the year's
    /// apprehensions, which the arrests table prints for the year and as the sum of its months (and every month's and quarter's
    /// arrests table gives again), all exactly, since those tables are not under the small-number rules (D43).
    /// </summary>
    public static bool TotalPrintedByAnotherTable(string key) => ArrestDemographicTables.Contains(key);
}

/// <summary>
/// What earlier issues of the same table and period showed (D43, across issues): the figures they withheld, and the figures
/// they printed, by row and column. Anyone may hold the earlier issues, so a figure printed then and unchanged now is known.
/// </summary>
public sealed record PublicEarlierIssues(
    IReadOnlySet<(string Row, string Column)> Withheld, IReadOnlyDictionary<(string Row, string Column), IReadOnlySet<int>> Printed)
{
    public static readonly PublicEarlierIssues None = new(new HashSet<(string, string)>(), new Dictionary<(string, string), IReadOnlySet<int>>());

    /// <summary>
    /// The earlier issues, for the same period, of the other tables that print the same total (<see cref="PublicTables.SharedTotalGroup"/>),
    /// by table: what each withheld and printed (the owner's ruling of 6 December, ruling 3).
    /// </summary>
    public IReadOnlyDictionary<string, PublicEarlierIssues> SharedTotalTables { get; init; } = new Dictionary<string, PublicEarlierIssues>();

    /// <summary>The earlier issues of another table of the group, or none.</summary>
    public PublicEarlierIssues Of(string table) => SharedTotalTables.GetValueOrDefault(table) ?? None;

    public bool WasWithheld(string row, string column) => Withheld.Contains((row, column));

    /// <summary>Whether an earlier issue printed <paramref name="value"/> for this figure.</summary>
    public bool PrintedAs(string row, string column, int value) => Printed.TryGetValue((row, column), out var values) && values.Contains(value);
}

/// <summary>
/// What earlier issues of the same table and period showed of one line (D43, across issues): the figures they withheld, by
/// position, and whether they printed a figure with a given value. Anyone may hold the earlier issues, so a figure printed
/// then and unchanged now is known.
/// </summary>
public sealed class PublicLineHistory(IReadOnlySet<int> withheld, Func<int, int, bool> printed)
{
    /// <summary>The positions of the figures an earlier issue withheld.</summary>
    public IReadOnlySet<int> Withheld { get; } = withheld;

    /// <summary>Whether an earlier issue printed <paramref name="value"/> for the figure at <paramref name="index"/>.</summary>
    public bool Printed(int index, int value) => printed(index, value);

    /// <summary>
    /// An earlier issue that withheld the figures at <paramref name="withheldBefore"/> and printed those at
    /// <paramref name="knownBefore"/> as they are in <paramref name="values"/>.
    /// </summary>
    internal static PublicLineHistory Of(IReadOnlyList<int> values, IReadOnlySet<int>? withheldBefore, IReadOnlySet<int>? knownBefore)
    {
        ArgumentNullException.ThrowIfNull(values);
        var figures = values.ToArray();
        var known = knownBefore ?? new HashSet<int>();
        return new PublicLineHistory(withheldBefore ?? new HashSet<int>(), (i, value) => known.Contains(i) && figures[i] == value);
    }
}

/// <summary>
/// The small-number rules for one line of a public table, its figures and the total printed with them (D43), held against a
/// reader who knows them.
/// </summary>
public static class PublicSuppressionRules
{
    /// <summary>
    /// The most lines the reader's check (<see cref="Line(IReadOnlyList{int}, int, PublicLineHistory)"/>) tries for one line.
    /// A check that does not finish within it passes nothing, so the line is withheld.
    /// </summary>
    public const int ReaderCheckLimit = 100_000;

    /// <summary>
    /// The most lines the first choice's checks run by the check of a larger complement may try between them (each look-alike
    /// is replayed through the first choice's check), besides the <see cref="ReaderCheckLimit"/> of the check itself. Once
    /// past it, a look-alike not yet checked fails the check, so the line is withheld.
    /// </summary>
    public const int LargerCheckLimit = 10 * ReaderCheckLimit;

    /// <summary>How each figure of one line is shown (<see cref="Line(IReadOnlyList{int}, int, PublicLineHistory)"/>).</summary>
    internal static IReadOnlyList<PublicSuppression> Apply(IReadOnlyList<int> values, int minimum, IReadOnlySet<int>? suppressedBefore = null) =>
        Line(values, minimum, PublicLineHistory.Of(values, suppressedBefore, knownBefore: null)).Cells;

    /// <summary>
    /// <see cref="Line(IReadOnlyList{int}, int, PublicLineHistory)"/> after an earlier issue that withheld the figures at
    /// <paramref name="suppressedBefore"/> and printed those at <paramref name="knownBefore"/> as they are now.
    /// </summary>
    internal static (IReadOnlyList<PublicSuppression> Cells, bool WithholdTotal) Line(
        IReadOnlyList<int> values, int minimum, IReadOnlySet<int>? suppressedBefore, IReadOnlySet<int>? knownBefore) =>
        Line(values, minimum, PublicLineHistory.Of(values, suppressedBefore, knownBefore));

    /// <summary>
    /// How each figure of one line, and its total, are shown:
    /// <list type="number">
    /// <item>a figure from 1 to <paramref name="minimum"/> − 1 prints "fewer than" the minimum; zeros print as 0;</item>
    /// <item>across issues: a figure an earlier issue of the same table and period withheld stays withheld, and a figure it
    /// printed that is unchanged counts as known to anyone (<paramref name="earlier"/>);</item>
    /// <item>complementary: when the "fewer than" figures could be worked out from the total and the figures known, the
    /// next-smallest figure above zero that no earlier issue printed unchanged is withheld too (a zero when none is above
    /// zero);</item>
    /// <item>the reader's check: a reader who knows these rules, the total, every figure printed and every figure an earlier
    /// issue printed unchanged replays the rules on every line that adds up to the total and would print exactly as this one
    /// does. So the reader learns what the rules' own choices say, such as that a smaller figure was not enough to withhold.
    /// Where a withheld figure takes the same value in every such line, it could be worked out;</item>
    /// <item>a larger complement (the owner's decision of 7 December 2026): where the next-smallest complement fails the
    /// reader's check, the smallest figure that stays at or above the minimum whatever the "fewer than" figures add up to
    /// (the minimum plus, for each, the minimum − 2) is withheld in its place, and the reader's check runs again. This time
    /// the lines that print the same are the lines whose own next-smallest complement also failed (or whose next-smallest
    /// is that figure and passes), so a reader learns that the first choice failed and the check holds against it. None is
    /// tried where the next-smallest is already that large, or where the rules withheld no complement;</item>
    /// <item>the line is then withheld whole: every figure prints as withheld, none as "fewer than", and the total is
    /// withheld. So is a line whose total is under the minimum (four "fewer than" figures and a total under five give each
    /// back as 1); one where the rules find no figure left to withhold; and a few lines of each total, fixed by the total and
    /// the figures known, so that no line withheld whole is the only one of its total that is (four juveniles and four adults
    /// among eight apprehensions would otherwise be), among them every line of two figures with one under the minimum.</item>
    /// </list>
    /// The check takes the total as known even where the line's total is withheld for another reason (another table of the
    /// year, an earlier issue), so it holds against a reader who has the total from elsewhere, such as the arrests table.
    /// </summary>
    public static (IReadOnlyList<PublicSuppression> Cells, bool WithholdTotal) Line(IReadOnlyList<int> values, int minimum, PublicLineHistory earlier)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(earlier);
        var rules = new LineRules(minimum, earlier);
        var line = values.ToArray();
        var (first, added) = rules.First(line);
        if (first is not null)
        {
            if (first.All(c => c == PublicSuppression.None) || rules.FirstChoiceHolds(ReaderView.Of(line, first, earlier)))
                return (first, false);
            if (rules.Larger(line, first, added) is { } larger && rules.LargerChoiceHolds(ReaderView.Of(line, larger, earlier)))
                return (larger, false);
        }
        return (Enumerable.Repeat(PublicSuppression.Complementary, values.Count).ToArray(), true);
    }

    /// <summary>
    /// When a line's total is withheld for a reason of another line (an earlier issue, or another table of the year that
    /// withholds the same total), withholds one more figure if needed so the line's figures do not add up to it: the first,
    /// in the line's order, that no earlier issue printed unchanged. The figure is chosen by its place, not its value, so a
    /// reader who knows this rule learns nothing of its value from the choice; to a reader it is 0 or at least the minimum,
    /// so the total is then not one number.
    /// </summary>
    public static IReadOnlyList<PublicSuppression> HideTotal(IReadOnlyList<PublicSuppression> cells, IReadOnlySet<int>? knownBefore)
    {
        ArgumentNullException.ThrowIfNull(cells);
        var known = knownBefore ?? new HashSet<int>();
        if (Enumerable.Range(0, cells.Count).Any(i => cells[i] != PublicSuppression.None && !known.Contains(i)))
            return cells;
        var first = Enumerable.Range(0, cells.Count).Where(i => cells[i] == PublicSuppression.None && !known.Contains(i)).Cast<int?>().FirstOrDefault();
        if (first is null)
            return cells; // every figure is known, so is their sum: nothing here can hide it
        var result = cells.ToArray();
        result[first.Value] = PublicSuppression.Complementary;
        return result;
    }

    /// <summary>
    /// What a reader of a printed line knows, at most: its total (printed here, or by another table), every figure printed,
    /// every withheld figure an earlier issue printed unchanged, and how each figure is marked. Built first, so the check
    /// never reads a withheld figure.
    /// </summary>
    private sealed record ReaderView(IReadOnlyList<PublicSuppression> Cells, IReadOnlyList<int?> Seen, int Total)
    {
        public static ReaderView Of(IReadOnlyList<int> values, IReadOnlyList<PublicSuppression> cells, PublicLineHistory earlier) =>
            new(cells.ToArray(), values.Select((v, i) => cells[i] == PublicSuppression.None || earlier.Printed(i, v) ? v : (int?)null).ToList(), values.Sum());

        /// <summary>The view as text, so equal views share one answer of the reader's check.</summary>
        public string Key => $"{Total}|{string.Join(",", Cells.Select((c, i) => $"{(int)c}:{Seen[i]?.ToString(CultureInfo.InvariantCulture) ?? "?"}"))}";
    }

    private sealed class LineRules(int minimum, PublicLineHistory earlier)
    {
        /// <summary>
        /// The rules' own first choice for a line, before the reader's check; null when the line is withheld whole. It reads
        /// the "fewer than" figures through their sum, whether an earlier issue printed them, and whether the line is one of
        /// the lines always withheld whole (Cover), so the check tries each of their possible values.
        /// </summary>
        public PublicSuppression[]? Choose(IReadOnlyList<int> values) => First(values).Cells;

        /// <summary><see cref="Choose"/>, with the position of the complement it withholds (−1 when it withholds none).</summary>
        public (PublicSuppression[]? Cells, int Added) First(IReadOnlyList<int> values)
        {
            var count = values.Count;
            var cells = new PublicSuppression[count];
            for (var i = 0; i < count; i++)
                cells[i] = values[i] >= 1 && values[i] < minimum ? PublicSuppression.Small
                    : earlier.Withheld.Contains(i) ? PublicSuppression.Complementary
                    : PublicSuppression.None;
            if (cells.All(c => c == PublicSuppression.None))
                return (cells, -1);
            // A line under the minimum in all is withheld whole: with its figures marked, the total gives them back.
            if (values.Sum() < minimum)
                return (null, -1);
            bool Known(int i) => earlier.Printed(i, values[i]);
            // So is a line of the few that cover lines withheld whole for their own reasons (Cover).
            if (Cover(Enumerable.Range(0, count).Where(i => !Known(i)).Select(i => values[i]).ToList()))
                return (null, -1);
            if (Protected(values, cells, Known))
                return (cells, -1);
            var candidates = Enumerable.Range(0, count).Where(i => cells[i] == PublicSuppression.None && !Known(i)).ToList();
            if (candidates.Count == 0)
                return (null, -1);
            var next = candidates.Where(i => values[i] > 0).OrderBy(i => values[i]).ThenBy(i => i).Cast<int?>().FirstOrDefault() ?? candidates[0];
            cells[next] = PublicSuppression.Complementary;
            return (cells, next);
        }

        /// <summary>
        /// The larger complement (the owner's decision of 7 December 2026), tried where the first choice's complement, at
        /// <paramref name="added"/>, fails the reader's check: in its place, the smallest figure that stays at or above the
        /// minimum whatever the "fewer than" figures the reader does not know add up to, that is at least the minimum plus,
        /// for each of them, the minimum − 2 (ties to the first in the line's order). Null where the first choice withheld no
        /// complement, where its complement is already that large, or where no figure is.
        /// </summary>
        public PublicSuppression[]? Larger(IReadOnlyList<int> values, PublicSuppression[] first, int added)
        {
            if (added < 0)
                return null;
            bool Known(int i) => earlier.Printed(i, values[i]);
            var smalls = Enumerable.Range(0, values.Count).Count(i => first[i] == PublicSuppression.Small && !Known(i));
            var bound = minimum + smalls * (minimum - 2);
            if (values[added] >= bound)
                return null;
            var larger = Enumerable.Range(0, values.Count)
                .Where(i => i != added && first[i] == PublicSuppression.None && !Known(i) && values[i] >= bound)
                .OrderBy(i => values[i]).ThenBy(i => i).Cast<int?>().FirstOrDefault();
            if (larger is null)
                return null;
            var cells = first.ToArray();
            cells[added] = PublicSuppression.None;
            cells[larger.Value] = PublicSuppression.Complementary;
            return cells;
        }

        /// <summary>The reader's check of the first choice: the lines that print the same are those whose first choice is the same.</summary>
        public bool FirstChoiceHolds(ReaderView view) => FirstChoiceCheck(view).Holds;

        private (bool Holds, int Tried) FirstChoiceCheck(ReaderView view) =>
            ReaderCannotWorkOut(view, line => Choose(line) is { } again && again.SequenceEqual(view.Cells));

        /// <summary>
        /// The reader's check of a larger complement. A reader who sees it knows the rules took it, so the lines that print
        /// the same are those whose first choice failed its own check and whose larger complement is this one, and those whose
        /// first choice is this one and passes. Each line tried is replayed through its own first choice's check, as
        /// <see cref="Line(IReadOnlyList{int}, int, PublicLineHistory)"/> would check it; equal views share one answer, and
        /// the check fails once those checks have tried <see cref="LargerCheckLimit"/> lines. What it tries, and so its answer,
        /// still depend only on what the reader sees.
        /// </summary>
        public bool LargerChoiceHolds(ReaderView view)
        {
            var answers = new Dictionary<string, bool>(StringComparer.Ordinal);
            var spent = 0L;
            bool? FirstHolds(int[] line, PublicSuppression[] first)
            {
                var seen = ReaderView.Of(line, first, earlier);
                if (answers.TryGetValue(seen.Key, out var holds))
                    return holds;
                if (spent > LargerCheckLimit)
                    return null;
                var check = FirstChoiceCheck(seen);
                spent += check.Tried;
                answers[seen.Key] = check.Holds;
                return check.Holds;
            }
            bool? PrintsTheSame(int[] line)
            {
                var (first, added) = First(line);
                if (first is null || first.All(c => c == PublicSuppression.None))
                    return false;
                if (first.SequenceEqual(view.Cells))
                    return FirstHolds(line, first);
                if (Larger(line, first, added) is not { } larger || !larger.SequenceEqual(view.Cells))
                    return false;
                return FirstHolds(line, first) is { } holds ? !holds : null;
            }
            return ReaderCannotWorkOut(view, PrintsTheSame).Holds;
        }

        /// <summary>
        /// Whether a line is one of the few, fixed by its total and the figures known, that are always withheld whole, so that
        /// every line withheld whole for its own reasons is among lines that differ in every figure the reader does not know:
        /// those figures are 1 but for one of 1 to 3 and one that takes the rest (or, when they add up to fewer than there are
        /// figures, 1s and 0s). Without them, a line withheld whole could be the only one of its total that is (two figures of 5
        /// beside a figure an earlier issue withheld, now 0, among ten, say), and withholding it would give it back. With only
        /// two such figures the one beside the rest runs to the minimum − 1, so a line of two (juveniles and adults) with a
        /// figure under the minimum is always withheld whole and its "fewer than" never narrows to 4 or more.
        /// </summary>
        private bool Cover(IReadOnlyList<int> unknown)
        {
            var count = unknown.Count;
            if (count < 2)
                return false; // a lone figure the reader does not know is the total less the rest, whatever prints
            var sum = unknown.Sum();
            var sorted = unknown.Order().ToArray();
            if (sum < count)
                return sorted.All(v => v <= 1);
            var rest = sum - count + 1;
            var largest = count == 2 ? minimum - 1 : 3;
            for (var second = 1; second <= largest && rest - second + 1 >= 0; second++)
            {
                int[] shape = [.. Enumerable.Repeat(1, count - 2), second, rest - second + 1];
                if (sorted.SequenceEqual(shape.Order()))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Whether no "fewer than" figure can be worked out by someone who reads the total, every figure printed and the
        /// figures earlier issues printed, and takes each "fewer than" figure as 1 to the minimum − 1 and each other withheld
        /// figure as 0 or at least the minimum. A lone withheld figure is the total less the rest; two small ones whose sum
        /// leaves one possibility ([1, 1, 100] with its total) are worked out too. The reader's check decides; this only says
        /// when to withhold a complement.
        /// </summary>
        private bool Protected(IReadOnlyList<int> values, IReadOnlyList<PublicSuppression> shown, Func<int, bool> known)
        {
            var unknown = Enumerable.Range(0, values.Count).Where(i => shown[i] != PublicSuppression.None && !known(i)).ToList();
            if (unknown.Count == 0)
                return true;
            if (unknown.Count == 1)
                return false;
            var small = unknown.Count(i => shown[i] == PublicSuppression.Small);
            if (small == 0)
                return true;
            var others = unknown.Count - small;
            // What the withheld figures add up to, which the total less every known figure gives.
            var sum = unknown.Sum(i => values[i]);
            // The sums the other withheld figures can make: the other small ones from (small − 1) to (small − 1)(minimum − 1),
            // plus any withheld figure that is 0 or at least the minimum.
            var low = small - 1;
            var high = (small - 1) * (minimum - 1);
            bool Possible(int rest) => (rest >= low && rest <= high) || (others > 0 && rest >= low + minimum);
            return Enumerable.Range(1, minimum - 1).Count(x => Possible(sum - x)) >= 2;
        }

        /// <summary>
        /// The reader's check: whether every withheld figure the reader does not know takes two values or more among the lines
        /// that add up to the total, agree with every figure the reader knows, and that the rules print exactly as this one
        /// (<paramref name="printsTheSame"/>: null when it cannot tell, and the check then fails). The lines tried are each
        /// possible sum of the "fewer than" figures, split so that each figure takes each of its possible values, with each
        /// split of the rest among the other withheld figures, the larger values only near their bounds and near the figures
        /// printed. A value counts only from a line that prints the same. The lines tried, and so the answer, depend on nothing
        /// the reader cannot see, so every line that prints the same gets the same answer: each line the check finds is one
        /// the reader must still consider. A check that runs past <see cref="ReaderCheckLimit"/> fails.
        /// </summary>
        public (bool Holds, int Tried) ReaderCannotWorkOut(ReaderView view, Func<int[], bool?> printsTheSame)
        {
            var count = view.Cells.Count;
            var smalls = Enumerable.Range(0, count).Where(i => view.Seen[i] is null && view.Cells[i] == PublicSuppression.Small).ToArray();
            var others = Enumerable.Range(0, count).Where(i => view.Seen[i] is null && view.Cells[i] != PublicSuppression.Small).ToArray();
            if (smalls.Length + others.Length == 0)
                return (true, 0); // every withheld figure was printed before: the line tells nothing new
            if (smalls.Length + others.Length == 1)
                return (false, 0); // a lone unknown figure is the total less the rest

            var hidden = view.Total - view.Seen.Sum(v => v ?? 0);
            var smallValues = smalls.Select(i => Enumerable.Range(1, minimum - 1).Where(x => !earlier.Printed(i, x)).ToArray()).ToArray();
            var sums = new SmallSums(smallValues);
            var marks = view.Seen.OfType<int>().Distinct().ToArray();
            var span = (count + 2) * minimum;

            var smallsFound = smalls.Select(_ => new HashSet<int>()).ToArray();
            var othersFound = others.Select(_ => new HashSet<int>()).ToArray();
            bool Enough() => smallsFound.All(found => found.Count >= 2) && othersFound.All(found => found.Count >= 2);

            var line = view.Seen.Select(v => v ?? 0).ToArray();
            var tried = 0;
            // With three or more other withheld figures the full search tries every split of the first sum before the
            // next, so it can run past the limit before a "fewer than" figure takes a second value: narrow passes first
            // try a few values of each figure for every sum. Each pass depends on nothing the reader cannot see.
            int[] breadths = others.Length > 2 ? [2, 8, int.MaxValue] : [int.MaxValue];
            foreach (var breadth in breadths)
                foreach (var sum in sums.Reachable)
                {
                    var rest = hidden - sum;
                    if (rest < 0)
                        break;
                    var ways = sums.Ways(sum);
                    foreach (var figures in Splits(others, rest, marks, span, breadth))
                    {
                        for (var k = 0; k < others.Length; k++)
                            line[others[k]] = figures[k];
                        foreach (var way in ways)
                        {
                            if (++tried > ReaderCheckLimit)
                                return (false, tried);
                            for (var k = 0; k < smalls.Length; k++)
                                line[smalls[k]] = way[k];
                            var same = printsTheSame(line);
                            if (same is null)
                                return (false, tried); // its own checks ran past their limit: fail closed
                            if (same == false)
                                continue;
                            for (var k = 0; k < smalls.Length; k++)
                                smallsFound[k].Add(way[k]);
                            for (var k = 0; k < others.Length; k++)
                                othersFound[k].Add(figures[k]);
                            if (Enough())
                                return (true, tried);
                        }
                    }
                }
            return (false, tried);
        }

        /// <summary>
        /// Splits of <paramref name="rest"/> among the withheld figures at <paramref name="others"/>: each 0 or at least the
        /// minimum (a figure under it would print "fewer than"), and not a value an earlier issue printed for it (it would then
        /// be known). Every figure but the last is tried near 0 and the
        /// minimum, near <paramref name="rest"/> and next to each printed figure (at most <paramref name="breadth"/> of them,
        /// smallest first); the last takes what is left.
        /// </summary>
        private IEnumerable<int[]> Splits(int[] others, int rest, int[] marks, int span, int breadth)
        {
            var figures = new int[others.Length];
            bool Allowed(int k, int value) => (value == 0 || value >= minimum) && !earlier.Printed(others[k], value);

            IEnumerable<int[]> From(int k, int left)
            {
                if (k == others.Length)
                {
                    if (left == 0)
                        yield return figures;
                    yield break;
                }
                if (k == others.Length - 1)
                {
                    if (Allowed(k, left))
                    {
                        figures[k] = left;
                        yield return figures;
                    }
                    yield break;
                }
                var values = new SortedSet<int>();
                for (var v = 0; v <= Math.Min(left, minimum + span); v++)
                    values.Add(v);
                for (var v = Math.Max(0, left - span); v <= left; v++)
                    values.Add(v);
                foreach (var mark in marks)
                    for (var v = mark - 1; v <= mark + 1; v++)
                        if (v >= 0 && v <= left)
                            values.Add(v);
                foreach (var value in values.Where(v => Allowed(k, v)).Take(breadth))
                {
                    figures[k] = value;
                    foreach (var split in From(k + 1, left - value))
                        yield return split;
                }
            }

            return From(0, rest);
        }
    }

    /// <summary>The sums the unknown "fewer than" figures of a line can make, each from its own possible values, and ways to make them.</summary>
    private sealed class SmallSums
    {
        private readonly int[][] values;
        private readonly int max;
        private readonly int[][] others; // others[k]: every figure but the k-th, in order
        private readonly bool[][][] reachWithout; // reachWithout[k][j][s]: others[k] from the j-th on can make s

        public SmallSums(int[][] values)
        {
            this.values = values;
            max = values.Sum(v => v.Length == 0 ? 0 : v.Max());
            var all = Reach(Enumerable.Range(0, values.Length).ToArray());
            Reachable = Enumerable.Range(0, max + 1).Where(s => all[0][s]).ToArray();
            others = Enumerable.Range(0, values.Length).Select(k => Enumerable.Range(0, values.Length).Where(j => j != k).ToArray()).ToArray();
            reachWithout = others.Select(Reach).ToArray();
        }

        /// <summary>Every sum the figures can make, smallest first.</summary>
        public IReadOnlyList<int> Reachable { get; }

        /// <summary>
        /// Ways the figures make <paramref name="sum"/>: each figure at each of its possible values, the others sharing the
        /// rest as evenly as they can (so few of them are 1s, the shape of the lines always withheld whole).
        /// </summary>
        public IReadOnlyList<int[]> Ways(int sum)
        {
            if (values.Length == 0)
                return sum == 0 ? [[]] : [];
            var ways = new List<int[]>();
            var seen = new HashSet<string>();
            for (var k = 0; k < values.Length; k++)
            {
                var rest = others[k];
                var reach = reachWithout[k];
                foreach (var x in values[k].Where(x => x <= sum && reach[0][sum - x]))
                {
                    var way = new int[values.Length];
                    way[k] = x;
                    var left = sum - x;
                    for (var j = 0; j < rest.Length; j++)
                    {
                        var target = (left + (rest.Length - j) / 2) / (rest.Length - j);
                        var value = values[rest[j]].Where(v => v <= left && reach[j + 1][left - v])
                            .OrderBy(v => Math.Abs(v - target)).ThenBy(v => v).First();
                        way[rest[j]] = value;
                        left -= value;
                    }
                    if (seen.Add(string.Join(',', way)))
                        ways.Add(way);
                }
            }
            return ways;
        }

        /// <summary>reach[j][s]: the figures at <paramref name="cells"/> from the j-th on can make s.</summary>
        private bool[][] Reach(int[] cells)
        {
            var reach = new bool[cells.Length + 1][];
            reach[cells.Length] = new bool[max + 1];
            reach[cells.Length][0] = true;
            for (var j = cells.Length - 1; j >= 0; j--)
            {
                reach[j] = new bool[max + 1];
                for (var s = 0; s <= max; s++)
                    if (reach[j + 1][s])
                        foreach (var x in values[cells[j]])
                            if (s + x <= max)
                                reach[j][s + x] = true;
            }
            return reach;
        }
    }
}
