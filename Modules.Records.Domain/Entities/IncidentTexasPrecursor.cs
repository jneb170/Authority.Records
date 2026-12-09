using System.Globalization;
using System.Text.Json.Serialization;
using Modules.Records.Domain.Common.Exceptions;
using Modules.Records.Domain.Common.Nibrs;

namespace Modules.Records.Domain.Entities;

/// <summary>One precursor chemical seized (DPS Segment 8, data elements T8 and T9).</summary>
/// <param name="Quantity">T8: a whole number, 1 to 9,999,999 (DPS: "If fractional values are involved, round to the nearest whole number").</param>
/// <param name="Measurement">T9: GM, KG, OZ, LB, ML, LT, FO or GL.</param>
public sealed record TexasPrecursorChemical(int Quantity, string Measurement);

/// <summary>
/// The incident's Texas drug seizure data (roadmap 1.10N, D17; DPS Segment 8, "Drug seizures"): marijuana fields and
/// gardens (T4 and T5), the clandestine labs seized by the type of drug made in them (T6 for each of the six T7 types,
/// character spaces 259 to 264) and up to six precursor chemicals (T8 and T9). Segment 8's drug overflow (D19) is not
/// here: it comes from the report's seized drugs. Blank is not answered, as DPS leaves a field blank when nothing of
/// the kind was seized.
/// </summary>
public sealed record TexasDrugSeizure
{
    /// <summary>T4: 1 Gardens, 2 Wild Fields, 3 Cultivated Fields, 4 Greenhouses (<see cref="TexasNibrsCodes.MarijuanaFieldType"/>).</summary>
    public int? MarijuanaFieldType { get; init; }

    /// <summary>T5: how many fields or gardens of that type were seized, 1 to 9.</summary>
    public int? MarijuanaFieldCount { get; init; }

    /// <summary>T6 for methamphetamine (space 259): labs seized, 1 to 9.</summary>
    public int? MethamphetamineLabs { get; init; }

    /// <summary>T6 for amphetamines (space 260).</summary>
    public int? AmphetamineLabs { get; init; }

    /// <summary>T6 for P2P, phenylacetone (space 261).</summary>
    public int? P2pLabs { get; init; }

    /// <summary>T6 for PCP, phencyclidine (space 262).</summary>
    public int? PcpLabs { get; init; }

    /// <summary>T6 for crack cocaine (space 263).</summary>
    public int? CrackCocaineLabs { get; init; }

    /// <summary>T6 for other controlled substances (space 264).</summary>
    public int? OtherLabs { get; init; }

    /// <summary>T8 and T9, up to six, one per measurement (T-883: "precursor chemicals of the same measurement type should be totaled together").</summary>
    public IReadOnlyList<TexasPrecursorChemical> Precursors { get; init; } = [];

    /// <summary>The six lab counts in the order of character spaces 259 to 264 (T7 codes 1 to 6).</summary>
    [JsonIgnore]
    public IReadOnlyList<int?> Labs => [MethamphetamineLabs, AmphetamineLabs, P2pLabs, PcpLabs, CrackCocaineLabs, OtherLabs];

    /// <summary>Nothing entered: no field, no lab and no precursor.</summary>
    [JsonIgnore]
    public bool IsEmpty => MarijuanaFieldType is null && MarijuanaFieldCount is null && Labs.All(l => l is null) && (Precursors ?? []).Count == 0;

    /// <summary>The same data, field by field and precursor by precursor, in order.</summary>
    public bool SameAs(TexasDrugSeizure? other) =>
        other is not null
        && MarijuanaFieldType == other.MarijuanaFieldType
        && MarijuanaFieldCount == other.MarijuanaFieldCount
        && Labs.SequenceEqual(other.Labs)
        && (Precursors ?? []).SequenceEqual(other.Precursors ?? []);

    /// <summary>The refusal of a drug seizure DPS's layout cannot hold.</summary>
    public const string RefusalCode = "nibrs.texas.drug-seizure";

    /// <summary>
    /// The data in canonical form, or null when nothing is entered, refusing what Segment 8 cannot hold: a field type outside
    /// 1 to 4 (T-830) or a count outside 1 to 9 (T-831), one without the other (T-836, T-837), a lab count outside 1 to 9
    /// (T-838, T-839), more than six precursors, a quantity that is not 1 to 9,999,999 (T-832, T-835) or a measurement
    /// outside the T9 list (T-833, T-834), and a measurement twice (T-883). Precursors are put in the order of the T9 list,
    /// so the order they were entered in never changes the report.
    /// </summary>
    public TexasDrugSeizure? Normalized()
    {
        static DomainException Refused(string message) => new(RefusalCode, message);

        if (MarijuanaFieldType is { } type && !TexasNibrsCodes.MarijuanaFieldType.Contains(type.ToString(CultureInfo.InvariantCulture)))
            throw Refused("The type of marijuana field or garden is 1 Gardens, 2 Wild Fields, 3 Cultivated Fields or 4 Greenhouses (T-830).");
        if (MarijuanaFieldCount is < 1 or > TexasNibrsCodes.MaxSeizureCount)
            throw Refused("The number of marijuana fields or gardens seized is 1 to 9 (T-831).");
        if (MarijuanaFieldType is null != MarijuanaFieldCount is null)
        {
            throw Refused("Enter the type of marijuana field or garden and how many were seized together, or neither (T-836, T-837). "
                          + "Where several types were seized, DPS asks for the type the largest amount came from.");
        }

        if (Labs.Any(l => l is < 1 or > TexasNibrsCodes.MaxSeizureCount))
            throw Refused("The number of clandestine labs seized for a drug type is 1 to 9; leave it blank when none were (T-838, T-839).");

        var precursors = Precursors ?? [];
        if (precursors.Count > TexasNibrsCodes.MaxPrecursors)
            throw Refused($"Segment 8 holds up to {TexasNibrsCodes.MaxPrecursors} precursor chemicals, one per measurement.");

        var normalized = new List<TexasPrecursorChemical>();
        foreach (var precursor in precursors)
        {
            if (precursor is null)
                throw Refused("Each precursor chemical needs a quantity and a measurement (T-834, T-835).");
            var measurement = precursor.Measurement?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(measurement) || !TexasNibrsCodes.PrecursorMeasurement.Contains(measurement))
                throw Refused("A precursor chemical's measurement is GM, KG, OZ, LB, ML, LT, FO or GL (T-833, T-834).");
            if (precursor.Quantity is < 1 or > TexasNibrsCodes.MaxPrecursorQuantity)
            {
                throw Refused("A precursor chemical's quantity is a whole number, 1 to 9,999,999, rounded to the nearest whole number "
                              + "(T-832, T-835). For more, use a larger unit.");
            }

            if (normalized.Any(p => p.Measurement == measurement))
            {
                throw Refused($"Precursor chemicals measured in {measurement} are entered once, with their total (T-883).");
            }

            normalized.Add(new TexasPrecursorChemical(precursor.Quantity, measurement));
        }

        var result = this with { Precursors = normalized.OrderBy(p => MeasurementOrder(p.Measurement)).ToList() };
        return result.IsEmpty ? null : result;
    }

    /// <summary>A precursor measurement's place in the T9 list.</summary>
    internal static int MeasurementOrder(string measurement)
    {
        var codes = TexasNibrsCodes.PrecursorMeasurement.Codes;
        for (var i = 0; i < codes.Count; i++)
        {
            if (codes[i].Code == measurement)
                return i;
        }

        return codes.Count;
    }
}

/// <summary>
/// One precursor chemical of an incident's Texas drug seizure (DPS Segment 8, T8 and T9; roadmap 1.10N, D17). Part of the
/// <see cref="Incident"/> aggregate, kept one per measurement and numbered in the order of the T9 list, edited under the
/// incident's NIBRS rules and reported only for an agency whose state has the Texas addendum.
/// </summary>
public sealed class IncidentTexasPrecursor
{
    public Guid Id { get; private set; }
    public Guid IncidentId { get; private set; }

    /// <summary>The occurrence it is reported in, 1 to 6.</summary>
    public int LineNumber { get; private set; }

    /// <summary>T8, a whole number.</summary>
    public int Quantity { get; private set; }

    /// <summary>T9.</summary>
    public string Measurement { get; private set; } = string.Empty;

    private IncidentTexasPrecursor() { } // EF

    internal IncidentTexasPrecursor(Guid incidentId, string measurement)
    {
        Id = Guid.NewGuid();
        IncidentId = incidentId;
        Measurement = measurement;
    }

    public TexasPrecursorChemical Chemical => new(Quantity, Measurement);

    /// <summary>Sets the quantity and the occurrence. The measurement is the row's own, so a row never changes it.</summary>
    internal void Apply(int lineNumber, int quantity)
    {
        LineNumber = lineNumber;
        Quantity = quantity;
    }
}
