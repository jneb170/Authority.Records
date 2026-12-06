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

    private const string AreaCounting =
        "Incidents shown by place: each report that has passed review, is neither voided nor removed, and that the media blotter " +
        "shows in full with a place (its hundred block, or its area), by the month it occurred (the month it was reported where the " +
        "date it occurred is not known). A report counts once in each category of its NIBRS Group A offenses that are not unfounded, " +
        "and once in the total. The area is the ZIP code of the report's location. Reports the blotter leaves out, reduces to the " +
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
/// The small-number rules for one line of a public table, its figures and the total printed with them (D43).
/// </summary>
public static class PublicSuppressionRules
{
    /// <summary>
    /// How each figure of one line is shown, the line's total printed with it (<see cref="Line"/> with no earlier issue's
    /// printed figures).
    /// </summary>
    public static IReadOnlyList<PublicSuppression> Apply(IReadOnlyList<int> values, int minimum, IReadOnlySet<int>? suppressedBefore = null) =>
        Line(values, minimum, suppressedBefore, knownBefore: null, totalKnownBefore: false).Cells;

    /// <summary>
    /// How each figure of one line, and its total, are shown:
    /// <list type="number">
    /// <item>a figure from 1 to <paramref name="minimum"/> − 1 prints "fewer than" the minimum; zeros print as 0;</item>
    /// <item>a line whose total is itself under the minimum shows nothing: every figure and the total are withheld;</item>
    /// <item>across issues: a figure an earlier issue of the same table and period withheld stays withheld
    /// (<paramref name="suppressedBefore"/>), and a figure it printed that is unchanged (<paramref name="knownBefore"/>), or
    /// a total it printed that is unchanged (<paramref name="totalKnownBefore"/>), counts as known to anyone;</item>
    /// <item>complementary: more figures are withheld until no withheld figure can be worked out from the total and the
    /// figures known. A reader knows that each "fewer than" figure is from 1 to the minimum − 1 and each other withheld
    /// figure is 0 or at least the minimum. A lone withheld figure is the total less the rest; two small figures whose sum
    /// leaves only one possibility ([1, 1, 100] with its total) are worked out as well. The figure withheld is the smallest
    /// above zero that is enough, else the largest, again until it is enough; failing those, the unknown zeros; then the
    /// total; then every figure.</item>
    /// </list>
    /// </summary>
    /// <param name="totalPrintedElsewhere">
    /// The total is printed by another public table (the owner's ruling of 6 December, ruling 3), so withholding it here hides
    /// nothing; and where even every figure withheld leaves a "fewer than" figure with one possible value, the line's figures
    /// all print as withheld, none as "fewer than", so the line says no more than its total, which is already public.
    /// </param>
    public static (IReadOnlyList<PublicSuppression> Cells, bool WithholdTotal) Line(
        IReadOnlyList<int> values, int minimum, IReadOnlySet<int>? suppressedBefore, IReadOnlySet<int>? knownBefore, bool totalKnownBefore,
        bool totalPrintedElsewhere = false)
    {
        var (cells, withholdTotal) = Suppress(values, minimum, suppressedBefore, knownBefore, totalKnownBefore || totalPrintedElsewhere);
        if (totalPrintedElsewhere && !Protected(values, cells, knownBefore ?? new HashSet<int>(), minimum, totalKnown: true))
            cells = cells.Select(c => c == PublicSuppression.None ? c : PublicSuppression.Complementary).ToArray();
        return (cells, withholdTotal);
    }

    /// <summary>
    /// When a line's total is withheld for a reason of another line (an earlier issue, or another table of the year that
    /// withholds the same total), withholds one more figure if needed so the line's figures do not add up to it: the
    /// smallest above zero that no earlier issue printed unchanged, else such a zero. A withheld figure is 0 or at least
    /// the minimum to a reader, so the total is then not one number.
    /// </summary>
    public static IReadOnlyList<PublicSuppression> HideTotal(IReadOnlyList<int> values, IReadOnlyList<PublicSuppression> cells, IReadOnlySet<int>? knownBefore)
    {
        var known = knownBefore ?? new HashSet<int>();
        if (Enumerable.Range(0, cells.Count).Any(i => cells[i] != PublicSuppression.None && !known.Contains(i)))
            return cells;
        var candidates = Enumerable.Range(0, cells.Count).Where(i => cells[i] == PublicSuppression.None && !known.Contains(i)).ToList();
        if (candidates.Count == 0)
            return cells; // every figure is known, so is their sum: nothing here can hide it
        var chosen = candidates.Where(i => values[i] > 0).OrderBy(i => values[i]).ThenBy(i => i).Cast<int?>().FirstOrDefault() ?? candidates[0];
        var result = cells.ToArray();
        result[chosen] = PublicSuppression.Complementary;
        return result;
    }

    private static (PublicSuppression[] Cells, bool WithholdTotal) Suppress(
        IReadOnlyList<int> values, int minimum, IReadOnlySet<int>? suppressedBefore, IReadOnlySet<int>? knownBefore, bool totalKnownBefore)
    {
        ArgumentNullException.ThrowIfNull(values);
        var known = knownBefore ?? new HashSet<int>();
        var shown = values.Select(v => v >= 1 && v < minimum ? PublicSuppression.Small : PublicSuppression.None).ToArray();
        foreach (var index in suppressedBefore ?? new HashSet<int>())
        {
            if (index >= 0 && index < shown.Length && shown[index] == PublicSuppression.None)
                shown[index] = PublicSuppression.Complementary;
        }
        if (shown.All(s => s == PublicSuppression.None))
            return (shown, false);

        // A line under the minimum in all shows nothing: any figure of it is a small count.
        var total = values.Sum();
        if (total < minimum)
        {
            for (var i = 0; i < shown.Length; i++)
                if (shown[i] == PublicSuppression.None)
                    shown[i] = PublicSuppression.Complementary;
            return (shown, true);
        }

        var withholdTotal = false;
        bool Safe() => Protected(values, shown, known, minimum, totalKnown: !withholdTotal || totalKnownBefore);
        bool Candidate(int i) => shown[i] == PublicSuppression.None && !known.Contains(i);

        // Figures above zero: the smallest that is enough by itself, else the largest, until it is enough.
        while (!Safe())
        {
            var candidates = Enumerable.Range(0, shown.Length).Where(i => Candidate(i) && values[i] > 0)
                .OrderBy(i => values[i]).ThenBy(i => i).ToList();
            if (candidates.Count == 0)
                break;
            var enough = candidates.Cast<int?>().FirstOrDefault(i =>
            {
                shown[i!.Value] = PublicSuppression.Complementary;
                var safe = Safe();
                shown[i.Value] = PublicSuppression.None;
                return safe;
            });
            shown[enough ?? candidates[^1]] = PublicSuppression.Complementary;
        }
        // Then the zeros no earlier issue printed, then the total, then every figure.
        if (!Safe())
            foreach (var i in Enumerable.Range(0, shown.Length).Where(Candidate))
                shown[i] = PublicSuppression.Complementary;
        if (!Safe())
            withholdTotal = true;
        if (!Safe())
            for (var i = 0; i < shown.Length; i++)
                if (shown[i] == PublicSuppression.None)
                    shown[i] = PublicSuppression.Complementary;
        return (shown, withholdTotal);
    }

    /// <summary>
    /// Whether no withheld figure of the line can be worked out by someone who reads its total (when it is known), every
    /// figure it prints, and the earlier issues' figures (<paramref name="known"/>).
    /// </summary>
    private static bool Protected(IReadOnlyList<int> values, IReadOnlyList<PublicSuppression> shown, IReadOnlySet<int> known, int minimum, bool totalKnown)
    {
        if (!totalKnown)
            return true;
        var unknown = Enumerable.Range(0, values.Count).Where(i => shown[i] != PublicSuppression.None && !known.Contains(i)).ToList();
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
        // The sums the other withheld figures can make: the other small ones from (small − 1) to (small − 1)(minimum − 1), plus
        // any withheld figure that is 0 or at least the minimum.
        var low = small - 1;
        var high = (small - 1) * (minimum - 1);
        bool Possible(int rest) => (rest >= low && rest <= high) || (others > 0 && rest >= low + minimum);
        var feasible = Enumerable.Range(1, minimum - 1).Count(x => Possible(sum - x));
        return feasible >= 2;
    }
}
