using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The Property Segment's offense tables and rules (roadmap 1.10N). The derivation of the segments
/// (<see cref="NibrsPropertySegments"/>) and the entry screens (<see cref="NibrsOffenseFields"/>) read the tables; the rules
/// check the segments the projection reports (PR 4a: 072, 073, 074, 076, 077, 078, 081, 084, 301, 356 and 382; the other
/// numbers of the specification's tables follow in 4b and 4c). A finding about a description names the loss type, the code
/// and the report's item numbers and carries the first item's involvement id (D18); one about an offense carries the
/// offense. Every property finding is in segment <see cref="PropertySegment"/>, which the view reduces for a reader without
/// <c>property.read</c> (D15).
/// </summary>
public static partial class NibrsIncidentCheck
{
    /// <summary>
    /// The offenses that need property (errors 074, 076 and 077): the crimes against property, 100 Kidnapping/Abduction,
    /// the drug offenses (35A, 35B) and the gambling offenses (39A to 39D). The federal and tribal codes on the FBI's lists
    /// are left out, as everywhere in the check. 076's printed list leaves out the crimes against property (the skill's
    /// VERIFY); it is read as 074's list (specification 1.10N, Risks 1).
    /// </summary>
    internal static readonly IReadOnlySet<string> PropertyOffenses = new HashSet<string>(
    [
        "120", "200", "210", "220", "23A", "23B", "23C", "23D", "23E", "23F", "23G", "23H", "240", "250",
        "26A", "26B", "26C", "26D", "26E", "26F", "26G", "270", "280", "290", "510",
        "100", "35A", "35B", "39A", "39B", "39C", "39D",
    ], StringComparer.Ordinal);

    /// <summary>
    /// The offenses error 081 allows 1 = None for when completed. Every offense in <see cref="PropertyOffenses"/> allows
    /// None when attempted (the 081 table in the skill's <c>data-elements-1-22.md</c>). 081's printed None list leaves out
    /// 23H All Other Larceny, though its Unknown list has 23H attempted and 077 asks None or Unknown of every attempted
    /// property offense; that is read as a printing omission, so an attempted 23H takes None (specification 1.10N, Risks 1,
    /// a question for DPS).
    /// </summary>
    internal static readonly IReadOnlySet<string> CompletedNoneOffenses =
        new HashSet<string>(["100", "220", "280", "35A", "35B", "510"], StringComparer.Ordinal);

    /// <summary>
    /// The offenses error 081 allows 8 = Unknown for when completed. Every offense in <see cref="PropertyOffenses"/> allows
    /// Unknown when attempted.
    /// </summary>
    internal static readonly IReadOnlySet<string> CompletedUnknownOffenses =
        new HashSet<string>(["100", "220", "510"], StringComparer.Ordinal);

    /// <summary>
    /// DE 7 as the property rules read it: C = Completed, or U = Unfounded, which the FBI's property tables do not list
    /// and which counts as completed until the state program says otherwise (specification 1.10N, D21; owner decision 3).
    /// </summary>
    internal static bool CountsAsCompleted(string? attemptedCompleted) => attemptedCompleted is "C" or "U";

    /// <summary>DE 7 A = Attempted.</summary>
    internal static bool IsAttempted(string? attemptedCompleted) => attemptedCompleted == "A";

    /// <summary>The segment every property finding is in; the view reduces findings in it for a reader without <c>property.read</c> (D15).</summary>
    public const string PropertySegment = "Property";

    /// <summary>DE 15 38 = Vehicle Parts/Accessories, which may be recovered after a stolen vehicle (072, 084).</summary>
    internal const string VehicleParts = "38";

    /// <summary>The offenses that let property be recovered without being stolen in the incident (072, 084): 250 and 280.</summary>
    internal static readonly IReadOnlySet<string> RecoveredWithoutTheftOffenses = new HashSet<string>(["250", "280"], StringComparer.Ordinal);

    private static readonly string[] Larcenies = ["23A", "23B", "23C", "23D", "23E", "23F", "23G", "23H"];
    private static readonly string[] Frauds = ["26A", "26B", "26C", "26D", "26E", "26F", "26G"];
    private static readonly string[] Gambling = ["39A", "39B", "39C", "39D"];

    /// <summary>
    /// Error 078's eight lists: the loss types a completed offense needs one of (the federal codes left out). 1 = None and
    /// 8 = Unknown come from the offense's answer (D8).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> CompletedOffenseLossTypes = BuildCompletedOffenseLossTypes();

    /// <summary>Error 081's second table: the offenses whose completion allows each loss type 2 to 7 (the federal codes left out).</summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> LossTypeOffenses = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        [NibrsCodes.LossBurned] = Set("200"),
        [NibrsCodes.LossCounterfeited] = Set("250"),
        [NibrsCodes.LossDamaged] = Set("290"),
        [NibrsCodes.LossRecovered] = Set(["510", "220", "250", "270", "210", .. Frauds, "100", .. Larcenies, "240", "120", "280"]),
        [NibrsCodes.LossSeized] = Set(["250", "35A", "35B", .. Gambling]),
        [NibrsCodes.LossStolen] = Set(["510", "220", "270", "210", .. Frauds, "100", .. Larcenies, "240", "120"]),
    };

    private static IReadOnlySet<string> Set(params string[] codes) => new HashSet<string>(codes, StringComparer.Ordinal);

    private static Dictionary<string, IReadOnlySet<string>> BuildCompletedOffenseLossTypes()
    {
        const string none = NibrsCodes.LossNone, burned = NibrsCodes.LossBurned, counterfeited = NibrsCodes.LossCounterfeited,
            damaged = NibrsCodes.LossDamaged, recovered = NibrsCodes.LossRecovered, seized = NibrsCodes.LossSeized,
            stolen = NibrsCodes.LossStolen, unknown = NibrsCodes.LossUnknown;
        var lists = new (string[] Offenses, IReadOnlySet<string> LossTypes)[]
        {
            (["280"], Set(none, recovered)),
            (["100", "220", "510"], Set(none, recovered, stolen, unknown)),
            (["35A", "35B"], Set(none, seized)),
            (["200"], Set(burned)),
            (["250"], Set(counterfeited, recovered, seized)),
            (["290"], Set(damaged)),
            (["120", "210", .. Larcenies, "240", .. Frauds, "270"], Set(recovered, stolen)),
            (Gambling, Set(seized)),
        };
        var map = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);
        foreach (var (offenses, lossTypes) in lists)
        {
            foreach (var code in offenses)
                map[code] = lossTypes;
        }

        return map;
    }

    // ---------------------------------------------------------------------
    // The rules (1.10N PR 4a)
    // ---------------------------------------------------------------------

    /// <summary>
    /// The Property Segment's rules, on the segments the projection reports (<see cref="NibrsPropertySegments.Build"/>), so
    /// the check and the report cannot disagree. Runs only once the loader has set <see cref="NibrsCheckContext.Property"/>
    /// (D11). A blank DE 7 is 201's finding: it neither makes nor clears a property finding (it allows what A or C would).
    /// </summary>
    private static void CheckProperty(Incident incident, NibrsCheckContext context, List<NibrsFinding> findings)
    {
        if (context.Property is not { } entries)
            return;

        var offenses = incident.Offenses;
        var propertyOffenses = offenses.Where(o => PropertyOffenses.Contains(o.OffenseCode)).ToList();
        var segments = NibrsPropertySegments.Build(incident, entries, context.DrugPriorityList);
        var local = context.LocalPropertyList;
        var allAttempted = propertyOffenses.Count > 0 && propertyOffenses.All(o => IsAttempted(o.AttemptedCompleted));
        var drugCase = offenses.Any(o => o.OffenseCode == NibrsPropertySegments.DrugViolations && CountsAsCompleted(o.AttemptedCompleted));
        var anyDrugOffense = offenses.Any(o => o.OffenseCode == NibrsPropertySegments.DrugViolations);
        var itemSegments = segments.Where(s => PropertyInvolvementRoles.OfficialLossTypes.Contains(s.LossType)).ToList();

        void AddDescription(string number, NibrsPropertySegment segment, NibrsPropertyDescription description, string message)
        {
            var items = NibrsPropertySegments.EntriesOf(segment, description, entries);
            Add(findings, number, PropertySegment, items.FirstOrDefault()?.InvolvementId,
                $"{LossLabel(segment.LossType)}, {DescriptionLabel(description.Code)}{ItemsSuffix(items)}", message);
        }

        void AddSegment(string number, NibrsPropertySegment segment, string message)
        {
            var items = entries.Where(e => e.LossType == segment.LossType).OrderBy(e => e.ItemNumber).ToList();
            Add(findings, number, PropertySegment, items.FirstOrDefault()?.InvolvementId,
                $"{LossLabel(segment.LossType)}{ItemsSuffix(items)}", message);
        }

        // 074: an offense that involves property and no Property Segment at all (the incident's property, or an answer).
        if (segments.Count == 0)
        {
            foreach (var offense in propertyOffenses)
            {
                Add(findings, "074", PropertySegment, offense.Id, OffenseLabel(offense),
                    $"{OffenseLabel(offense)} involves property, and the report has none in a NIBRS role. "
                    + (IsAttempted(offense.AttemptedCompleted)
                        ? "An attempt takes nothing: answer None or Unknown on the offense."
                        : $"Add the property it involved in its role ({LossTypesFor(offense)}){AnswerHint(offense)}.{LocalHint(local)}"));
            }

            return;
        }

        // 076: segments, but no offense on the incident involves property. Only items make them: an answer on an offense
        // that does not use property is never reported (D8). The value rules below still run, as the FBI's would.
        if (propertyOffenses.Count == 0)
        {
            foreach (var segment in itemSegments)
            {
                AddSegment("076", segment,
                    $"No offense on this incident involves property ({string.Join(", ", offenses.Select(o => o.OffenseCode).Distinct())}), "
                    + "so NIBRS takes no Property Segment. If the items are held as evidence (a weapon in an assault, for example), "
                    + "give them the Evidence role, which NIBRS does not report; otherwise add the offense they belong to.");
            }
        }

        // 077: every property offense attempted, and property in a loss type 2 to 7: an attempt took nothing.
        if (allAttempted)
        {
            foreach (var segment in itemSegments)
            {
                AddSegment("077", segment,
                    $"Every offense on the incident that involves property is attempted, and an attempt reports None or Unknown, "
                    + $"not property {LossLabel(segment.LossType).ToLowerInvariant()}. If the offense was completed, mark it "
                    + "completed; if the items were only involved, give them a local role such as Evidence, which NIBRS does not report.");
            }
        }

        // 078: a completed property offense with no segment of a loss type it allows.
        var lossTypes = segments.Select(s => s.LossType).ToHashSet(StringComparer.Ordinal);
        foreach (var offense in propertyOffenses.Where(o => CountsAsCompleted(o.AttemptedCompleted)))
        {
            if (!CompletedOffenseLossTypes.TryGetValue(offense.OffenseCode, out var allowed) || allowed.Overlaps(lossTypes))
                continue;
            var seizes = allowed.Contains(NibrsCodes.LossSeized) && !allowed.Contains(NibrsCodes.LossStolen);
            Add(findings, "078", PropertySegment, offense.Id, OffenseLabel(offense),
                $"{OffenseLabel(offense)} is {CompletedLabel(offense)}, so the report needs property {LossTypesFor(offense)} for "
                + $"it{AnswerHint(offense)}."
                + (seizes ? " Seized drugs, drug equipment and gambling property take the Seized role; an item held as Evidence is not reported." : string.Empty)
                + LocalHint(local));
        }

        // 081: an answer the offense's DE 7 does not allow; and a loss type 2 to 7 no completed offense allows. A segment
        // 076 or 077 has already reported is not reported again.
        foreach (var offense in propertyOffenses.Where(o => o.PropertyLoss is NibrsCodes.LossNone or NibrsCodes.LossUnknown))
        {
            if (NibrsOffenseFields.PropertyLossAnswers(offense.OffenseCode, offense.AttemptedCompleted).Any(c => c.Code == offense.PropertyLoss))
                continue;
            Add(findings, "081", PropertySegment, offense.Id, OffenseLabel(offense),
                $"{OffenseLabel(offense)} is answered {LossLabel(offense.PropertyLoss!)}, which {offense.OffenseCode} does not "
                + $"allow when it is {CompletedLabel(offense)}. Clear the answer and report the property in its role, or correct "
                + "whether the offense was attempted or completed.");
        }

        if (propertyOffenses.Count > 0 && !allAttempted)
        {
            foreach (var segment in itemSegments)
            {
                var allowedBy = LossTypeOffenses[segment.LossType];
                if (offenses.Any(o => allowedBy.Contains(o.OffenseCode)
                                      && (CountsAsCompleted(o.AttemptedCompleted) || string.IsNullOrEmpty(o.AttemptedCompleted))))
                    continue;
                AddSegment("081", segment,
                    $"Property {LossLabel(segment.LossType).ToLowerInvariant()} needs a completed offense that reports it "
                    + $"({string.Join(", ", allowedBy.Order(StringComparer.Ordinal))}), and this incident has none. "
                    + (segment.LossType == NibrsCodes.LossSeized
                        ? "If the items are held as evidence (a weapon in an assault, for example), give them the Evidence role, which NIBRS does not report."
                        : "Correct the items' role, or the offense or whether it was completed."));
            }
        }

        var stolen = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossStolen);
        var recovered = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossRecovered);
        var recoveredWithoutTheft = offenses.Any(o => RecoveredWithoutTheftOffenses.Contains(o.OffenseCode));
        var stolenVehicles = stolen?.Descriptions.Where(d => NibrsCodes.MotorVehicleDescriptions.Contains(d.Code)).ToList() ?? [];

        // 072: a recovered description with no stolen description of the same code, except with 250 or 280 on the incident
        // and 38 recovered after a stolen vehicle.
        if (recovered is not null && !recoveredWithoutTheft)
        {
            var stolenCodes = stolen?.Descriptions.Select(d => d.Code).ToHashSet(StringComparer.Ordinal) ?? [];
            foreach (var description in recovered.Descriptions)
            {
                if (stolenCodes.Contains(description.Code) || (description.Code == VehicleParts && stolenVehicles.Count > 0))
                    continue;
                AddDescription("072", recovered, description,
                    "Property reported recovered must also be reported stolen in this incident, under the same description. "
                    + "If the theft is on another of the agency's incidents, record the recovery on that incident; otherwise add the "
                    + "stolen item here, or correct the recovered item's description.");
            }
        }

        // 073: DE 19 more than DE 18 (blank counts as none).
        if (recovered?.RecoveredVehicles is { } recoveredCount && recoveredCount > (stolen?.StolenVehicles ?? 0))
        {
            var recoveredItems = VehicleEntries(entries, NibrsCodes.LossRecovered);
            var stolenItems = VehicleEntries(entries, NibrsCodes.LossStolen);
            Add(findings, "073", PropertySegment, recoveredItems.FirstOrDefault()?.InvolvementId,
                $"Recovered vehicles{ItemsSuffix(recoveredItems)}",
                $"{Count(recoveredCount, "vehicle is", "vehicles are")} reported recovered but {stolen?.StolenVehicles ?? 0} stolen"
                + (stolenItems.Count > 0 ? $" ({Items(stolenItems.Select(e => e.ItemNumber))})" : string.Empty)
                + ". A vehicle reported recovered must also be reported stolen in this incident; if it was stolen in another of "
                + "the agency's incidents, record the recovery on that incident.");
        }

        // 084: a recovered description worth more than the stolen one of the same code; 38 recovered with no 38 stolen, after
        // a stolen vehicle, against the stolen vehicles' total (the case 072 lets through). Blank values are 301's and 356's.
        if (recovered is not null && stolen is not null && !recoveredWithoutTheft)
        {
            var stolenValues = stolen.Descriptions.ToDictionary(d => d.Code, d => d.Value, StringComparer.Ordinal);
            // A stolen vehicle with no value is 301's, so the parts are not compared until every vehicle has one.
            long? vehiclesValue = stolenVehicles.All(d => d.Value is not null) ? stolenVehicles.Sum(d => d.Value!.Value) : null;
            foreach (var description in recovered.Descriptions)
            {
                if (description.Value is not { } value)
                    continue;
                var againstVehicles = description.Code == VehicleParts && stolenVehicles.Count > 0 && !stolenValues.ContainsKey(VehicleParts);
                var bound = againstVehicles ? vehiclesValue : stolenValues.GetValueOrDefault(description.Code);
                if (bound is not { } stolenValue || value <= stolenValue)
                    continue;
                AddDescription("084", recovered, description,
                    $"Recovered at {Dollars(value)}, more than the {Dollars(stolenValue)} reported stolen "
                    + (againstVehicles ? "as vehicles" : "under the same description")
                    + ". A recovery cannot be worth more than the theft: correct either value"
                    + (stolenValue == NibrsPropertySegments.UnknownValue ? " (a theft of unknown value is reported as $1)." : "."));
            }
        }

        // 301, 356 and 382: DE 16 blank (D3), and DE 20 to 22 missing for seized drugs in a drug case.
        foreach (var segment in itemSegments)
        {
            foreach (var description in segment.Descriptions.Where(d => d.Value is null))
            {
                var isDrugs = description.Code == NibrsCodes.PropertyDrugs;
                if (isDrugs && drugCase && segment.LossType == NibrsCodes.LossSeized)
                    continue; // D3: reported by DE 20 to 22 instead (383).

                if (isDrugs && !anyDrugOffense)
                {
                    AddDescription("382", segment, description,
                        "No value is recorded for these drugs, and no 35A is on the incident. Only seized drugs with a completed 35A "
                        + "are reported without a value (by drug type and quantity); record the value on the items, or mark it unknown "
                        + "(reported as $1).");
                }
                else if (segment.LossType == NibrsCodes.LossRecovered && description.DateRecovered is { } on)
                {
                    AddDescription("356", segment, description,
                        $"Recovered on {on:yyyy-MM-dd} with no value recorded. Record the recovered value on the items, or mark it "
                        + "unknown (reported as $1).");
                }
                else
                {
                    AddDescription("301", segment, description,
                        $"No value is recorded, and NIBRS needs one for property {LossLabel(segment.LossType).ToLowerInvariant()}. "
                        + "Record the value on the items, or mark it unknown (reported as $1).");
                }
            }

            if (drugCase && segment.LossType == NibrsCodes.LossSeized && segment.Drugs.Count == 0
                && segment.Descriptions.FirstOrDefault(d => d.Code == NibrsCodes.PropertyDrugs) is { } drugs)
            {
                AddDescription("301", segment, drugs,
                    "A completed 35A reports its seized drugs by drug type, quantity and measurement, and these items have no drug "
                    + "lines. Add the drug lines on the items.");
            }
        }
    }

    private static IReadOnlyList<NibrsPropertyEntry> VehicleEntries(IReadOnlyList<NibrsPropertyEntry> entries, string lossType) =>
        entries.Where(e => e.LossType == lossType && NibrsCodes.MotorVehicleDescriptions.Contains(e.DescriptionCode))
            .OrderBy(e => e.ItemNumber)
            .ToList();

    /// <summary>A loss type as messages name it: the role's word ("Stolen", "Recovered"), or DE 14's meaning.</summary>
    private static string LossLabel(string lossType) => lossType == NibrsCodes.LossStolen
        ? "Stolen"
        : NibrsCodes.PropertyLossType.MeaningOf(lossType) ?? lossType;

    private static string DescriptionLabel(string code) =>
        NibrsCodes.PropertyDescription.MeaningOf(code) is { } meaning ? $"{code} {meaning}" : code;

    private static string ItemsSuffix(IReadOnlyList<NibrsPropertyEntry> items) =>
        items.Count == 0 ? string.Empty : $": {Items(items.Select(e => e.ItemNumber))}";

    /// <summary>"item 1", "items 1 and 3", "items 1, 2 and 3".</summary>
    private static string Items(IEnumerable<int> numbers)
    {
        var list = numbers.Distinct().Order().Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        return list.Count switch
        {
            0 => string.Empty,
            1 => $"item {list[0]}",
            _ => $"items {string.Join(", ", list.Take(list.Count - 1))} and {list[^1]}",
        };
    }

    private static string Dollars(long value) => "$" + value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    private static string CompletedLabel(IncidentOffense offense) =>
        offense.AttemptedCompleted == "U" ? "unfounded (read as completed)" : IsAttempted(offense.AttemptedCompleted) ? "attempted" : "completed";

    /// <summary>The item roles the offense allows when completed (078), as words: "Stolen or Recovered".</summary>
    private static string LossTypesFor(IncidentOffense offense)
    {
        var allowed = CompletedOffenseLossTypes.TryGetValue(offense.OffenseCode, out var set)
            ? set.Where(PropertyInvolvementRoles.OfficialLossTypes.Contains).OrderByDescending(c => c, StringComparer.Ordinal).Select(LossLabel).ToList()
            : [];
        return allowed.Count switch
        {
            0 => "its role",
            1 => allowed[0],
            _ => string.Join(", ", allowed.Take(allowed.Count - 1)) + " or " + allowed[^1],
        };
    }

    /// <summary>", or answer None or Unknown on the offense" where its DE 7 allows an answer (081), otherwise nothing.</summary>
    private static string AnswerHint(IncidentOffense offense)
    {
        var answers = NibrsOffenseFields.PropertyLossAnswers(offense.OffenseCode, offense.AttemptedCompleted).Select(c => LossLabel(c.Code)).ToList();
        return answers.Count == 0 ? string.Empty : $", or answer {string.Join(" or ", answers)} on the offense";
    }

    /// <summary>D18: the items held in a local role, which NIBRS never reports and which are the usual cause of 074 and 078.</summary>
    private static string LocalHint(IReadOnlyList<NibrsLocalPropertyEntry> local)
    {
        if (local.Count == 0)
            return string.Empty;
        var named = local.OrderBy(e => e.ItemNumber).Select(e => $"item {e.ItemNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)} ({e.Role})").Distinct().ToList();
        var list = named.Count == 1 ? named[0] : string.Join(", ", named.Take(named.Count - 1)) + " and " + named[^1];
        return $" {char.ToUpperInvariant(list[0])}{list[1..]} {(named.Count == 1 ? "is" : "are")} held in a local role, which NIBRS does "
               + "not report: if the offense involved them, give them its role instead.";
    }
}
