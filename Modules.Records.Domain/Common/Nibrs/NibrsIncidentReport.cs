using System.Globalization;
using System.Text.Json.Serialization;
using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The reportable projection (roadmap 1.2, specification section 5): what a record would report, as typed segment
/// records of NIBRS codes. It does not choose a file format; 1.15 encodes it as the fixed-width file or as DPS's XML.
/// Its fingerprint (<see cref="NibrsReportFingerprint"/>) says whether a report the state accepted still matches the
/// record.
/// </summary>
public static class NibrsReportProjection
{
    /// <summary>
    /// The projection's version. Raise it when a code change alters the canonical form of reports whose reported content
    /// has not changed (a data element written for every report, a value read or written differently), so every accepted
    /// report's fingerprint differs from the record's and the tracker marks it "resubmit it whole" rather than name
    /// segments that did not really change. A change that leaves every existing projection's bytes alone and adds only to
    /// the reports that now report more need not raise it: 1.10N's Property Segment still writes <c>count=0</c> for a
    /// report with none, so only reports that gain a Property Segment are marked changed, in that segment (specification
    /// 1.10N, D13). <c>NibrsReportProjectionTests</c> pins the bytes of a report with no property.
    /// </summary>
    public const int ProjectionVersion = 1;

    /// <summary>DE 4 when the incident is not cleared exceptionally: N = Not Applicable.</summary>
    public const string NotApplicable = "N";

    /// <summary>A yes-or-no data element as NIBRS writes it: Y, N, or blank (null) when it is not answered.</summary>
    public static string? YesNo(bool? value) => value switch { true => "Y", false => "N", null => null };

    /// <summary>A list of codes in a fixed order, so the order they were entered in never changes a report.</summary>
    internal static IReadOnlyList<string> Sorted(IEnumerable<string>? codes) =>
        (codes ?? []).Order(StringComparer.Ordinal).ToList();
}

/// <summary>A report built by the projection: a Group A Incident Report or a Group B Arrest Report.</summary>
public interface INibrsReport
{
    /// <summary>The projection version it was built with (<see cref="NibrsReportProjection.ProjectionVersion"/>).</summary>
    int Version { get; }

    NibrsReportType ReportType { get; }

    /// <summary>DE 1, the agency's ORI; null when it is not set. Never part of the fingerprint.</summary>
    string? Ori { get; }

    /// <summary>What a delete action names the report by.</summary>
    NibrsReportKeys Keys { get; }
}

/// <summary>
/// The Administrative Segment (Level 1) less DE 1, which the report carries apart because it is the agency's, not the
/// incident's: DE 2, DE 2A, DE 3 with its report date indicator and hour, DE 4 and DE 5.
/// </summary>
/// <param name="IncidentNumber">DE 2, trimmed and in capitals (lower-case letters are reported in capitals).</param>
/// <param name="IncidentDate">DE 3: the incident's date in its own zone, or the date the report was taken when that is unknown.</param>
/// <param name="ReportDateIndicator">DE 3: R when <paramref name="IncidentDate"/> is the report date; blank (null) otherwise.</param>
/// <param name="IncidentHour">DE 3: the hour, 00 to 23; blank (null) when unknown (an exact local 00:00, or a report date).</param>
/// <param name="CargoTheft">DE 2A: Y, N or blank; null as well for an agency that does not report DE 2A (setting <c>NibrsReportsCargoTheft</c>).</param>
/// <param name="ExceptionalClearance">DE 4: A to E, or N = Not Applicable.</param>
/// <param name="ExceptionalClearanceDate">DE 5, with a DE 4 of A to E.</param>
public sealed record NibrsAdministrativeSegment(
    string IncidentNumber,
    DateOnly? IncidentDate,
    string? ReportDateIndicator,
    string? IncidentHour,
    string? CargoTheft,
    string ExceptionalClearance,
    DateOnly? ExceptionalClearanceDate);

/// <summary>The Offense Segment (Level 2): DE 6 to DE 13. Multi-valued elements are in code order.</summary>
/// <param name="Weapons">DE 13, each written as the code with A after it when automatic (11A).</param>
public sealed record NibrsOffenseSegment(
    string OffenseCode,
    string? AttemptedCompleted,
    IReadOnlyList<string> OffenderSuspectedOfUsing,
    IReadOnlyList<string> BiasMotivations,
    string? LocationType,
    int? PremisesEntered,
    string? MethodOfEntry,
    IReadOnlyList<string> CriminalActivities,
    IReadOnlyList<string> Weapons);

/// <summary>
/// The Property Segment (Level 3): DE 14 to DE 22, one per loss type (error 376), derived by
/// <see cref="NibrsPropertySegments"/> from the report's property and the offenses' answers (roadmap 1.10N). Filling it
/// did not raise <see cref="NibrsReportProjection.ProjectionVersion"/>: a report with no Property Segment projects to the
/// bytes it did before (specification 1.10N, D13).
/// </summary>
/// <param name="LossType">DE 14: an official role's value, or 1 = None and 8 = Unknown from the offenses' answers.</param>
/// <param name="Descriptions">DE 15 to 17: up to ten, in code order; none for None and Unknown (352).</param>
/// <param name="StolenVehicles">DE 18, on the Stolen segment with a completed 240; blank otherwise.</param>
/// <param name="RecoveredVehicles">DE 19, on the Recovered segment with a completed 240; blank otherwise.</param>
/// <param name="Drugs">
/// DE 20 to 22, up to three (<see cref="NibrsPropertyDrugs"/>): the seized drugs of a drug case on the Seized segment, the
/// drug types not seized on the None segment of a 35A answered None; empty otherwise.
/// </param>
public sealed record NibrsPropertySegment(
    string LossType,
    IReadOnlyList<NibrsPropertyDescription> Descriptions,
    int? StolenVehicles,
    int? RecoveredVehicles,
    IReadOnlyList<NibrsDrugEntry> Drugs);

/// <summary>One DE 15 Property Description of a Property Segment, with its value and date recovered.</summary>
/// <param name="Value">DE 16 in whole dollars: blank only for seized drugs in a drug case, or when no value was recorded (301).</param>
/// <param name="DateRecovered">DE 17, in the Recovered segment only: the earliest recovery date of its items.</param>
public sealed record NibrsPropertyDescription(string Code, long? Value, DateOnly? DateRecovered);

/// <summary>One suspected drug of a Property Segment: DE 20, and DE 21 and DE 22 unless the drug type is X or not seized.</summary>
/// <param name="Quantity">DE 21 with up to three decimals: 1 with XX (sent to the lab), null for X and for a drug type not seized.</param>
/// <param name="Measurement">DE 22, null for X and for a drug type not seized.</param>
public sealed record NibrsDrugEntry(string DrugType, decimal? Quantity, string? Measurement);

/// <summary>The Victim Segment (Level 4): DE 23 to DE 35. Multi-valued elements are in code order, relationships by offender.</summary>
/// <param name="Relationships">DE 34 and DE 35: the offender's sequence number and the relationship code.</param>
public sealed record NibrsVictimSegment(
    int SequenceNumber,
    IReadOnlyList<string> OffenseCodes,
    string VictimType,
    string? OfficerActivity,
    string? OfficerAssignment,
    string? OfficerOtherOri,
    string? Age,
    string? Sex,
    string? Race,
    string? Ethnicity,
    string? ResidentStatus,
    IReadOnlyList<string> Circumstances,
    string? JustifiableHomicideCircumstance,
    IReadOnlyList<string> Injuries,
    IReadOnlyList<NibrsRelationship> Relationships);

/// <summary>The Offender Segment (Level 5): DE 36 to DE 39A. The unknown offender (00) has no descriptors.</summary>
public sealed record NibrsOffenderSegment(int SequenceNumber, string? Age, string? Sex, string? Race, string? Ethnicity);

/// <summary>
/// The Arrestee Segment (Level 6), or a Group B Arrest Report's arrestee (Level 7): DE 40 to DE 52, from the
/// apprehension's primary record (specification section 2).
/// </summary>
/// <param name="SequenceNumber">DE 40; 01 on a Group B report.</param>
/// <param name="TransactionNumber">DE 41, derived from the primary record's number.</param>
/// <param name="ArrestDate">DE 42, the primary record's date in its own zone.</param>
/// <param name="TypeOfArrest">DE 43; a citation is always S.</param>
/// <param name="MultipleArresteeIndicator">DE 44: C, M or N; null on a Group B report, which has no DE 44.</param>
/// <param name="ArmedWith">DE 46, in code order, each with A after it when automatic.</param>
public sealed record NibrsArresteeSegment(
    int SequenceNumber,
    string TransactionNumber,
    DateOnly ArrestDate,
    string? TypeOfArrest,
    string? MultipleArresteeIndicator,
    string? ArrestOffenseCode,
    IReadOnlyList<string> ArmedWith,
    string? Age,
    string? Sex,
    string? Race,
    string? Ethnicity,
    string? ResidentStatus,
    string? JuvenileDisposition)
{
    /// <summary>The segment for <paramref name="apprehension"/>, from its primary record.</summary>
    public static NibrsArresteeSegment From(NibrsApprehension apprehension, int sequenceNumber, string? multipleArresteeIndicator)
    {
        var primary = apprehension.Primary;
        var details = primary.Details;
        return new NibrsArresteeSegment(
            sequenceNumber,
            apprehension.TransactionNumber.Value,
            primary.ArrestDate,
            primary.TypeOfArrest,
            multipleArresteeIndicator,
            apprehension.ArrestOffenseCode,
            NibrsReportProjection.Sorted((details.ArmedWith ?? []).Select(w => w.ToString())),
            details.Age,
            details.Sex,
            details.Race,
            details.Ethnicity,
            details.ResidentStatus,
            details.JuvenileDisposition);
    }
}

/// <summary>Texas DPS Segment 8, the family violence indicator (data element T2): its effective value.</summary>
/// <param name="FamilyViolence">Y or N; blank (null) while a relationship of OK or CO needs the officer's choice (T-850).</param>
public sealed record TexasFamilyViolenceSegment(string? FamilyViolence);

/// <summary>
/// Texas DPS Segment 8's drug seizure part (roadmap 1.10N, D17 and D19), present when the incident has a drug overflow or
/// drug seizure data. Segment 8 is one record with the family violence indicator (1.15 writes them together); when only
/// this part is present, the indicator (T2) is blank, as the report then has no <see cref="TexasFamilyViolenceSegment"/>
/// (open question 5, built as recommended).
/// </summary>
/// <param name="Drugs">
/// The drug overflow (D19): past three seized drug entries in a drug case, every entry after the two Segment 3 reports beside
/// X, up to fourteen (drug types 4 to 17), picked by D7's order and written in code order. Each is a checked drug line's entry (D6), so T-822 to T-829,
/// T-848 and T-884 hold by construction, and X is in Segment 3's seized drugs exactly when this has an entry (T-840, T-841; an
/// X among a 35A's drug types not seized has none, the check's T-841).
/// </param>
/// <param name="MarijuanaFieldType">T4, 1 to 4; blank when no field or garden was seized.</param>
/// <param name="MarijuanaFieldCount">T5, 1 to 9, with T4.</param>
/// <param name="Labs">T6 for each T7 drug type, in the order of character spaces 259 to 264; blank where none were seized.</param>
/// <param name="Precursors">T8 and T9, up to six, in the order of the T9 list.</param>
public sealed record TexasDrugSeizureSegment(
    IReadOnlyList<NibrsDrugEntry> Drugs,
    int? MarijuanaFieldType,
    int? MarijuanaFieldCount,
    IReadOnlyList<int?> Labs,
    IReadOnlyList<TexasPrecursorChemical> Precursors);

/// <summary>
/// One Texas DPS Segment 9 line, the sexual assault segment (T-930: one per victim and offender). Its incident number,
/// date and hour are the Administrative Segment's (T-933, T-941, T-944).
/// </summary>
/// <param name="Codes">The Texas sex offense codes, 01 to 09, in code order.</param>
/// <param name="ArrestTransactionNumber">
/// From a reportable apprehension of that offender's person with DE 45 370 or 90C (T-936); blank when there is none,
/// and always for a standalone Segment 9 (T-943).
/// </param>
/// <param name="ArresteeSequenceNumber">That apprehension's DE 40 on this incident.</param>
/// <param name="Extended">The line's own demographics and offense data, for a line with 03, 06 or 08 (T-935).</param>
public sealed record TexasSexualAssaultSegment(
    int VictimSequenceNumber,
    int OffenderSequenceNumber,
    IReadOnlyList<string> Codes,
    string? ArrestTransactionNumber,
    int? ArresteeSequenceNumber,
    TexasSexualAssaultExtendedSegment? Extended);

/// <summary>
/// A Segment 9 line's extended block. Ages are reported as the youngest age of a range, as DPS's Segment 9 notes
/// require; lists are in code order.
/// </summary>
public sealed record TexasSexualAssaultExtendedSegment(
    string? VictimAge,
    string? VictimSex,
    string? VictimRace,
    string? VictimEthnicity,
    string? OffenderAge,
    string? OffenderSex,
    string? OffenderRace,
    string? OffenderEthnicity,
    string? Relationship,
    IReadOnlyList<string> Weapons,
    IReadOnlyList<string> Injuries,
    string? LocationType,
    IReadOnlyList<string> OffenderSuspectedOfUsing,
    IReadOnlyList<string> BiasMotivations);

/// <summary>
/// A Group A Incident Report as the projection builds it (roadmap 1.2, specification section 5): the Administrative,
/// Offense, Property (roadmap 1.10N), Victim, Offender and Arrestee segments, and for an agency whose state has
/// the Texas DPS addendum, Segment 8 (family violence) and the Segment 9 lines. Segments are in sequence order.
/// </summary>
/// <param name="Ori">DE 1. Kept with the report and its keys, never in the fingerprint: an ORI change is an agency-level event the records staff resolve with the state program.</param>
/// <param name="TexasFamilyViolence">Segment 8, when the agency's state has the addendum and the indicator applies.</param>
/// <param name="TexasSexualAssault">Segment 9's lines, when the agency's state has the addendum.</param>
/// <param name="TexasDrugSeizure">
/// Segment 8's drug seizure part (roadmap 1.10N), when the agency's state has the addendum and the incident has a drug
/// overflow or drug seizure data; null otherwise, which is also what a report accepted before it existed reads back as.
/// </param>
public sealed record NibrsIncidentReport(
    string? Ori,
    NibrsAdministrativeSegment Administrative,
    IReadOnlyList<NibrsOffenseSegment> Offenses,
    IReadOnlyList<NibrsPropertySegment> Property,
    IReadOnlyList<NibrsVictimSegment> Victims,
    IReadOnlyList<NibrsOffenderSegment> Offenders,
    IReadOnlyList<NibrsArresteeSegment> Arrestees,
    TexasFamilyViolenceSegment? TexasFamilyViolence,
    IReadOnlyList<TexasSexualAssaultSegment> TexasSexualAssault,
    TexasDrugSeizureSegment? TexasDrugSeizure = null) : INibrsReport
{
    public int Version { get; init; } = NibrsReportProjection.ProjectionVersion;

    [JsonIgnore]
    public NibrsReportType ReportType => NibrsReportType.GroupAIncident;

    /// <summary>The ORI, DE 2 and DE 3.</summary>
    [JsonIgnore]
    public NibrsReportKeys Keys => new(Ori, Administrative.IncidentNumber, Administrative.IncidentDate);

    /// <summary>
    /// Why <paramref name="incident"/> is not a Group A Incident Report now, or null when it is. It is one when it is
    /// past Draft, not voided or deleted, and reports a Group A offense or, for an agency whose state has the Texas
    /// addendum, a Segment 9 line (a standalone Segment 9, DPS "Standalone Segment 9 submissions"). A draft is
    /// reported with its arrestees once it is opened.
    /// </summary>
    public static NibrsNotReported? WhyNotReported(Incident incident, NibrsCheckContext context)
    {
        if (incident.IsDeleted)
            return new(NibrsNotReportedReason.Deleted, "The incident is deleted.");
        if (incident.Status == RecordStatus.Voided)
            return new(NibrsNotReportedReason.Voided, "The incident is voided.");
        if (incident.Status == RecordStatus.Draft)
            return new(NibrsNotReportedReason.Draft, "The incident is a draft; it is reported once it is opened.");
        if (incident.Offenses.Count == 0 && !(context.State.HasTexasNibrsAddendum && incident.TexasSexOffenses.Count > 0))
        {
            return new(NibrsNotReportedReason.NoGroupAOffense, context.State.HasTexasNibrsAddendum
                ? "The incident reports no Group A offense and no Texas sexual assault segment."
                : "The incident reports no Group A offense.");
        }

        return null;
    }

    /// <summary>
    /// Builds the report from the same inputs as <see cref="NibrsIncidentCheck.Run"/>: the incident and the context
    /// the application layer builds (<c>IncidentNibrsContext</c>), which holds DE 1, DE 3, the cargo theft setting,
    /// the state, the incident's Arrestee Segments and its property. Pure: it reads nothing else. While the context
    /// carries no property (<see cref="NibrsCheckContext.Property"/> null), no Property Segment is written, so a record
    /// projects as it did before the property was loaded (specification 1.10N, D11).
    /// </summary>
    public static NibrsIncidentReport Build(Incident incident, NibrsCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(incident);
        ArgumentNullException.ThrowIfNull(context);

        var administrative = new NibrsAdministrativeSegment(
            incident.IncidentNum.Trim().ToUpperInvariant(),
            context.IncidentDate,
            context.IsReportDate ? "R" : null,
            // DE 3: no hour with a report date, and none when the time is not known.
            context.IsReportDate || context.IncidentHour is not { } hour ? null : hour.ToString("00", CultureInfo.InvariantCulture),
            // DE 2A only for an agency that reports it; then as the record holds it (errors 119 and 122 say what is wrong).
            context.ReportsCargoTheft ? NibrsReportProjection.YesNo(incident.CargoTheft) : null,
            incident.ExceptionalClearance ?? NibrsReportProjection.NotApplicable,
            incident.ExceptionalClearanceDate);

        // One offense per code (error 251), so the code orders them whatever order they were added in.
        var offenses = incident.Offenses
            .OrderBy(o => o.OffenseCode, StringComparer.Ordinal)
            .Select(o => new NibrsOffenseSegment(
                o.OffenseCode,
                o.AttemptedCompleted,
                NibrsReportProjection.Sorted(o.OffenderSuspectedOfUsingCodes),
                NibrsReportProjection.Sorted(o.BiasMotivationCodes),
                o.LocationType,
                o.PremisesEntered,
                o.MethodOfEntry,
                NibrsReportProjection.Sorted(o.CriminalActivityCodes),
                NibrsReportProjection.Sorted(o.WeaponList.Select(w => w.ToString()))))
            .ToList();

        var victims = incident.Victims
            .OrderBy(v => v.SequenceNumber)
            .Select(v => new NibrsVictimSegment(
                v.SequenceNumber,
                NibrsReportProjection.Sorted(v.OffenseCodeList),
                v.VictimType,
                v.OfficerActivity,
                v.OfficerAssignment,
                v.OfficerOtherOri,
                v.Age,
                v.Sex,
                v.Race,
                v.Ethnicity,
                v.ResidentStatus,
                NibrsReportProjection.Sorted(v.CircumstanceCodes),
                v.JustifiableHomicideCircumstance,
                NibrsReportProjection.Sorted(v.InjuryCodes),
                v.RelationshipList.OrderBy(r => r.OffenderSequenceNumber).ToList()))
            .ToList();

        var offenders = incident.Offenders
            .OrderBy(o => o.SequenceNumber)
            .Select(o => new NibrsOffenderSegment(o.SequenceNumber, o.Age, o.Sex, o.Race, o.Ethnicity))
            .ToList();

        var arrestees = context.ArresteeList
            .OrderBy(a => a.SequenceNumber)
            .Select(a => NibrsArresteeSegment.From(a.Apprehension, a.SequenceNumber, a.MultipleArresteeIndicator))
            .ToList();

        // Segments 8 and 9 only where the state profile has the DPS addendum; data kept from before a change of state
        // is not reported (specification section 3; 1.10N, D17).
        TexasFamilyViolenceSegment? familyViolence = null;
        IReadOnlyList<TexasSexualAssaultSegment> sexualAssault = [];
        TexasDrugSeizureSegment? drugSeizure = null;
        if (context.State.HasTexasNibrsAddendum)
        {
            var indicator = Nibrs.TexasFamilyViolence.Evaluate(incident);
            if (indicator.Applies)
                familyViolence = new TexasFamilyViolenceSegment(NibrsReportProjection.YesNo(indicator.Effective));

            sexualAssault = incident.TexasSexOffenses
                .OrderBy(l => l.VictimSequenceNumber).ThenBy(l => l.OffenderSequenceNumber)
                .Select(l => SexualAssaultLine(l, incident, context))
                .ToList();

            drugSeizure = DrugSeizure(incident, context);
        }

        var property = context.Property is { } entries ? NibrsPropertySegments.Build(incident, entries, context.DrugPriorityList) : [];

        return new NibrsIncidentReport(context.Ori, administrative, offenses, property, victims, offenders, arrestees, familyViolence, sexualAssault, drugSeizure);
    }

    /// <summary>
    /// Segment 8's drug seizure part (1.10N, D17 and D19): the drug overflow of the report's seized drugs, which needs the
    /// property (none while <see cref="NibrsCheckContext.Property"/> is null, as the Property Segment), and the incident's
    /// fields and gardens, labs and precursors. Null when there is none of them.
    /// </summary>
    private static TexasDrugSeizureSegment? DrugSeizure(Incident incident, NibrsCheckContext context)
    {
        var overflow = context.Property is { } entries
            ? NibrsPropertySegments.TexasDrugOverflow(incident, entries, context.DrugPriorityList)
            : [];
        var seizure = incident.TexasDrugSeizure;
        if (overflow.Count == 0 && seizure is null)
            return null;

        return new TexasDrugSeizureSegment(
            overflow,
            seizure?.MarijuanaFieldType,
            seizure?.MarijuanaFieldCount,
            seizure?.Labs ?? [null, null, null, null, null, null],
            seizure?.Precursors ?? []);
    }

    private static TexasSexualAssaultSegment SexualAssaultLine(IncidentTexasSexOffense line, Incident incident, NibrsCheckContext context)
    {
        // T-936: the arrest transaction and arrestee sequence numbers come from a reportable apprehension of that
        // offender with DE 45 370 or 90C. An arrestee is matched to the offender by the person both link.
        var nameId = incident.Offenders.FirstOrDefault(o => o.SequenceNumber == line.OffenderSequenceNumber)?.NameId;
        var arrestee = nameId is null
            ? null
            : context.ArresteeList
                .OrderBy(a => a.SequenceNumber)
                .FirstOrDefault(a => a.Apprehension.ArrestOffenseCode is "370" or "90C"
                                     && a.Apprehension.Records.Any(r => r.PersonNameId == nameId));

        var extended = line.Extended is { } e
            ? new TexasSexualAssaultExtendedSegment(
                YoungestAge(e.VictimAge, allowInfantCodes: true), e.VictimSex, e.VictimRace, e.VictimEthnicity,
                YoungestAge(e.OffenderAge, allowInfantCodes: false), e.OffenderSex, e.OffenderRace, e.OffenderEthnicity,
                e.Relationship,
                NibrsReportProjection.Sorted((e.Weapons ?? []).Select(w => w.ToString())),
                NibrsReportProjection.Sorted(e.Injuries),
                e.LocationType,
                NibrsReportProjection.Sorted(e.OffenderSuspectedOfUsing),
                NibrsReportProjection.Sorted(e.BiasMotivations))
            : null;

        return new TexasSexualAssaultSegment(
            line.VictimSequenceNumber,
            line.OffenderSequenceNumber,
            NibrsReportProjection.Sorted(line.CodeList),
            arrestee?.Apprehension.TransactionNumber.Value,
            arrestee?.SequenceNumber,
            extended);
    }

    /// <summary>An age as Segment 9 reports it: the youngest age of a range ("2530" is 25), otherwise as entered.</summary>
    internal static string? YoungestAge(string? age, bool allowInfantCodes)
    {
        if (age is null)
            return null;
        return NibrsAge.TryParse(age, allowInfantCodes, out var parsed, out _) && parsed is { IsRange: true, Low: { } low }
            ? low.ToString("00", CultureInfo.InvariantCulture)
            : age;
    }
}

/// <summary>
/// A Group B Arrest Report as the projection builds it (roadmap 1.2, specification section 5): one apprehension's
/// arrestee, from its primary record, with DE 40 = 01 and no DE 44.
/// </summary>
/// <param name="Ori">DE 1. Kept with the report and its keys, never in the fingerprint.</param>
public sealed record NibrsGroupBArrestReport(string? Ori, NibrsArresteeSegment Arrestee) : INibrsReport
{
    public int Version { get; init; } = NibrsReportProjection.ProjectionVersion;

    [JsonIgnore]
    public NibrsReportType ReportType => NibrsReportType.GroupBArrest;

    /// <summary>The ORI, DE 41 and DE 42.</summary>
    [JsonIgnore]
    public NibrsReportKeys Keys => new(Ori, Arrestee.TransactionNumber, Arrestee.ArrestDate);

    /// <summary>
    /// Why the report kept under <paramref name="sourceKind"/> and <paramref name="sourceId"/> is not this
    /// apprehension's Group B Arrest Report now, or null when it is: the apprehension is reported as a Group B report
    /// (<see cref="NibrsApprehensions.Classify"/>) and the source is still its primary record, whose number is DE 41.
    /// The detail can name a linked incident or another record of the apprehension; see <see cref="NibrsNotReported"/>.
    /// </summary>
    public static NibrsNotReported? WhyNotReported(NibrsApprehension apprehension, NibrsArrestReport classification, NibrsArrestSourceKind sourceKind, Guid sourceId)
    {
        var record = sourceKind == NibrsArrestSourceKind.Arrest ? "arrest" : "citation";
        NibrsNotReported? why = classification.Kind switch
        {
            NibrsArrestReportKind.GroupB => null,
            NibrsArrestReportKind.Arrestee => new(NibrsNotReportedReason.ArresteeOnIncident,
                $"The {record} is now reported as an arrestee on a Group A incident, which clears it."),
            NibrsArrestReportKind.WaitingForIncident => new(NibrsNotReportedReason.WaitingForIncident,
                $"The {record}'s arrest offense (DE 45) is a Group A offense; it is reported with its incident."),
            NibrsArrestReportKind.NotReportedYet => new(NibrsNotReportedReason.NotReportedYet,
                $"The {record} is not reportable yet (a draft arrest or an unissued citation)."),
            _ => new(NibrsNotReportedReason.NotReportable, $"The {record} is not reported: {classification.Reason ?? "no NIBRS offense"}"),
        };
        if (why is not null)
            return why;

        return apprehension.Primary.Kind == sourceKind && apprehension.Primary.Id == sourceId
            ? null
            : new(NibrsNotReportedReason.ReportedUnderAnotherRecord,
                $"The apprehension is now reported under {apprehension.Primary.Label}, the person's earliest record of the day.");
    }

    /// <summary>
    /// Builds the report from the same inputs as <see cref="NibrsArrestCheck.Run"/>. Only an apprehension classified as a
    /// Group B Arrest Report has one.
    /// </summary>
    public static NibrsGroupBArrestReport Build(NibrsApprehension apprehension, NibrsArrestReport classification, NibrsArrestCheckContext context)
    {
        ArgumentNullException.ThrowIfNull(apprehension);
        ArgumentNullException.ThrowIfNull(classification);
        ArgumentNullException.ThrowIfNull(context);
        if (classification.Kind != NibrsArrestReportKind.GroupB)
            throw new ArgumentException($"The apprehension is reported as {classification.Kind}, not as a Group B Arrest Report.", nameof(classification));

        return new NibrsGroupBArrestReport(context.Ori, NibrsArresteeSegment.From(apprehension, sequenceNumber: 1, multipleArresteeIndicator: null));
    }
}
