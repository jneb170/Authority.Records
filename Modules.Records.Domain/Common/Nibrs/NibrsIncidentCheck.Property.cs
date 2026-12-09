using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The Property Segment's offense tables and rules (roadmap 1.10N). The derivation of the segments
/// (<see cref="NibrsPropertySegments"/>) and the entry screens (<see cref="NibrsOffenseFields"/>) read the tables; the rules
/// check the segments the projection reports (PR 4a: 072, 073, 074, 076, 077, 078, 081, 084, 301, 356 and 382; PR 4b: 305,
/// 306, 351, 358, 387, 390, 392 and the warnings 1302 to 1343; PR 4c: the RMS checks RMS-012 to RMS-020; PR 5b: the Texas
/// drug seizure edits T-825, T-842 and T-843). A finding about a description names the loss type, the code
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

        void AddDescription(string number, NibrsPropertySegment segment, NibrsPropertyDescription description, string message) =>
            AddPropertyDescription(findings, entries, number, segment, description, message);

        void AddSegment(string number, NibrsPropertySegment segment, string message) =>
            AddPropertySegment(findings, entries, number, segment, message);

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

            // RMS-019 matters most here: the property may be on a linked arrest or citation. The other RMS checks need a segment.
            CheckPropertyRms(incident, context, segments, entries, findings);
            // T-842 too: fields and gardens entered with no property at all carry no marijuana.
            CheckPropertyTexas(incident, context, segments, entries, findings);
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
            var seizes = offense.OffenseCode is "35A" or "35B" || Gambling.Contains(offense.OffenseCode);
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

        // The other errors and the warnings (PR 4b), on the same segments. With none, 074 above has returned: each of them
        // needs a segment.
        CheckPropertyDetails(incident, context, segments, entries, findings);
        CheckPropertyWarnings(incident, segments, entries, findings);
        CheckPropertyRms(incident, context, segments, entries, findings);
        CheckPropertyTexas(incident, context, segments, entries, findings);
    }

    // ---------------------------------------------------------------------
    // The other errors (1.10N PR 4b)
    // ---------------------------------------------------------------------

    /// <summary>DE 15 11 = Drug/Narcotic Equipment (error 387).</summary>
    internal const string DrugEquipment = "11";

    /// <summary>
    /// The descriptions whose DE 16 may be $0 (error 351): the five the FBI fixes at $0 (391, applied by
    /// <see cref="NibrsPropertySegments.FixedValues"/>) and 77 Other, where $0 is optional.
    /// </summary>
    internal static readonly IReadOnlySet<string> ZeroValueDescriptions = Set("09", "22", "48", "65", "66", NibrsPropertySegments.OtherDescription);

    private static readonly string[] Structures = ["29", "30", "31", "32", "33", "34", "35"];

    /// <summary>
    /// Error 390's Table 3-28: the descriptions each listed crime against property cannot have stolen or recovered, as the
    /// skill's <c>data-elements-1-22.md</c> transcribes it (every row is "not allowed"). An offense not listed takes any
    /// description, and its presence bypasses the edit.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> IllogicalDescriptions = BuildIllogicalDescriptions();

    private static Dictionary<string, IReadOnlySet<string>> BuildIllogicalDescriptions()
    {
        string[] vehicles = [.. NibrsCodes.MotorVehicleDescriptions.Order(StringComparer.Ordinal)];
        var pocket = Set(["01", "03", "04", "05", "12", "15", "18", "24", "28", .. Structures, "37", "39", "66", "78"]);
        var shoplifting = Set(["01", "03", "05", "12", "15", "18", "24", "28", .. Structures, "37", "39"]);
        var vehiclesAndStructures = Set([.. vehicles, .. Structures]);
        return new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["220"] = Set(Structures), ["240"] = Set(Structures),
            ["23A"] = pocket, ["23B"] = pocket,
            ["23C"] = shoplifting,
            ["23D"] = vehiclesAndStructures, ["23E"] = vehiclesAndStructures, ["23F"] = vehiclesAndStructures, ["23G"] = vehiclesAndStructures,
            ["23H"] = Set(vehicles),
        };
    }

    /// <summary>
    /// The crimes against property on the incident when every one is in Table 3-28, in code order, so error 390 reads them;
    /// otherwise none (no such offense, or one the table does not list, which bypasses the edit).
    /// </summary>
    private static IReadOnlyList<string> Table328Offenses(Incident incident)
    {
        var codes = incident.Offenses.Where(o => o.Offense.CrimeAgainst == "Property").Select(o => o.OffenseCode)
            .Distinct().Order(StringComparer.Ordinal).ToList();
        return codes.All(IllogicalDescriptions.ContainsKey) ? codes : [];
    }

    /// <summary>A description error 390 reports: illogical for every one of <paramref name="offenses"/> (<see cref="Table328Offenses"/>).</summary>
    private static bool IsIllogical(IReadOnlyList<string> offenses, string code) =>
        offenses.Count > 0 && offenses.All(c => IllogicalDescriptions[c].Contains(code));

    /// <summary>
    /// 305, 306, 351, 358, 387, 390 and 392 (specification 1.10N, "The rules (PR 4)"), on the segments the projection reports.
    /// The "Construction" rows hold by how <see cref="NibrsPropertySegments.Build"/> derives the segments, and 367 is the
    /// property save's (1.10).
    /// </summary>
    private static void CheckPropertyDetails(Incident incident, NibrsCheckContext context, IReadOnlyList<NibrsPropertySegment> segments,
        IReadOnlyList<NibrsPropertyEntry> entries, List<NibrsFinding> findings)
    {
        var offenses = incident.Offenses;
        var propertyOffenseCodes = offenses.Where(o => PropertyOffenses.Contains(o.OffenseCode)).Select(o => o.OffenseCode).Distinct().ToList();
        var stolen = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossStolen);
        var recovered = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossRecovered);
        var seized = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossSeized);
        var none = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossNone);

        // 305: DE 17, the description's earliest recovery (D4), earlier than DE 3 or after today. The FBI rejects only a date
        // past the submission month; "after today" is the check's reading, as for its other dates (105, 705). The finding
        // names the items whose date is wrong, not every item of the description.
        foreach (var description in recovered?.Descriptions ?? [])
        {
            if (description.DateRecovered is not { } on)
                continue;
            var items = NibrsPropertySegments.EntriesOf(recovered!, description, entries);
            if (on > context.Today)
            {
                AddPropertyDescription(findings, entries, "305", recovered!, description,
                    $"Recovered on {on:yyyy-MM-dd}, which is after today. Correct the recovery date on the items.",
                    items.Where(e => e.InvolvedOn > context.Today).ToList());
            }
            else if (context.IncidentDate is { } occurred && on < occurred)
            {
                AddPropertyDescription(findings, entries, "305", recovered!, description,
                    $"Recovered on {on:yyyy-MM-dd}, before "
                    + (context.IsReportDate
                        ? $"the date the report was taken ({occurred:yyyy-MM-dd}), which NIBRS reports as the incident date (DE 3) while when it occurred is unknown"
                        : $"the incident date ({occurred:yyyy-MM-dd}, DE 3)")
                    + ". Property is recovered on or after the incident: correct the recovery date on the items, or the incident date. "
                    + "If the theft is on another of the agency's incidents, record the recovery on that incident.",
                    items.Where(e => e.InvolvedOn < occurred).ToList());
            }
        }

        // 306: among the drug entries reported (D6), a drug type twice in one measurement category (DU and NP of one drug,
        // which only two items can hold), or U in more than one entry. Every other duplicate holds by construction. Only Segment
        // 3's entries: a pair Texas Segment 8 carries an entry of is T-825's (CheckPropertyTexas).
        if (seized is not null)
        {
            foreach (var duplicate in DrugDuplicates(seized.Drugs))
            {
                AddDrugDuplicate(findings, entries, "306", duplicate,
                    duplicate[0].DrugType == NibrsCodes.DrugUnknown
                        ? "and NIBRS takes U only once"
                        : "and NIBRS takes a drug type only once in each measurement category");
            }
        }

        // 351: $0 for a description other than the five the FBI fixes at $0 and 77 Other.
        foreach (var segment in segments.Where(s => PropertyInvolvementRoles.OfficialLossTypes.Contains(s.LossType)))
        {
            foreach (var description in segment.Descriptions.Where(d => d.Value == 0 && !ZeroValueDescriptions.Contains(d.Code)))
            {
                AddPropertyDescription(findings, entries, "351", segment, description,
                    "Reported at $0, and NIBRS takes $0 only for credit/debit cards, nonnegotiable instruments, documents and identity "
                    + "(09, 22, 48, 65, 66) and 77 Other. Record the value on the items, or mark it unknown (reported as $1).");
            }
        }

        // 358: a completed 240 with a Stolen segment that counts no vehicle (DE 18 blank: D5 counts only vehicle codes). The
        // FBI's text asks DE 18 only of C, so an unfounded 240 is not read as completed here (D21 names 074 to 081).
        if (stolen is { StolenVehicles: null }
            && offenses.FirstOrDefault(o => o.OffenseCode == NibrsPropertySegments.MotorVehicleTheft && o.AttemptedCompleted == "C")
                is { } vehicleTheft)
        {
            Add(findings, "358", PropertySegment, vehicleTheft.Id, OffenseLabel(vehicleTheft),
                $"{OffenseLabel(vehicleTheft)} is completed, so the report gives the number of vehicles stolen, and no "
                + "stolen item is a vehicle (03, 05, 24, 28 or 37). Report the stolen vehicle in the Stolen role under its vehicle "
                + "description; if only its contents or parts were taken, the offense is 23F or 23G, and if no vehicle was taken, mark "
                + "the 240 attempted.");
        }

        // 387: seized drug equipment (11) when 35A is the only offense that involves property (so no 35B); seized drugs (10)
        // when 35B is. The FBI's text names the offenses whatever their DE 7.
        if (seized is not null && propertyOffenseCodes is [var only] && only is NibrsPropertySegments.DrugViolations or "35B")
        {
            var drugOffense = only == NibrsPropertySegments.DrugViolations;
            var code = drugOffense ? DrugEquipment : NibrsCodes.PropertyDrugs;
            if (seized.Descriptions.FirstOrDefault(d => d.Code == code) is { } description)
            {
                AddPropertyDescription(findings, entries, "387", seized, description,
                    drugOffense
                        ? "Drug equipment is reported seized, and the only offense that involves property is a 35A Drug/Narcotic "
                          + "Violation. Seized drug equipment is reported with a 35B Drug Equipment Violation: add the 35B if the "
                          + "equipment was part of the offense; otherwise give the items a local role such as Evidence, which NIBRS does not report."
                        : "Drugs are reported seized, and the only offense that involves property is a 35B Drug Equipment Violation. "
                          + "Seized drugs are reported with a 35A Drug/Narcotic Violation: add the 35A if the drugs were part of the "
                          + "offense; otherwise give the items a local role such as Evidence, which NIBRS does not report.");
            }
        }

        // 390: a stolen or recovered description illogical for every crime against property on the incident (Table 3-28),
        // skipped when one of them is not in the table.
        var againstProperty = Table328Offenses(incident);
        if (againstProperty.Count > 0)
        {
            foreach (var segment in new[] { stolen, recovered }.OfType<NibrsPropertySegment>())
            {
                foreach (var description in segment.Descriptions.Where(d => IsIllogical(againstProperty, d.Code)))
                {
                    AddPropertyDescription(findings, entries, "390", segment, description,
                        $"NIBRS does not accept {DescriptionLabel(description.Code)} {LossLabel(segment.LossType).ToLowerInvariant()} in "
                        + $"{string.Join(" or ", againstProperty)} (the FBI's table of illogical property descriptions). Correct the "
                        + "item's description, or the offense"
                        + (NibrsCodes.MotorVehicleDescriptions.Contains(description.Code)
                            ? ": a vehicle taken is reported with a 240 Motor Vehicle Theft."
                            : "."));
                }
            }
        }

        // 392: a 35A reported with None and no drug types, when every offense is 35A. The FBI's exception is any other offense,
        // so a 35A beside an assault is not reported. The derived None of an attempted 35A (D9) counts: the report says None.
        if (none is { Drugs.Count: 0 } && offenses.Count > 0 && offenses.All(o => o.OffenseCode == NibrsPropertySegments.DrugViolations))
        {
            var drugs = offenses[0];
            Add(findings, "392", PropertySegment, drugs.Id, OffenseLabel(drugs),
                $"{OffenseLabel(drugs)} reports no drugs seized (None), and NIBRS then needs the types of the drugs involved that were not "
                + "seized (destroyed, consumed, or used in an undercover purchase, for example). "
                + (drugs.PropertyLoss != NibrsCodes.LossNone
                    ? "Answer None on the offense and add them."
                    : entries.Any(e => e.LossType == NibrsCodes.LossSeized && e.DescriptionCode == NibrsCodes.PropertyDrugs)
                        ? "Add them to the offense's answer; if the drugs on the report were seized in this offense and none was "
                          + "destroyed or used, clear the answer instead."
                        : "Add them to the offense's answer."));
        }
    }

    // ---------------------------------------------------------------------
    // The warnings (1.10N PR 4b)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Warning 1305's list: the descriptions improbable stolen from a coin-operated machine (23E, which only the warning's
    /// title names). The skill's transcription ends the list at 72 at a page break and marks it VERIFY, so it may be longer.
    /// </summary>
    internal static readonly IReadOnlySet<string> CoinMachineImprobable = Set(
        ["01", "03", "05", "12", "13", "15", "18", "24", "28", .. Structures, "37", "39", "43", "47", "49", "64", "65", "66", "67", "68",
         "69", "71", "72"]);

    /// <summary>Warning 1306's structures: 29 to 33 (the warning names neither 34 Storage nor 35 Other).</summary>
    internal static readonly IReadOnlySet<string> LarcenyStructures = Set("29", "30", "31", "32", "33");

    /// <summary>Warning 1316's drug types: A Crack Cocaine, B Cocaine, E Marijuana, usually weighed.</summary>
    internal static readonly IReadOnlySet<string> WeighedDrugTypes = Set("A", "B", "E");

    /// <summary>
    /// The FBI's property warnings (1302 to 1343; 383 holds by construction and 1307's code 99 is not in DE 15's list), on the
    /// segments the projection reports. A warning never makes the report rejected; it asks the clerk to check the data.
    /// </summary>
    private static void CheckPropertyWarnings(Incident incident, IReadOnlyList<NibrsPropertySegment> segments,
        IReadOnlyList<NibrsPropertyEntry> entries, List<NibrsFinding> findings)
    {
        var offenses = incident.Offenses;
        var codes = offenses.Select(o => o.OffenseCode).ToHashSet(StringComparer.Ordinal);
        var propertyOffenses = offenses.Where(o => PropertyOffenses.Contains(o.OffenseCode)).ToList();
        var larcenies = Larcenies.Where(codes.Contains).ToList();
        var stolen = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossStolen);
        var recovered = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossRecovered);
        var seized = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossSeized);
        var stolenDescriptions = stolen?.Descriptions ?? [];
        var table328 = Table328Offenses(incident);

        // 1304, 1305 and 1306 leave out a description error 390 already rejects: "not accepted" beside "uncommon" is noise.
        void Stolen(string number, Func<NibrsPropertyDescription, bool> matches, Func<NibrsPropertyDescription, string> message)
        {
            foreach (var description in stolenDescriptions.Where(d => matches(d) && !IsIllogical(table328, d.Code)))
                AddPropertyDescription(findings, entries, number, stolen!, description, message(description));
        }

        // 1302: burned 77 Other at $10,000 or more.
        if (segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossBurned) is { } burned)
        {
            foreach (var other in burned.Descriptions.Where(d => d.Code == NibrsPropertySegments.OtherDescription && d.Value >= 10_000))
            {
                AddPropertyDescription(findings, entries, "1302", burned, other,
                    $"Reported burned as 77 Other at {Dollars(other.Value!.Value)}, and the FBI checks 77 at $10,000 or more. Record the "
                    + "items that fit a specific description under it (ten descriptions are reported, the rest as 77).");
            }
        }

        // 1304: a larceny with an aircraft stolen.
        if (larcenies.Count > 0)
        {
            Stolen("1304", d => d.Code == "01", _ =>
                $"An aircraft is reported stolen in a larceny ({string.Join(", ", larcenies)}), which is uncommon. Check the item's "
                + "description and the offense.");
        }

        // 1305: a theft from a coin-operated machine with property it improbably holds.
        if (codes.Contains("23E"))
        {
            Stolen("1305", d => CoinMachineImprobable.Contains(d.Code), d =>
                $"{DescriptionLabel(d.Code)} is reported stolen in a theft from a coin-operated machine (23E), which the FBI finds "
                + "improbable. Check the item's description and the offense.");
        }

        // 1306: a larceny with a structure stolen.
        if (larcenies.Count > 0)
        {
            Stolen("1306", d => LarcenyStructures.Contains(d.Code), _ =>
                $"A structure is reported stolen in a larceny ({string.Join(", ", larcenies)}), which is uncommon. Check the item's "
                + "description: property taken from a building is reported under its own description.");
        }

        // 1308: more than five vehicles stolen.
        if (stolen?.StolenVehicles is { } stolenVehicles && stolenVehicles > 5)
        {
            var vehicles = VehicleEntries(entries, NibrsCodes.LossStolen);
            Add(findings, "1308", PropertySegment, vehicles.FirstOrDefault()?.InvolvementId, $"Stolen vehicles{ItemsSuffix(vehicles)}",
                $"{stolenVehicles} vehicles are reported stolen, and the FBI asks to confirm more than five. Check that each vehicle is "
                + "one item, recorded once.");
        }

        // 1310: 26B with credit/debit cards stolen.
        if (codes.Contains("26B"))
        {
            Stolen("1310", d => d.Code == "09", _ =>
                "Credit/debit cards are reported stolen beside a 26B Credit Card/Automated Teller Machine Fraud, which reports the use "
                + "of the card, not its theft. Report the card stolen only if it was taken in an offense on this incident; report what "
                + "the fraud obtained instead.");
        }

        // 1312: radios, TVs and VCRs stolen in a theft from a motor vehicle or of its parts.
        if (codes.Contains("23F") || codes.Contains("23G"))
        {
            Stolen("1312", d => d.Code == "26", _ =>
                "Radios/TVs/VCRs are reported stolen beside a theft from a motor vehicle or of its parts (23F, 23G). A radio or other "
                + "equipment fixed in the vehicle is 38 Vehicle Parts/Accessories; keep 26 for equipment that was loose in it.");
        }

        // 1314: 35B possessing or concealing (DE 12 P), and the report says no property was involved. The FBI's text names no
        // offense (DE 12 P also goes with 250, 280, 35A, 39C and 370); its title, "Drug equipment violations", is read as 35B, as
        // the specification's row does. P "typically" goes with
        // Recovered or Seized, so the warning is left out when either is reported (a None from another offense's answer).
        if (segments.Any(s => s.LossType == NibrsCodes.LossNone) && recovered is null && seized is null)
        {
            foreach (var equipment in offenses.Where(o => o.OffenseCode == "35B" && o.CriminalActivityCodes.Contains("P")))
            {
                Add(findings, "1314", PropertySegment, equipment.Id, OffenseLabel(equipment),
                    $"{OffenseLabel(equipment)} is reported as possessing/concealing (P) with no property seized (None). Possession "
                    + "usually leaves the equipment seized or recovered: report it in the Seized role, or check the answer and the "
                    + "criminal activity.");
            }
        }

        // 1316: crack, cocaine or marijuana in dosage units, among the drug entries reported.
        foreach (var drug in seized?.Drugs.Where(d => d.Measurement == "DU" && WeighedDrugTypes.Contains(d.DrugType)) ?? [])
        {
            var items = entries
                .Where(e => e.LossType == NibrsCodes.LossSeized && e.DescriptionCode == NibrsCodes.PropertyDrugs
                            && e.DrugLineList.Any(l => l.DrugType == drug.DrugType && l.Measurement == "DU"))
                .OrderBy(e => e.ItemNumber)
                .ToList();
            Add(findings, "1316", PropertySegment, items.FirstOrDefault()?.InvolvementId,
                $"{LossLabel(NibrsCodes.LossSeized)}, {DescriptionLabel(NibrsCodes.PropertyDrugs)}{ItemsSuffix(items)}",
                $"{DrugLabel(drug.DrugType)} is measured in dosage units (DU). It is usually weighed (GM, KG, OZ or LB)"
                + (drug.DrugType == "E" ? ", and marijuana plants are counted (NP)" : string.Empty) + ". Check the measurement on the drug lines.");
        }

        // 1317: every property offense unfounded, and property recovered.
        if (recovered is not null && propertyOffenses.Count > 0 && propertyOffenses.All(o => o.AttemptedCompleted == "U"))
        {
            AddPropertySegment(findings, entries, "1317", recovered,
                "Every offense that involves property is unfounded, and property is reported recovered: if no offense occurred, "
                + "nothing was taken to recover. Check the offenses, or give the items a local role such as Found, which NIBRS does not report.");
        }

        // 1318: 35B with property seized at $1 (unknown value). 88 Pending Inventory is always $1 (D3), which a value recorded
        // on the items cannot change, so it is left out.
        if (codes.Contains("35B") && seized is not null)
        {
            foreach (var description in seized.Descriptions.Where(d => d.Value == NibrsPropertySegments.UnknownValue
                                                                         && !NibrsPropertySegments.FixedValues.ContainsKey(d.Code)))
            {
                AddPropertyDescription(findings, entries, "1318", seized, description,
                    "Reported seized at $1 (value unknown) beside a 35B Drug Equipment Violation. Record the value on the items if it "
                    + "can be estimated.");
            }
        }

        // 1342: a value of $1,000,000 or more.
        foreach (var segment in segments.Where(s => PropertyInvolvementRoles.OfficialLossTypes.Contains(s.LossType)))
        {
            foreach (var description in segment.Descriptions.Where(d => d.Value >= 1_000_000))
            {
                AddPropertyDescription(findings, entries, "1342", segment, description,
                    $"Reported at {Dollars(description.Value!.Value)}, and the FBI checks values of $1,000,000 or more. Confirm the "
                    + "value is in whole dollars (cents entered as dollars multiply it by 100).");
            }
        }

        // 1343: 280 and 240, a vehicle recovered, and no vehicle stolen (072 lets the recovery through with 280).
        if (recovered is not null && codes.Contains("280") && codes.Contains(NibrsPropertySegments.MotorVehicleTheft)
            && !stolenDescriptions.Any(d => NibrsCodes.MotorVehicleDescriptions.Contains(d.Code)))
        {
            foreach (var vehicle in recovered.Descriptions.Where(d => NibrsCodes.MotorVehicleDescriptions.Contains(d.Code)))
            {
                AddPropertyDescription(findings, entries, "1343", recovered, vehicle,
                    "A vehicle is reported recovered beside a 280 Stolen Property Offense and a 240 Motor Vehicle Theft, and no vehicle "
                    + "is reported stolen. If the vehicle was stolen in this incident, report it stolen as well; if it was stolen in "
                    + "another of the agency's incidents, the 240 belongs there.");
            }
        }
    }

    // ---------------------------------------------------------------------
    // The RMS checks (1.10N PR 4c)
    // ---------------------------------------------------------------------

    /// <summary>The most drug entries Texas reports (D19): two in the Property Segment and fourteen in Segment 8 (RMS-017).</summary>
    internal const int TexasMaxDrugEntries = NibrsPropertyDrugs.MaxReported - 1 + NibrsPropertyDrugs.TexasOverflowMax;

    /// <summary>
    /// RMS-012 to RMS-020 (specification 1.10N, "RMS checks"): what the derivation decides that the FBI's rules leave
    /// unnumbered, on the segments the projection reports. Runs also when the incident reports no segment, for RMS-019; the
    /// others need one. RMS-017 runs only where the state profile has the Texas NIBRS addendum, whose Segment 8 carries the
    /// drug entries past the first two (D19).
    /// </summary>
    private static void CheckPropertyRms(Incident incident, NibrsCheckContext context, IReadOnlyList<NibrsPropertySegment> segments,
        IReadOnlyList<NibrsPropertyEntry> entries, List<NibrsFinding> findings)
    {
        var offenses = incident.Offenses;
        var propertyOffenses = offenses.Where(o => PropertyOffenses.Contains(o.OffenseCode)).ToList();
        var itemSegments = segments.Where(s => PropertyInvolvementRoles.OfficialLossTypes.Contains(s.LossType)).ToList();
        var drugCase = offenses.Any(o => o.OffenseCode == NibrsPropertySegments.DrugViolations && CountsAsCompleted(o.AttemptedCompleted));
        var seized = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossSeized);
        var seizedDrugs = seized?.Descriptions.FirstOrDefault(d => d.Code == NibrsCodes.PropertyDrugs);
        var seizedDrugItems = entries
            .Where(e => e.LossType == NibrsCodes.LossSeized && e.DescriptionCode == NibrsCodes.PropertyDrugs)
            .OrderBy(e => e.ItemNumber)
            .ToList();

        // RMS-012: the item's description changed after the report took its copy (D1). DE 15 is the copy's; one finding per item.
        foreach (var segment in itemSegments)
        {
            foreach (var entry in entries.Where(e => e.LossType == segment.LossType).OrderBy(e => e.ItemNumber))
            {
                if (entry.ItemDescriptionCode is not { } live || live == entry.DescriptionCode
                    || DescriptionOf(segment, entry) is not { } description)
                    continue;
                AddPropertyDescription(findings, entries, "RMS-012", segment, description,
                    $"Item {Number(entry.ItemNumber)} is now described as {DescriptionLabel(live)} in the property index, and this report "
                    + $"still reports its copy of the item, {DescriptionLabel(entry.DescriptionCode)}. Refresh the report's copy of the "
                    + "item if the report should report the new description.",
                    [entry]);
            }
        }

        // RMS-013: a completed 35A answered None beside seized drugs (one 35A per incident, 262), when the answer lists no drug
        // types not seized. With them the answer is right: part of the drugs was seized and the rest destroyed or used (D10).
        // An attempted 35A answers None as 077 asks; a blank DE 7 is 201's.
        if (seizedDrugItems.Count > 0)
        {
            foreach (var drugs in propertyOffenses.Where(o => o.OffenseCode == NibrsPropertySegments.DrugViolations
                                                              && o.PropertyLoss == NibrsCodes.LossNone && o.DrugTypesNotSeizedCodes.Count == 0
                                                              && CountsAsCompleted(o.AttemptedCompleted)))
            {
                Add(findings, "RMS-013", PropertySegment, drugs.Id, OffenseLabel(drugs),
                    $"{OffenseLabel(drugs)} is answered None (no drugs seized), but the report has drugs seized "
                    + $"({Items(seizedDrugItems.Select(e => e.ItemNumber))}). Clear the answer if it was given by mistake; if part of the "
                    + "drugs was not seized (destroyed or used, for example), add their drug types to the answer. If the items were not "
                    + "seized in this offense, give them a local role such as Evidence, which NIBRS does not report.");
            }
        }

        foreach (var segment in itemSegments)
        {
            foreach (var description in segment.Descriptions)
            {
                // Seized drugs in a drug case report no value (D3): DE 20 to 22 instead.
                if (drugCase && segment.LossType == NibrsCodes.LossSeized && description.Code == NibrsCodes.PropertyDrugs)
                    continue;
                var described = NibrsPropertySegments.EntriesOf(segment, description, entries);

                // RMS-014: a code with some values known and others unknown or not recorded reports the known total (D3). A
                // folded 77 is read code by code, as D2 totals it; the codes whose value the FBI fixes are RMS-015's.
                var partly = described
                    .Where(e => !NibrsPropertySegments.FixedValues.ContainsKey(e.DescriptionCode))
                    .GroupBy(e => e.DescriptionCode, StringComparer.Ordinal)
                    .Where(g => g.Any(HasRecordedValue) && !g.All(HasRecordedValue))
                    .SelectMany(g => g)
                    .ToList();
                if (partly.Count > 0)
                {
                    var missing = partly.Where(e => !HasRecordedValue(e)).OrderBy(e => e.ItemNumber).ToList();
                    var unknown = missing.Where(e => e.IsValueUnknown).Select(e => e.ItemNumber).ToList();
                    var blank = missing.Where(e => !e.IsValueUnknown).Select(e => e.ItemNumber).ToList();
                    var known = partly.Where(HasRecordedValue).ToList();
                    var parts = new[] { (unknown, "unknown"), (blank, "not recorded") }.Where(p => p.Item1.Count > 0)
                        .Select(p => $"{p.Item2} for {Items(p.Item1)}");
                    AddPropertyDescription(findings, entries, "RMS-014", segment, description,
                        $"The value is {string.Join(", ", parts)} and known for {Items(known.Select(e => e.ItemNumber))}. "
                        + $"NIBRS takes one value per description, so the report counts only their known values "
                        + $"({Dollars(known.Sum(e => e.Value!.Value))}). Record a value or an estimate on the {(missing.Count == 1 ? "item" : "items")} "
                        + "without one if it can be made.",
                        missing);
                }

                // RMS-015: a value recorded on a code whose value the FBI fixes (D3), which the report does not send.
                foreach (var code in described.Where(e => NibrsPropertySegments.FixedValues.TryGetValue(e.DescriptionCode, out var fixedValue)
                                                          && HasRecordedValue(e) && e.Value != fixedValue)
                             .GroupBy(e => e.DescriptionCode, StringComparer.Ordinal))
                {
                    var items = code.OrderBy(e => e.ItemNumber).ToList();
                    var fixedValue = NibrsPropertySegments.FixedValues[code.Key];
                    var pending = code.Key == NibrsPropertySegments.PendingInventory;
                    AddPropertyDescription(findings, entries, "RMS-015", segment, description,
                        $"The FBI fixes the value of {DescriptionLabel(code.Key)} at {Dollars(fixedValue)}"
                        + (pending ? " (unknown until the inventory is done)" : string.Empty)
                        + $", so the report gives that and not the {Dollars(items.Sum(e => e.Value!.Value))} recorded on "
                        + $"{Items(items.Select(e => e.ItemNumber))}. The record keeps the value entered. "
                        + (pending
                            ? "Once the inventory is done, record the items under their own descriptions."
                            : "Nothing needs changing unless the item's description is wrong."),
                        items);
                }

                // RMS-016: a description's total past DE 16's nine digits (302 holds for one item by the save's range).
                if (description.Value is { } value && value > PropertyInvolvement.ValueMax)
                {
                    AddPropertyDescription(findings, entries, "RMS-016", segment, description,
                        $"The items' values total {Dollars(value)}, more than DE 16 holds ({Dollars(PropertyInvolvement.ValueMax)}). Check "
                        + "that the values are in whole dollars (cents entered as dollars multiply them by 100); if they are right, ask "
                        + "the state program how to report the property.");
                }
            }
        }

        // RMS-016: a drug entry's quantity past DE 21's nine digits and three decimals. The entries reported in Segment 3; in
        // Texas, Segment 8 carries the rest (D19), so every seized drug entry is reported.
        var texas = context.State.HasTexasNibrsAddendum;
        var allDrugEntries = NibrsPropertySegments.SeizedDrugEntries(incident, entries);
        if (seized is not null && seizedDrugs is not null)
        {
            foreach (var drug in (texas ? allDrugEntries : seized.Drugs).Where(d => d.Quantity > PropertyInvolvement.DrugQuantityMax))
            {
                var category = NibrsCodes.MeasurementCategory(drug.Measurement);
                AddPropertyDescription(findings, entries, "RMS-016", seized, seizedDrugs,
                    $"{DrugLabel(drug.DrugType)} totals {drug.Quantity!.Value.ToString("N3", System.Globalization.CultureInfo.InvariantCulture)} "
                    + $"{drug.Measurement}, more than DE 21 holds (999,999,999.999). Check the quantities on the drug lines"
                    + (category is "Weight" or "Capacity"
                        ? "; recorded in a larger unit (KG rather than GM, for example), the same amount takes fewer digits."
                        : "."),
                    DrugItems(seizedDrugItems, l => l.DrugType == drug.DrugType
                                                    && (category is "Weight" or "Capacity"
                                                        ? NibrsCodes.MeasurementCategory(l.Measurement) == category
                                                        : l.Measurement == drug.Measurement)));
            }
        }

        // RMS-017 (Texas): more drug entries than Segment 3 and Segment 8 hold together (D19).
        if (texas && allDrugEntries.Count > TexasMaxDrugEntries && seized is not null && seizedDrugs is not null)
        {
            AddPropertyDescription(findings, entries, "RMS-017", seized, seizedDrugs,
                $"The seized drugs make {allDrugEntries.Count} drug entries (one per drug type and measurement category), and Texas "
                + $"reports at most {TexasMaxDrugEntries}: two in the Property Segment and {NibrsPropertyDrugs.TexasOverflowMax} in Segment 8, "
                + "so the rest are not reported. Check the drug lines (a drug recorded in two measurement categories makes two entries), "
                + "and ask DPS how to report the rest.");
        }

        // RMS-018: a drug type partly at the lab (XX) and partly measured, in a drug case: only the measured quantity is
        // reported (D6). Outside Texas a drug type past the first two of more than three entries is only part of the X, so
        // nothing of it is reported and there is nothing to say. The finding names the items holding the XX lines.
        if (drugCase && seized is not null && seizedDrugs is not null)
        {
            var reportedTypes = seized.Drugs.Select(d => d.DrugType).ToHashSet(StringComparer.Ordinal);
            foreach (var drugType in NibrsPropertyDrugs.PartlyAtTheLab(seizedDrugItems.SelectMany(e => e.DrugLineList))
                         .Where(t => texas || reportedTypes.Contains(t)))
            {
                var atTheLab = DrugItems(seizedDrugItems, l => l.DrugType == drugType && l.Measurement == NibrsCodes.MeasurementNotReported);
                AddPropertyDescription(findings, entries, "RMS-018", seized, seizedDrugs,
                    $"{DrugLabel(drugType)} is partly waiting for the lab (XX) and partly measured, so the report gives only the measured "
                    + $"quantity. Update the drug {(atTheLab.Count == 1 ? "line" : "lines")} on {Items(atTheLab.Select(e => e.ItemNumber))} "
                    + "when the lab's results arrive.",
                    atTheLab);
            }
        }

        // RMS-019: property in a NIBRS role on a linked arrest or citation, which NIBRS never reports (D1). Only beside an
        // offense that involves property and is not attempted: otherwise the incident takes no Property Segment (076), or
        // reports None or Unknown (077), and the property is the arrest's or citation's own.
        var linked = context.LinkedRecordPropertyCount;
        if (linked > 0 && propertyOffenses.Any(o => !IsAttempted(o.AttemptedCompleted)))
        {
            // The count stays out of the message: it is taken past the arrests' and citations' restrictions (D12).
            Add(findings, "RMS-019", PropertySegment, null, "Linked arrests and citations",
                "Property on an arrest or citation linked to this incident is in a NIBRS role (stolen, recovered or seized, for "
                + "example), and NIBRS reports only the incident's own property. If the property belongs to an offense on this "
                + "incident, add it to the incident's property as well.");
        }

        // RMS-020: an answer of None or Unknown on a completed offense beside reported items of a loss type the offense allows
        // (078's lists). Only the officer knows whether both are right (D8). An answer 081 rejects, and a 35A answered None
        // beside seized drugs (RMS-013), are reported there; a 35A whose None lists the drugs not seized (D10) answers for those
        // drugs, whatever else was seized (the buyer's cash in a reverse sting, for example). Seized items another drug offense on the incident accounts for by
        // their description (387's reading: drug equipment is the 35B's, drugs the 35A's) are not read against the other, nor
        // the ones 387 reports when the 35A or 35B is the only offense that involves property.
        var codes = offenses.Select(o => o.OffenseCode).ToHashSet(StringComparer.Ordinal);
        var onlyPropertyOffense = propertyOffenses.Select(o => o.OffenseCode).Distinct().Count() == 1;
        foreach (var offense in propertyOffenses.Where(o => (o.PropertyLoss is NibrsCodes.LossNone or NibrsCodes.LossUnknown)
                                                            && CountsAsCompleted(o.AttemptedCompleted)))
        {
            var drugsNone = offense.OffenseCode == NibrsPropertySegments.DrugViolations && offense.PropertyLoss == NibrsCodes.LossNone;
            if (!NibrsOffenseFields.PropertyLossAnswers(offense.OffenseCode, offense.AttemptedCompleted).Any(c => c.Code == offense.PropertyLoss)
                || (drugsNone && (seizedDrugItems.Count > 0 || offense.DrugTypesNotSeizedCodes.Count > 0))
                || !CompletedOffenseLossTypes.TryGetValue(offense.OffenseCode, out var allowed))
                continue;
            var othersCode = offense.OffenseCode switch
            {
                NibrsPropertySegments.DrugViolations when codes.Contains("35B") || onlyPropertyOffense => DrugEquipment,
                "35B" when codes.Contains(NibrsPropertySegments.DrugViolations) || onlyPropertyOffense => NibrsCodes.PropertyDrugs,
                _ => null,
            };
            var items = entries
                .Where(e => allowed.Contains(e.LossType) && PropertyInvolvementRoles.OfficialLossTypes.Contains(e.LossType)
                            && !(e.LossType == NibrsCodes.LossSeized && e.DescriptionCode == othersCode))
                .OrderBy(e => e.ItemNumber)
                .ToList();
            if (items.Count == 0)
                continue;
            var also = items.Select(e => e.LossType).Distinct(StringComparer.Ordinal).OrderByDescending(c => c, StringComparer.Ordinal).ToList();
            Add(findings, "RMS-020", PropertySegment, offense.Id, OffenseLabel(offense),
                $"{OffenseLabel(offense)} is answered {LossLabel(offense.PropertyLoss!)}, but the incident reports property "
                + $"{string.Join(" and ", also.Select(c => LossLabel(c).ToLowerInvariant()))} ({Items(items.Select(e => e.ItemNumber))}), "
                + $"which {offense.OffenseCode} also reports. Clear the answer if the property was found since, or if it belongs to this "
                + "offense; keep it only if the property belongs to another offense on the incident (a burglary where nothing was "
                + "taken beside a theft from a car, for example).");
        }
    }

    // ---------------------------------------------------------------------
    // The Texas drug seizure rules (1.10N PR 5b)
    // ---------------------------------------------------------------------

    /// <summary>
    /// The Texas DPS edits on the drug seizure (specification 1.10N, "Texas Segment 8: drug seizure"), on the drug entries the
    /// report carries: Segment 3's seized drugs and Segment 8's overflow, from <see cref="NibrsPropertySegments.TexasDrugOverflow"/>
    /// as the projection takes it, so the check and the report agree. T-842 and T-843 hold the incident's marijuana fields and
    /// gardens (T4, T5) to the marijuana reported; T-825 is the duplicate 306 cannot see because Segment 8 carries an entry of
    /// it (T-847 read as T-825, the owner's decision of 6 December 2026, open question 5); T-841 is X among a 35A's drug types
    /// not seized, which Segment 8 cannot carry, so the Texas file holds the report (1.15 PR 7). Only where the state profile
    /// has the Texas NIBRS addendum, and only once the loader has set the property (the caller's). In segment
    /// <see cref="PropertySegment"/>, so a reader without <c>property.read</c> sees them reduced (D15). The other T-8xx rows
    /// are the save's (T-830 to T-839, T-883), hold by how the overflow is built, or are 1.15's file rules.
    /// </summary>
    private static void CheckPropertyTexas(Incident incident, NibrsCheckContext context, IReadOnlyList<NibrsPropertySegment> segments,
        IReadOnlyList<NibrsPropertyEntry> entries, List<NibrsFinding> findings)
    {
        if (!context.State.HasTexasNibrsAddendum)
            return;

        var seized = segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossSeized);
        var overflow = NibrsPropertySegments.TexasDrugOverflow(incident, entries, context.DrugPriorityList);
        var carried = (seized?.Drugs ?? []).Where(d => d.DrugType != NibrsCodes.DrugOverThreeTypes).Concat(overflow).ToList();
        var seizure = incident.TexasDrugSeizure;
        var fieldsEntered = seizure is not null && (seizure.MarijuanaFieldType is not null || seizure.MarijuanaFieldCount is not null);

        // T-842: fields and gardens (T4) with no seized marijuana (E) in Segment 3 or Segment 8. Nothing to point at: the
        // finding is about the incident's Texas data. Marijuana recorded but past the sixteen entries Texas reports (RMS-017)
        // is not carried either, and the message says so rather than ask for it again.
        if (fieldsEntered && !carried.Any(d => d.DrugType == NibrsCodes.DrugMarijuana))
        {
            var leftOut = NibrsPropertySegments.SeizedDrugEntries(incident, entries).Any(d => d.DrugType == NibrsCodes.DrugMarijuana);
            Add(findings, "T-842", PropertySegment, null, "Marijuana fields and gardens",
                $"Marijuana fields and gardens are entered (T4 and T5), but the report has no seized marijuana ({DrugLabel(NibrsCodes.DrugMarijuana)}), "
                + "which DPS requires with them. "
                + (leftOut
                    ? $"The marijuana recorded is past the {TexasMaxDrugEntries} drug entries Texas reports (RMS-017): rank it among the "
                      + "two reported first in the incident's drug choice, or check the drug lines."
                    : "Record the marijuana on the drug lines of a seized Drugs/Narcotics item (the report carries seized drugs while a "
                      + "completed 35A is on the incident), or clear the fields and gardens if none were seized."));
        }

        // T-843: marijuana in plants (E with NP) and no field type and count. The finding names the items holding those lines.
        var plants = carried.FirstOrDefault(d => d.DrugType == NibrsCodes.DrugMarijuana && d.Measurement == NibrsCodes.MeasurementPlants);
        if (plants is not null && seized?.Descriptions.FirstOrDefault(d => d.Code == NibrsCodes.PropertyDrugs) is { } drugs
            && (seizure?.MarijuanaFieldType is null || seizure.MarijuanaFieldCount is null))
        {
            AddPropertyDescription(findings, entries, "T-843", seized, drugs,
                $"{DrugLabel(NibrsCodes.DrugMarijuana)} is reported in plants (NP), and DPS then needs the type and number of the marijuana "
                + "fields and gardens they were seized from (T4 and T5). Enter them with the incident's Texas drug seizure data, or "
                + "correct the measurement on the drug lines if the marijuana was not counted in plants.",
                DrugEntryItems(entries, [plants]));
        }

        // T-841: X in Level 3 needs Segment 8's drug overflow, whose entries are seized drugs with their quantities (T-826).
        // Past three seized entries the projection writes both, so the only X without them is a 35A answered None listing
        // X among the drug types not seized (D10), for which DPS has no entries: the Texas file holds the report (1.15 PR 7),
        // and the finding says so on the record. Answered on the offense, so it points at it.
        if (overflow.Count == 0
            && segments.FirstOrDefault(s => s.LossType == NibrsCodes.LossNone) is { } none
            && none.Drugs.Any(d => d.DrugType == NibrsCodes.DrugOverThreeTypes)
            && incident.Offenses.FirstOrDefault(o => o.OffenseCode == NibrsPropertySegments.DrugViolations
                                                     && o.PropertyLoss == NibrsCodes.LossNone) is { } notSeized)
        {
            Add(findings, "T-841", PropertySegment, notSeized.Id, OffenseLabel(notSeized),
                $"{OffenseLabel(notSeized)} lists X (over 3 drug types) among the drug types not seized. DPS takes X only with the "
                + "drug entries past the first two in Texas Segment 8, which carries seized drugs with their quantities, so it would "
                + "reject the report. List the three drug types not seized instead of X.");
        }

        // T-825: a duplicate (DU and NP of one drug type, or U twice) with at least one entry in Segment 8. One wholly in
        // Segment 3 is 306's alone, so a pair gives one finding (open question 2 of the build, built as recommended); U in
        // three entries split across the segments gives both, 306 for Segment 3's two and T-825 for the three.
        foreach (var duplicate in DrugDuplicates(carried).Where(d => d.Any(overflow.Contains)))
        {
            AddDrugDuplicate(findings, entries, "T-825", duplicate,
                (duplicate[0].DrugType == NibrsCodes.DrugUnknown
                    ? "and U is taken only once"
                    : "and DPS takes a drug type only once in each measurement category")
                + ", counting the drug entries Segment 8 carries past the two the Property Segment reports");
        }
    }

    /// <summary>
    /// The drug entries that repeat (errors 306 and T-825): a drug type twice in one measurement category, which only DU and NP
    /// of one drug type from two items can make (D6 combines the rest), or U in more than one entry. X is not a drug entry.
    /// Each group is in the order given.
    /// </summary>
    private static IEnumerable<IReadOnlyList<NibrsDrugEntry>> DrugDuplicates(IEnumerable<NibrsDrugEntry> drugs) =>
        drugs
            .Where(d => d.DrugType != NibrsCodes.DrugOverThreeTypes)
            .GroupBy(d => d.DrugType == NibrsCodes.DrugUnknown ? d.DrugType : $"{d.DrugType} {NibrsCodes.MeasurementCategory(d.Measurement)}",
                StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => (IReadOnlyList<NibrsDrugEntry>)g.ToList());

    /// <summary>
    /// The seized Drugs/Narcotics items holding a line of <paramref name="drugEntries"/>, entries of one drug type: of that
    /// type and, except for U, whose entries all count as one, in one of their measurements. In item order.
    /// </summary>
    private static IReadOnlyList<NibrsPropertyEntry> DrugEntryItems(IReadOnlyList<NibrsPropertyEntry> entries, IReadOnlyList<NibrsDrugEntry> drugEntries)
    {
        var drugType = drugEntries[0].DrugType;
        var unknown = drugType == NibrsCodes.DrugUnknown;
        var measurements = drugEntries.Select(d => d.Measurement).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return entries
            .Where(e => e.LossType == NibrsCodes.LossSeized && e.DescriptionCode == NibrsCodes.PropertyDrugs
                        && e.DrugLineList.Any(l => l.DrugType == drugType && (unknown || measurements.Contains(l.Measurement))))
            .OrderBy(e => e.ItemNumber)
            .ToList();
    }

    /// <summary>
    /// A duplicate's finding (306, T-825): the seized drug items holding its lines, pointing at the first, and what to correct.
    /// <paramref name="rule"/> says which rule refuses it, after "is reported in ...,".
    /// </summary>
    private static void AddDrugDuplicate(List<NibrsFinding> findings, IReadOnlyList<NibrsPropertyEntry> entries, string number,
        IReadOnlyList<NibrsDrugEntry> duplicate, string rule)
    {
        var drugType = duplicate[0].DrugType;
        var items = DrugEntryItems(entries, duplicate);
        var measurements = duplicate.Select(d => d.Measurement).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Add(findings, number, PropertySegment, items.FirstOrDefault()?.InvolvementId,
            $"{LossLabel(NibrsCodes.LossSeized)}, {DescriptionLabel(NibrsCodes.PropertyDrugs)}{ItemsSuffix(items)}",
            drugType == NibrsCodes.DrugUnknown
                ? $"{DrugLabel(drugType)} is reported in {duplicate.Count} entries ({string.Join(", ", measurements)}), {rule}. Record the "
                  + "unknown drugs in one measurement, or record the drug types once the lab has identified them."
                : $"{DrugLabel(drugType)} is reported in both dosage units (DU) and plants (NP), {rule}. Record it in one of the two on "
                  + "the items' drug lines.");
    }

    /// <summary>A value was recorded: not unknown, and present (D3 totals these).</summary>
    private static bool HasRecordedValue(NibrsPropertyEntry entry) => !entry.IsValueUnknown && entry.Value is not null;

    /// <summary>The description of <paramref name="segment"/> that reports <paramref name="entry"/>: its own code, or 77 Other it was folded into (D2).</summary>
    private static NibrsPropertyDescription? DescriptionOf(NibrsPropertySegment segment, NibrsPropertyEntry entry) =>
        segment.Descriptions.FirstOrDefault(d => d.Code == entry.DescriptionCode)
        ?? segment.Descriptions.FirstOrDefault(d => d.Code == NibrsPropertySegments.OtherDescription);

    /// <summary>The seized-drug items with a drug line that <paramref name="matches"/>, in item order.</summary>
    private static IReadOnlyList<NibrsPropertyEntry> DrugItems(IReadOnlyList<NibrsPropertyEntry> seizedDrugItems, Func<NibrsPropertyDrugLine, bool> matches) =>
        seizedDrugItems.Where(e => e.DrugLineList.Any(matches)).ToList();

    private static string Number(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// A finding about one description (D18): the loss type, the code and the report's items, pointing at the first; or only
    /// <paramref name="items"/>, when the finding is about some of them.
    /// </summary>
    private static void AddPropertyDescription(List<NibrsFinding> findings, IReadOnlyList<NibrsPropertyEntry> entries, string number,
        NibrsPropertySegment segment, NibrsPropertyDescription description, string message, IReadOnlyList<NibrsPropertyEntry>? items = null)
    {
        items ??= NibrsPropertySegments.EntriesOf(segment, description, entries);
        Add(findings, number, PropertySegment, items.FirstOrDefault()?.InvolvementId,
            $"{LossLabel(segment.LossType)}, {DescriptionLabel(description.Code)}{ItemsSuffix(items)}", message);
    }

    /// <summary>A finding about a whole segment: the loss type and every item in it, pointing at the first.</summary>
    private static void AddPropertySegment(List<NibrsFinding> findings, IReadOnlyList<NibrsPropertyEntry> entries, string number,
        NibrsPropertySegment segment, string message)
    {
        var items = entries.Where(e => e.LossType == segment.LossType).OrderBy(e => e.ItemNumber).ToList();
        Add(findings, number, PropertySegment, items.FirstOrDefault()?.InvolvementId,
            $"{LossLabel(segment.LossType)}{ItemsSuffix(items)}", message);
    }

    private static string DrugLabel(string code) =>
        NibrsCodes.DrugType.MeaningOf(code) is { } meaning ? $"{code} {meaning}" : code;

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
