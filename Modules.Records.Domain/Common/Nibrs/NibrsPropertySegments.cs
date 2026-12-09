using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// Derives an incident's Property Segments (Level 3, DE 14 to DE 19) from the property on the report and the offenses'
/// answers (roadmap 1.10N, specification "From property entries to Property Segments", decisions D1 to D5, D8 and D9).
/// Pure: it reads the incident's offenses, their answers and its drug choice, the entries and the agency's drug order the
/// application layer loads (D11, D12), nothing else. The drug entries (DE 20 to 22, D6, D7, D10) come from
/// <see cref="NibrsPropertyDrugs"/>.
/// </summary>
public static class NibrsPropertySegments
{
    /// <summary>The most descriptions one segment reports (DE 15 occurs ten times); past it the rest are 77 Other (D2).</summary>
    public const int MaxDescriptions = 10;

    /// <summary>DE 15 77 = Other, which takes the descriptions folded past ten (D2).</summary>
    public const string OtherDescription = "77";

    /// <summary>DE 15 88 = Pending Inventory, whose value is always $1 (error 353).</summary>
    public const string PendingInventory = "88";

    /// <summary>The DE 16 an all-unknown description reports: $1 means unknown (DE 16 guidance).</summary>
    public const long UnknownValue = 1;

    /// <summary>240 Motor Vehicle Theft, which DE 18 and DE 19 go with (D5).</summary>
    internal const string MotorVehicleTheft = "240";

    /// <summary>35A Drug/Narcotic Violations, whose seized drugs are reported by DE 20 to 22 instead of a value (D3, D6).</summary>
    public const string DrugViolations = "35A";

    /// <summary>
    /// DE 16 values the FBI fixes whatever was recorded (D3): $0 for 09 Credit/Debit Cards, 22 Nonnegotiable Instruments,
    /// 48 Documents, 65 Identity Documents and 66 Identity Intangible (errors 351, 391); $1 for 88 Pending Inventory (353).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, long> FixedValues = new Dictionary<string, long>(StringComparer.Ordinal)
    {
        ["09"] = 0, ["22"] = 0, ["48"] = 0, ["65"] = 0, ["66"] = 0, [PendingInventory] = 1,
    };

    /// <summary>
    /// The incident's Property Segments, one per loss type in DE 14 order: those of <paramref name="entries"/> in an
    /// official role (D1), and the None and Unknown segments of the offenses' answers (D8) or, when every property offense
    /// is attempted and nothing else applies, the derived None (D9). Empty when the incident reports no property. In a drug
    /// case the Seized segment carries the drug entries of its seized drugs (D6), past three the two first in the
    /// incident's choice and then <paramref name="drugPriority"/>, the agency's order (D7); the None segment of a 35A
    /// answered None carries the drug types it did not seize (D10).
    /// </summary>
    public static IReadOnlyList<NibrsPropertySegment> Build(
        Incident incident, IReadOnlyList<NibrsPropertyEntry> entries, IReadOnlyList<string> drugPriority)
    {
        ArgumentNullException.ThrowIfNull(incident);
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(drugPriority);
        var priority = NibrsDrugPriorities.Effective(incident.NibrsDrugPriorityCodes, drugPriority);

        var propertyOffenses = incident.Offenses.Where(o => NibrsIncidentCheck.PropertyOffenses.Contains(o.OffenseCode)).ToList();
        var stolenVehicleCase = HasCompleted(incident, MotorVehicleTheft);
        var drugCase = HasCompleted(incident, DrugViolations);

        // D1: only the six official loss types are reported; the loader has already left out local roles, unlinked entries
        // and other records' property, and this keeps a None or Unknown, which are never item roles, out as well.
        var byLoss = entries
            .Where(e => PropertyInvolvementRoles.OfficialLossTypes.Contains(e.LossType))
            .GroupBy(e => e.LossType, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var segments = new Dictionary<string, NibrsPropertySegment>(StringComparer.Ordinal);

        // D2: Stolen is folded first and Recovered folds exactly the codes Stolen folded, so a recovered item is never
        // reported under a code its theft was not (072, 084). If Recovered must fold further, the codes Stolen reports
        // under their own code are the last to go, for the same reason.
        IReadOnlySet<string> stolenFolded = NoCodes;
        IReadOnlySet<string> stolenReported = NoCodes;
        if (byLoss.TryGetValue(NibrsCodes.LossStolen, out var stolen))
        {
            var stolenSegment = Segment(NibrsCodes.LossStolen, stolen, stolenVehicleCase, drugCase, priority, NoCodes, NoCodes, out stolenFolded);
            segments[NibrsCodes.LossStolen] = stolenSegment;
            stolenReported = stolenSegment.Descriptions.Select(d => d.Code).Where(c => c != OtherDescription).ToHashSet(StringComparer.Ordinal);
        }

        foreach (var (lossType, lossEntries) in byLoss)
        {
            if (lossType == NibrsCodes.LossStolen)
                continue;
            var recovered = lossType == NibrsCodes.LossRecovered;
            segments[lossType] = Segment(lossType, lossEntries, stolenVehicleCase, drugCase, priority,
                recovered ? stolenFolded : NoCodes, recovered ? stolenReported : NoCodes, out _);
        }

        // D8: each answer adds a None or an Unknown segment, one of each at most (376). An answer on an offense that does
        // not use property is ignored (reclassifying clears it; this keeps one from any other path out of the report).
        var answers = propertyOffenses
            .Select(o => o.PropertyLoss)
            .Where(l => l is NibrsCodes.LossNone or NibrsCodes.LossUnknown)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var answer in answers)
            segments[answer!] = NotInvolved(answer!);

        // D10: a 35A answered None reports the drug types it did not seize on the None segment (352, 392). The answer is
        // read only from a 35A answered None, whatever else stored it.
        if (segments.TryGetValue(NibrsCodes.LossNone, out var none)
            && propertyOffenses.FirstOrDefault(o => o.OffenseCode == DrugViolations && o.PropertyLoss == NibrsCodes.LossNone) is { } notSeized)
        {
            segments[NibrsCodes.LossNone] = none with { Drugs = NibrsPropertyDrugs.NotSeized(notSeized.DrugTypesNotSeizedCodes) };
        }

        // D9: every property offense attempted, nothing reported and nothing answered: an attempt took nothing (077).
        if (segments.Count == 0 && AllAttempted(propertyOffenses))
            segments[NibrsCodes.LossNone] = NotInvolved(NibrsCodes.LossNone);

        return segments.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => s.Value).ToList();
    }

    /// <summary>
    /// The incident reports None without being asked (D9): every offense that uses property is attempted, no entry is in an
    /// official role and no such offense is answered. What <see cref="Build"/> derives, for the views that say why a None
    /// segment is reported (1.10N PR 3).
    /// </summary>
    public static bool DerivesNone(Incident incident, IReadOnlyList<NibrsPropertyEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(incident);
        ArgumentNullException.ThrowIfNull(entries);
        var propertyOffenses = incident.Offenses.Where(o => NibrsIncidentCheck.PropertyOffenses.Contains(o.OffenseCode)).ToList();
        return !entries.Any(e => PropertyInvolvementRoles.OfficialLossTypes.Contains(e.LossType))
               && !propertyOffenses.Any(o => o.PropertyLoss is NibrsCodes.LossNone or NibrsCodes.LossUnknown)
               && AllAttempted(propertyOffenses);
    }

    /// <summary>
    /// Every drug entry of the seized drugs while a completed 35A is on the incident (D6), before D7 decides which are
    /// reported: what <see cref="Build"/> reports from in the Seized segment. Empty when no completed 35A is on the incident.
    /// </summary>
    public static IReadOnlyList<NibrsDrugEntry> SeizedDrugEntries(Incident incident, IReadOnlyList<NibrsPropertyEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(incident);
        ArgumentNullException.ThrowIfNull(entries);
        return HasCompleted(incident, DrugViolations)
            ? NibrsPropertyDrugs.Entries(entries
                .Where(e => e.LossType == NibrsCodes.LossSeized && e.DescriptionCode == NibrsCodes.PropertyDrugs)
                .SelectMany(e => e.DrugLineList))
            : [];
    }

    /// <summary>
    /// The seized drug entries Texas Segment 8 carries past the two the Seized segment reports beside X (D19), picked by the
    /// incident's choice and then <paramref name="drugPriority"/>, the agency's order (D7), and written in code order. Empty
    /// with three entries or fewer, and when no completed 35A is on the incident.
    /// </summary>
    public static IReadOnlyList<NibrsDrugEntry> TexasDrugOverflow(
        Incident incident, IReadOnlyList<NibrsPropertyEntry> entries, IReadOnlyList<string> drugPriority)
    {
        ArgumentNullException.ThrowIfNull(drugPriority);
        return NibrsPropertyDrugs.TexasOverflow(
            SeizedDrugEntries(incident, entries),
            NibrsDrugPriorities.Effective(incident.NibrsDrugPriorityCodes, drugPriority));
    }

    /// <summary>
    /// The entries a description of <paramref name="segment"/> reports (D2, D18): those of the segment's loss type under the
    /// description's code, and for 77 Other also those whose code the segment folded into it. None for a None or Unknown
    /// segment, whose descriptions are none. In report item order.
    /// </summary>
    public static IReadOnlyList<NibrsPropertyEntry> EntriesOf(
        NibrsPropertySegment segment, NibrsPropertyDescription description, IReadOnlyList<NibrsPropertyEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentNullException.ThrowIfNull(description);
        ArgumentNullException.ThrowIfNull(entries);
        var reportedCodes = segment.Descriptions.Select(d => d.Code).ToHashSet(StringComparer.Ordinal);
        return entries
            .Where(e => e.LossType == segment.LossType)
            .Where(e => e.DescriptionCode == description.Code
                        || (description.Code == OtherDescription && !reportedCodes.Contains(e.DescriptionCode)))
            .OrderBy(e => e.ItemNumber)
            .ToList();
    }

    private static bool AllAttempted(IReadOnlyList<IncidentOffense> propertyOffenses) =>
        propertyOffenses.Count > 0 && propertyOffenses.All(o => NibrsIncidentCheck.IsAttempted(o.AttemptedCompleted));

    private static readonly IReadOnlySet<string> NoCodes = new HashSet<string>(StringComparer.Ordinal);

    private static bool HasCompleted(Incident incident, string code) =>
        incident.Offenses.Any(o => o.OffenseCode == code && NibrsIncidentCheck.CountsAsCompleted(o.AttemptedCompleted));

    /// <summary>A None or Unknown segment: no description, value, date or vehicle count (352).</summary>
    private static NibrsPropertySegment NotInvolved(string lossType) => new(lossType, [], null, null, []);

    /// <summary>One loss type's segment from its entries: descriptions (D2 to D4) and vehicle counts (D5).</summary>
    private static NibrsPropertySegment Segment(
        string lossType,
        IReadOnlyList<NibrsPropertyEntry> entries,
        bool stolenVehicleCase,
        bool drugCase,
        IReadOnlyList<string> drugPriority,
        IReadOnlySet<string> foldFirst,
        IReadOnlySet<string> foldLast,
        out IReadOnlySet<string> folded)
    {
        var descriptions = entries
            .GroupBy(e => e.DescriptionCode, StringComparer.Ordinal)
            .Select(g => Describe(lossType, g.Key, g.ToList(), drugCase))
            .ToList();

        // D2 and D5: seized drugs in a drug case keep DE 15 = 10 (364, 365), and vehicle codes stay while DE 18 or DE 19
        // counts them (359); they take their slots first.
        var vehicleCounted = stolenVehicleCase && lossType is NibrsCodes.LossStolen or NibrsCodes.LossRecovered;
        bool Kept(string code) =>
            (drugCase && lossType == NibrsCodes.LossSeized && code == NibrsCodes.PropertyDrugs)
            || (vehicleCounted && NibrsCodes.MotorVehicleDescriptions.Contains(code));

        var reported = Fold(descriptions, foldFirst, foldLast, Kept, out folded);

        // D5: DE 18 and DE 19 only with a completed 240, counting the vehicle-coded entries (1.10 D17 keeps a vehicle at
        // quantity 1). Never 00 = Unknown: no vehicle leaves the element blank, which 358 reports for DE 18.
        int? Vehicles(string segmentLossType)
        {
            if (!stolenVehicleCase || lossType != segmentLossType)
                return null;
            var count = entries.Count(e => NibrsCodes.MotorVehicleDescriptions.Contains(e.DescriptionCode));
            return count > 0 ? count : null;
        }

        // D6: DE 20 to 22 only in the Seized segment's description 10 while a completed 35A is on the incident; drug lines
        // anywhere else are kept on the record and not reported.
        IReadOnlyList<NibrsDrugEntry> drugs = drugCase && lossType == NibrsCodes.LossSeized
            ? NibrsPropertyDrugs.Reported(
                NibrsPropertyDrugs.Entries(entries.Where(e => e.DescriptionCode == NibrsCodes.PropertyDrugs).SelectMany(e => e.DrugLineList)),
                drugPriority)
            : [];

        return new NibrsPropertySegment(
            lossType,
            reported.OrderBy(d => d.Code, StringComparer.Ordinal).ToList(),
            Vehicles(NibrsCodes.LossStolen),
            Vehicles(NibrsCodes.LossRecovered),
            drugs);
    }

    /// <summary>One description (DE 15) of a loss type: the total value (D3) and, for a recovery, the earliest date (D4).</summary>
    private static NibrsPropertyDescription Describe(string lossType, string code, IReadOnlyList<NibrsPropertyEntry> entries, bool drugCase)
    {
        long? value;
        if (drugCase && lossType == NibrsCodes.LossSeized && code == NibrsCodes.PropertyDrugs)
            value = null; // D3: reported by DE 20 to 22 instead (382, 383).
        else if (FixedValues.TryGetValue(code, out var fixedValue))
            value = fixedValue; // D3: the FBI's value, whatever was recorded (RMS-015 says so).
        else
            value = TotalValue(entries);

        return new NibrsPropertyDescription(code, value, lossType == NibrsCodes.LossRecovered ? Earliest(entries.Select(e => e.InvolvedOn)) : null);
    }

    /// <summary>
    /// D3: the sum of the known values; with none known, $1 when any is unknown, otherwise blank (301). Some known and some
    /// unknown reports the known total (RMS-014 says so).
    /// </summary>
    private static long? TotalValue(IReadOnlyList<NibrsPropertyEntry> entries)
    {
        var known = entries.Where(e => !e.IsValueUnknown && e.Value is not null).ToList();
        if (known.Count > 0)
            return known.Sum(e => e.Value!.Value);
        return entries.Any(e => e.IsValueUnknown) ? UnknownValue : null;
    }

    private static DateOnly? Earliest(IEnumerable<DateOnly?> dates)
    {
        var known = dates.OfType<DateOnly>().ToList();
        return known.Count > 0 ? known.Min() : null;
    }

    /// <summary>
    /// D2: folds descriptions into 77 Other. First the codes in <paramref name="foldFirst"/> (for Recovered, those Stolen
    /// folded); then, while more than ten remain, every code but the <paramref name="kept"/> ones and the nine most
    /// valuable others (unknown counts as $1, a blank value as $0; ties by code), the codes in
    /// <paramref name="foldLast"/> (for Recovered, those Stolen reports under their own code) ranking ahead of the rest.
    /// An existing 77 joins any fold. A folded 77 reports the total of the folded values and, for a recovery, their
    /// earliest date.
    /// </summary>
    private static IReadOnlyList<NibrsPropertyDescription> Fold(
        IReadOnlyList<NibrsPropertyDescription> descriptions,
        IReadOnlySet<string> foldFirst,
        IReadOnlySet<string> foldLast,
        Func<string, bool> kept,
        out IReadOnlySet<string> folded)
    {
        var toFold = descriptions.Where(d => foldFirst.Contains(d.Code) && !kept(d.Code)).Select(d => d.Code).ToHashSet(StringComparer.Ordinal);
        if (toFold.Count > 0 && descriptions.Any(d => d.Code == OtherDescription))
            toFold.Add(OtherDescription);

        var remaining = descriptions.Count(d => !toFold.Contains(d.Code)) + (toFold.Count > 0 ? 1 : 0);
        if (remaining > MaxDescriptions)
        {
            var slots = MaxDescriptions - 1 - descriptions.Count(d => !toFold.Contains(d.Code) && kept(d.Code));
            var byValue = descriptions
                .Where(d => !toFold.Contains(d.Code) && !kept(d.Code) && d.Code != OtherDescription)
                .OrderBy(d => foldLast.Contains(d.Code) ? 0 : 1)
                .ThenByDescending(d => d.Value ?? 0)
                .ThenBy(d => d.Code, StringComparer.Ordinal);
            foreach (var description in byValue)
            {
                if (slots > 0)
                    slots--;
                else
                    toFold.Add(description.Code);
            }

            if (descriptions.Any(d => d.Code == OtherDescription))
                toFold.Add(OtherDescription);
        }

        folded = toFold;
        if (toFold.Count == 0)
            return descriptions;

        var into = descriptions.Where(d => toFold.Contains(d.Code)).ToList();
        var values = into.Where(d => d.Value is not null).Select(d => d.Value!.Value).ToList();
        var other = new NibrsPropertyDescription(
            OtherDescription,
            values.Count > 0 ? values.Sum() : null,
            Earliest(into.Select(d => d.DateRecovered)));

        return descriptions.Where(d => !toFold.Contains(d.Code)).Append(other).ToList();
    }
}
