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
        new(OffensesByArea, "Offenses by category and area", "Offenses", "Category", AnyPeriod,
            [Permissions.IncidentRead, Permissions.LocationRead], false,
            OffenseCounting + " The area is the ZIP code of the report's location. Sexual offenses, family violence, hate crimes and " +
            "offenses with a child victim are counted only for the whole agency, so this table leaves them out of every area."),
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
}

/// <summary>
/// The small-number rules of public statistics (roadmap 1.21, D43), as pure functions over one line of figures (a row or a
/// column). Fixed in code; only the threshold is the agency's (<c>PublicMinimumCellCount</c>, 5 to 20).
/// </summary>
public static class PublicSuppressionRules
{
    /// <summary>
    /// How each figure of one line is shown:
    /// <list type="number">
    /// <item>a figure from 1 to <paramref name="minimum"/> − 1 prints "fewer than" the minimum; zeros print as 0;</item>
    /// <item>across issues: a figure suppressed in an earlier issue of the same table and period stays withheld, so a
    /// correction subtracted from or added to the earlier issue gives no suppressed value back
    /// (<paramref name="suppressedBefore"/>);</item>
    /// <item>complementary: when exactly one figure of the line is suppressed, the next-smallest figure above zero is withheld
    /// too, whether or not the table prints a total, since another public table may give it; when there is none, every zero
    /// of the line is withheld, so a lone figure is never the line's total.</item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<PublicSuppression> Apply(IReadOnlyList<int> values, int minimum, IReadOnlySet<int>? suppressedBefore = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var shown = values.Select(v => v >= 1 && v < minimum ? PublicSuppression.Small : PublicSuppression.None).ToArray();
        foreach (var index in suppressedBefore ?? new HashSet<int>())
        {
            if (index >= 0 && index < shown.Length && shown[index] == PublicSuppression.None)
                shown[index] = PublicSuppression.Complementary;
        }
        if (shown.Count(s => s != PublicSuppression.None) == 1)
        {
            var next = Enumerable.Range(0, values.Count)
                .Where(i => shown[i] == PublicSuppression.None && values[i] > 0)
                .OrderBy(i => values[i]).ThenBy(i => i)
                .Select(i => (int?)i)
                .FirstOrDefault();
            if (next is { } other)
                shown[other] = PublicSuppression.Complementary;
            else
                for (var i = 0; i < shown.Length; i++)
                    if (shown[i] == PublicSuppression.None)
                        shown[i] = PublicSuppression.Complementary;
        }
        return shown;
    }
}
