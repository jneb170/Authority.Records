using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Incidents.Nibrs.Queries;

/// <summary>
/// The incident's Property Segments as the projection reports them (roadmap 1.10N, D15 and the HTTP API's
/// <c>property</c>), with the report items behind each description and why the drugs reported first are those. It needs
/// <c>property.read</c>, as the report's property does: without it <see cref="Withheld"/> is true and nothing else is
/// given, which a screen shows as withheld, never as no property.
/// </summary>
/// <param name="Withheld">The reader does not hold <c>property.read</c>: the part is left out.</param>
/// <param name="Segments">The segments in DE 14 order, none when the incident reports no property; null when withheld.</param>
/// <param name="DrugPriority">The drug order and what it picks; null when withheld.</param>
public sealed record IncidentNibrsPropertyDto(
    bool Withheld,
    IReadOnlyList<IncidentNibrsPropertySegmentDto>? Segments,
    IncidentNibrsDrugPriorityDto? DrugPriority)
{
    /// <summary>The part for a reader without <c>property.read</c>.</summary>
    public static IncidentNibrsPropertyDto WithheldPart { get; } = new(true, null, null);
}

/// <summary>One Property Segment (Level 3) as reported.</summary>
/// <param name="LossType">DE 14.</param>
/// <param name="LossTypeLabel">DE 14's meaning.</param>
/// <param name="Descriptions">DE 15 to 17, up to ten, in code order, each with the report items it reports; none for None and Unknown.</param>
/// <param name="StolenVehicles">DE 18, with a completed 240 only.</param>
/// <param name="RecoveredVehicles">DE 19, with a completed 240 only.</param>
/// <param name="Drugs">DE 20 to 22 as reported: the Seized segment's drugs in a drug case, or a 35A's drug types not seized on None.</param>
/// <param name="Derived">
/// A None reported without being asked (D9): every offense that uses property is attempted, and nothing else reports
/// property.
/// </param>
public sealed record IncidentNibrsPropertySegmentDto(
    string LossType,
    string LossTypeLabel,
    IReadOnlyList<IncidentNibrsPropertyDescriptionDto> Descriptions,
    int? StolenVehicles,
    int? RecoveredVehicles,
    IReadOnlyList<IncidentNibrsDrugEntryDto> Drugs,
    bool Derived);

/// <summary>One DE 15 Property Description as reported.</summary>
/// <param name="Code">DE 15; 77 also takes the descriptions folded past ten (D2).</param>
/// <param name="Value">DE 16 in whole dollars: the FBI's fixed value where it fixes one; blank for seized drugs in a drug case or when none was recorded.</param>
/// <param name="DateRecovered">DE 17, in the Recovered segment: the earliest recovery date of its items.</param>
/// <param name="ItemNumbers">The report items it reports, as the report numbers them.</param>
/// <param name="ValueFixed">
/// <paramref name="Value"/> is the FBI's fixed value for <paramref name="Code"/> (D3: $0 for 09, 22, 48, 65 and 66, $1 for
/// 88), reported whatever was recorded, so a screen says "fixed by the FBI" rather than the total of the items.
/// </param>
public sealed record IncidentNibrsPropertyDescriptionDto(
    string Code,
    string Label,
    long? Value,
    DateOnly? DateRecovered,
    IReadOnlyList<int> ItemNumbers,
    bool ValueFixed = false);

/// <summary>One DE 20 to 22 occurrence.</summary>
/// <param name="Quantity">DE 21 with up to three decimals; null for X and for a drug type not seized.</param>
/// <param name="Measurement">DE 22; null for X and for a drug type not seized.</param>
public sealed record IncidentNibrsDrugEntryDto(
    string DrugType,
    string DrugTypeLabel,
    decimal? Quantity,
    string? Measurement,
    string? MeasurementLabel)
{
    internal static IncidentNibrsDrugEntryDto From(NibrsDrugEntry entry) => new(
        entry.DrugType,
        NibrsCodes.DrugType.Describe(entry.DrugType),
        entry.Quantity,
        entry.Measurement,
        entry.Measurement is null ? null : NibrsCodes.DrugMeasurement.Describe(entry.Measurement));
}

/// <summary>
/// Which drug types are reported first past three drug entries (D7), and why: the incident's choice, then the agency's
/// order (<c>NibrsDrugPriority</c>, or the state's default).
/// </summary>
/// <param name="IncidentChoice">Up to two DE 20 codes the records clerk chose for this incident (<c>PUT .../nibrs/drug-priority</c>); none to follow the agency.</param>
/// <param name="AgencyOrder">The agency's order of the seventeen reportable drug types.</param>
/// <param name="AgencyOrderIsStateDefault">The agency's order is its state's default.</param>
/// <param name="SeizedEntries">
/// Every drug entry of the seized drugs in a drug case, in the order they rank (the incident's choice, then the agency's
/// order); none when no completed 35A is on the incident.
/// </param>
/// <param name="ReportedFirst">
/// Past three entries, the two reported (the first two of <paramref name="SeizedEntries"/>, written in code order) beside
/// X = Over 3 Drug Types; none with three or fewer, which are all reported.
/// </param>
/// <param name="TexasOverflow">
/// For an agency whose state has the Texas addendum, the entries Texas Segment 8 carries past the two reported first (1.10N,
/// D19): the rest of <paramref name="SeizedEntries"/>, up to fourteen, written in code order as the two reported first are;
/// none with three or fewer, and none outside Texas.
/// </param>
public sealed record IncidentNibrsDrugPriorityDto(
    IReadOnlyList<string> IncidentChoice,
    IReadOnlyList<string> AgencyOrder,
    bool AgencyOrderIsStateDefault,
    IReadOnlyList<IncidentNibrsDrugEntryDto> SeizedEntries,
    IReadOnlyList<IncidentNibrsDrugEntryDto> ReportedFirst,
    IReadOnlyList<IncidentNibrsDrugEntryDto> TexasOverflow);

/// <summary>Builds <see cref="IncidentNibrsPropertyDto"/> from the projection's own derivation, so the view and the report agree.</summary>
internal static class IncidentNibrsPropertyView
{
    public static IncidentNibrsPropertyDto For(Incident incident, NibrsCheckContext context, bool canReadProperty)
    {
        if (!canReadProperty)
            return IncidentNibrsPropertyDto.WithheldPart;

        var entries = context.Property ?? [];
        var derivesNone = NibrsPropertySegments.DerivesNone(incident, entries);
        var segments = NibrsPropertySegments.Build(incident, entries, context.DrugPriorityList)
            .Select(s => new IncidentNibrsPropertySegmentDto(
                s.LossType,
                NibrsCodes.PropertyLossType.Describe(s.LossType),
                s.Descriptions
                    .Select(d => new IncidentNibrsPropertyDescriptionDto(
                        d.Code,
                        NibrsCodes.PropertyDescription.Describe(d.Code),
                        d.Value,
                        d.DateRecovered,
                        NibrsPropertySegments.EntriesOf(s, d, entries).Select(e => e.ItemNumber).Distinct().ToList(),
                        ValueFixed: d.Value is { } value
                                    && NibrsPropertySegments.FixedValues.TryGetValue(d.Code, out var fixedValue)
                                    && fixedValue == value))
                    .ToList(),
                s.StolenVehicles,
                s.RecoveredVehicles,
                s.Drugs.Select(IncidentNibrsDrugEntryDto.From).ToList(),
                Derived: derivesNone && s.LossType == NibrsCodes.LossNone))
            .ToList();

        var agencyOrder = context.DrugPriorityList;
        var priority = NibrsDrugPriorities.Effective(incident.NibrsDrugPriorityCodes, agencyOrder);
        var ranked = NibrsPropertyDrugs.Ranked(NibrsPropertySegments.SeizedDrugEntries(incident, entries), priority);
        var reportedFirst = ranked.Count > NibrsPropertyDrugs.MaxReported
            ? NibrsPropertyDrugs.Reported(ranked, priority).Where(d => d.DrugType != NibrsCodes.DrugOverThreeTypes).ToList()
            : [];
        // The projection's own overflow (D19), only where the state profile has the addendum, as the report.
        var texasOverflow = context.State.HasTexasNibrsAddendum
            ? NibrsPropertySegments.TexasDrugOverflow(incident, entries, agencyOrder)
            : [];

        return new IncidentNibrsPropertyDto(
            Withheld: false,
            segments,
            new IncidentNibrsDrugPriorityDto(
                incident.NibrsDrugPriorityCodes,
                agencyOrder,
                agencyOrder.SequenceEqual(context.State.DefaultNibrsDrugPriority, StringComparer.Ordinal),
                ranked.Select(IncidentNibrsDrugEntryDto.From).ToList(),
                reportedFirst.Select(IncidentNibrsDrugEntryDto.From).ToList(),
                texasOverflow.Select(IncidentNibrsDrugEntryDto.From).ToList()));
    }

    /// <summary>
    /// The findings for this reader (D15): without <c>property.read</c>, a property finding keeps its number, severity and
    /// segment and loses its item and message, which name the report's items, values and roles (D18); the rule's summary
    /// stands for the message. Nothing is dropped, so the counts stay what review and the error badge count.
    /// </summary>
    public static IReadOnlyList<NibrsFinding> Reduce(IReadOnlyList<NibrsFinding> findings, bool canReadProperty) =>
        canReadProperty
            ? findings
            : findings
                .Select(f => f.Segment == NibrsIncidentCheck.PropertySegment
                    ? f with { ItemId = null, ItemLabel = NibrsIncidentCheck.PropertySegment, Message = NibrsRules.Get(f.ErrorNumber).Summary }
                    : f)
                .ToList();

    /// <summary>The None an offense reports without being asked (D9), for a reader who may see the property; otherwise null.</summary>
    public static string? DerivedLoss(Incident incident, IncidentOffense offense, NibrsCheckContext context, bool canReadProperty) =>
        canReadProperty
        && NibrsOffenseFields.UsesProperty(offense.OffenseCode)
        && NibrsPropertySegments.DerivesNone(incident, context.Property ?? [])
            ? NibrsCodes.LossNone
            : null;
}
