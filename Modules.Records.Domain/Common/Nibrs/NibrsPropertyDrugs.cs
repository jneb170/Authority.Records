namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The drug entries of a Property Segment (DE 20 to 22; roadmap 1.10N, specification "Drugs", decisions D6, D7 and D10).
/// Pure. <see cref="NibrsPropertySegments"/> reports them in the Seized segment's description 10 while a completed 35A is
/// on the incident, and the drug types a 35A answered None did not seize on the None segment.
/// </summary>
public static class NibrsPropertyDrugs
{
    /// <summary>DE 20 to 22 occur three times per Property Segment.</summary>
    public const int MaxReported = 3;

    /// <summary>The smallest quantity DE 21 holds: a positive total that rounds to 0 is reported as this (trace).</summary>
    public const decimal TraceQuantity = 0.001m;

    /// <summary>DE 21 for a drug sent to the lab (measurement XX): 1 = None (error 384, Texas T-884).</summary>
    public const decimal NotReportedQuantity = 1m;

    /// <summary>
    /// The drug entries Texas Segment 8 carries past the two reported first (D19, DPS: "up to an additional fourteen drug
    /// types"), so Texas reports at most sixteen; more is RMS-017.
    /// </summary>
    public const int TexasOverflowMax = 14;

    private const string Weight = "Weight";
    private const string Capacity = "Capacity";
    private const string Units = "Units";

    /// <summary>
    /// The exact size of each weight in grams and each capacity in milliliters (D6): the avoirdupois pound is exactly
    /// 453.59237 g and its ounce a sixteenth of it; the US gallon is exactly 231 cubic inches, 3,785.411784 ml, and its
    /// fluid ounce a 128th of it.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, decimal> BaseUnits = new Dictionary<string, decimal>(StringComparer.Ordinal)
    {
        ["GM"] = 1m, ["KG"] = 1000m, ["OZ"] = 28.349523125m, ["LB"] = 453.59237m,
        ["ML"] = 1m, ["LT"] = 1000m, ["FO"] = 29.5735295625m, ["GL"] = 3785.411784m,
    };

    /// <summary>
    /// The drug entries of the given drug lines (D6), in code order: one per drug type and measurement category (weight,
    /// capacity, units). Within weight and within capacity, lines in different units are converted exactly into the unit
    /// of the line with the largest amount (ties: the larger unit), summed and rounded half away from zero to thousandths;
    /// a positive total that rounds to 0 is <see cref="TraceQuantity"/>. Dosage units and plants are never combined, so a
    /// drug type with both has two entries (error 306, the check's). Lines sent to the lab (XX) are reported, once, as
    /// quantity 1 and XX only for a drug type with no measured line; otherwise the measured lines stand for the drug.
    /// Lines the property save never stores (a code outside DE 20 or DE 22, X, a measured line without a positive
    /// quantity) are left out.
    /// </summary>
    public static IReadOnlyList<NibrsDrugEntry> Entries(IEnumerable<NibrsPropertyDrugLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        var entries = new List<NibrsDrugEntry>();
        foreach (var drugType in lines.Where(Usable).GroupBy(l => l.DrugType, StringComparer.Ordinal))
        {
            var measured = drugType.Where(l => l.Measurement != NibrsCodes.MeasurementNotReported).ToList();
            if (measured.Count == 0)
            {
                entries.Add(new NibrsDrugEntry(drugType.Key, NotReportedQuantity, NibrsCodes.MeasurementNotReported));
                continue;
            }

            foreach (var category in measured.GroupBy(l => NibrsCodes.MeasurementCategory(l.Measurement), StringComparer.Ordinal))
            {
                if (category.Key == Units)
                {
                    foreach (var unit in category.GroupBy(l => l.Measurement, StringComparer.Ordinal))
                        entries.Add(new NibrsDrugEntry(drugType.Key, Quantity(unit.Sum(l => l.Quantity!.Value)), unit.Key));
                }
                else
                {
                    entries.Add(Converted(drugType.Key, category.ToList()));
                }
            }
        }

        return InCodeOrder(entries);
    }

    /// <summary>
    /// The entries in the order the projection reports them past three (D7): by their drug type's place in
    /// <paramref name="priority"/> (the incident's choice, then the agency's order:
    /// <see cref="NibrsDrugPriorities.Effective"/>), and a type's own entries in category order, so a chosen type with two
    /// entries takes both places. The order picks entries; it never decides how they are written: the two reported first and
    /// Texas Segment 8's overflow after them are each written in code order (D7, D19).
    /// </summary>
    public static IReadOnlyList<NibrsDrugEntry> Ranked(IReadOnlyList<NibrsDrugEntry> entries, IReadOnlyList<string> priority)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(priority);

        int Place(string drugType)
        {
            var place = IndexOf(priority, drugType);
            return place < 0 ? int.MaxValue : place;
        }

        return entries
            .OrderBy(e => Place(e.DrugType))
            .ThenBy(e => e.DrugType, StringComparer.Ordinal)
            .ThenBy(e => CategoryRank(e.Measurement))
            .ThenBy(e => e.Measurement, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The DE 20 to 22 occurrences reported (D6): up to three entries as they are, in code order, so a setting that does not
    /// change what is reported does not change the projection; past three, the first two of <see cref="Ranked"/>, also in
    /// code order (the order decides which two, not how they are written, so reordering the same two changes nothing), and
    /// X = Over 3 Drug Types in the third occurrence with no quantity or measurement (errors 362, 363). That includes three
    /// drug types in four entries: three occurrences cannot hold four entries, and dropping one would lose a seizure
    /// (the owner's decision of 6 December 2026, open question 5).
    /// </summary>
    public static IReadOnlyList<NibrsDrugEntry> Reported(IReadOnlyList<NibrsDrugEntry> entries, IReadOnlyList<string> priority)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (entries.Count <= MaxReported)
            return entries;

        return [.. InCodeOrder(Ranked(entries, priority).Take(MaxReported - 1)), new NibrsDrugEntry(NibrsCodes.DrugOverThreeTypes, null, null)];
    }

    /// <summary>
    /// The drug entries Texas Segment 8 carries (D19, DPS: "Up to an additional fourteen drug types can be captured in Segment
    /// Level 8"; T-840, T-841): past three entries, every entry after the two <see cref="Reported"/> reports beside X, up to
    /// <see cref="TexasOverflowMax"/> (more is RMS-017), written in code order; none with three or fewer, which Segment 3
    /// reports whole. So X is in Segment 3's seized drugs exactly when the overflow has an entry (an X among a 35A's drug types
    /// not seized has none, the check's T-841). As for the two reported first, the order of
    /// <see cref="Ranked"/> picks the entries (past sixteen, also which are carried) and code order writes them, so a change of
    /// the agency's order that leaves the same entries carried changes nothing reported (the owner's ruling of
    /// 9 December 2026 on #619).
    /// </summary>
    public static IReadOnlyList<NibrsDrugEntry> TexasOverflow(IReadOnlyList<NibrsDrugEntry> entries, IReadOnlyList<string> priority)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(priority);
        return entries.Count <= MaxReported
            ? []
            : InCodeOrder(Ranked(entries, priority).Skip(MaxReported - 1).Take(TexasOverflowMax));
    }

    /// <summary>
    /// The drug types a 35A answered None did not seize (D10), as DE 20 occurrences with no quantity or measurement
    /// (error 352), in code order, which puts an X third.
    /// </summary>
    public static IReadOnlyList<NibrsDrugEntry> NotSeized(IEnumerable<string> drugTypes) =>
        drugTypes
            .Where(c => NibrsCodes.DrugType.Contains(c))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(c => new NibrsDrugEntry(c, null, null))
            .ToList();

    /// <summary>
    /// The drug types, in code order, with a line sent to the lab (XX) beside a measured one: <see cref="Entries"/> reports
    /// only the measured quantity for them (D6), which RMS-018 says. Lines the save never stores are left out, as there.
    /// </summary>
    public static IReadOnlyList<string> PartlyAtTheLab(IEnumerable<NibrsPropertyDrugLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        return lines.Where(Usable)
            .GroupBy(l => l.DrugType, StringComparer.Ordinal)
            .Where(g => g.Any(l => l.Measurement == NibrsCodes.MeasurementNotReported) && g.Any(l => l.Measurement != NibrsCodes.MeasurementNotReported))
            .Select(g => g.Key)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>A line the property save can store (1.10): a reportable drug type, a DE 22 code and, unless XX, a positive quantity.</summary>
    private static bool Usable(NibrsPropertyDrugLine line) =>
        NibrsDrugPriorities.ReportableCodes.Contains(line.DrugType)
        && (line.Measurement == NibrsCodes.MeasurementNotReported
            || (NibrsCodes.MeasurementCategory(line.Measurement) is not null && line.Quantity is > 0m));

    /// <summary>
    /// One weight or capacity entry: the lines in the unit of the line with the largest amount (ties: the larger unit), the
    /// others converted into it. The lines already in that unit are summed exactly and only the others are divided.
    /// </summary>
    private static NibrsDrugEntry Converted(string drugType, IReadOnlyList<NibrsPropertyDrugLine> lines)
    {
        var target = lines
            .OrderByDescending(l => l.Quantity!.Value * BaseUnits[l.Measurement])
            .ThenByDescending(l => BaseUnits[l.Measurement])
            .First().Measurement;

        var inTarget = lines.Where(l => l.Measurement == target).Sum(l => l.Quantity!.Value);
        var othersInBase = lines.Where(l => l.Measurement != target).Sum(l => l.Quantity!.Value * BaseUnits[l.Measurement]);
        var total = othersInBase == 0 ? inTarget : inTarget + othersInBase / BaseUnits[target];
        return new NibrsDrugEntry(drugType, Quantity(total), target);
    }

    /// <summary>DE 21 to thousandths, half away from zero; a positive total that rounds to 0 is a trace (D6, Texas T-848).</summary>
    private static decimal Quantity(decimal total)
    {
        var rounded = Math.Round(total, 3, MidpointRounding.AwayFromZero);
        return rounded == 0 && total > 0 ? TraceQuantity : rounded;
    }

    private static IReadOnlyList<NibrsDrugEntry> InCodeOrder(IEnumerable<NibrsDrugEntry> entries) =>
        entries
            .OrderBy(e => e.DrugType, StringComparer.Ordinal)
            .ThenBy(e => CategoryRank(e.Measurement))
            .ThenBy(e => e.Measurement, StringComparer.Ordinal)
            .ToList();

    /// <summary>Weight, capacity, units, then not reported (D7).</summary>
    private static int CategoryRank(string? measurement) => NibrsCodes.MeasurementCategory(measurement) switch
    {
        Weight => 0,
        Capacity => 1,
        Units => 2,
        _ => 3,
    };

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i], value, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }
}
