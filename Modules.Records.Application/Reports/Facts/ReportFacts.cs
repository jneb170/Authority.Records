namespace Modules.Records.Application.Reports.Facts;

/// <summary>
/// A row of one of the report fact tables (roadmap 1.21, D33): an analysis-shaped copy of a reportable record, at the
/// grain its table's name gives, written only by <see cref="ReportFactBuilder"/>. Every row carries its agency and
/// jurisdiction, so the tenant and agency filters apply to it as to the records. No row holds a name, a personal
/// identifier or typed text: ids are internal keys, and everything else is a code, a date, a number or a flag.
/// </summary>
/// <remarks>
/// The rows are records, so two builds of the same record compare by value: a build that finds the rows already as it
/// would write them writes nothing, and the second look after a write (<see cref="ReportFactBuilder"/>) asks whether the
/// record still builds to what was written.
/// </remarks>
public interface IReportFact
{
    Guid JurisdictionId { get; }
    Guid AgencyId { get; }
}

/// <summary>
/// The columns an incident, offense and victim row share: the incident, its status, its three dates (D3), its place
/// (D6, D42) and the flags that are the incident's own. A breakdown of offenses or victims groups by them without a
/// join to another grain (D22).
/// </summary>
public abstract record IncidentFactColumns : IReportFact
{
    public Guid IncidentId { get; init; }
    public Guid JurisdictionId { get; init; }
    public Guid AgencyId { get; init; }
    public long RecordNumber { get; init; }
    public Guid? OwningUnitId { get; init; }

    /// <summary>The incident's <c>RecordStatus</c>: Open, Closed or Archived (only reportable incidents have facts, D2).</summary>
    public string Status { get; init; } = string.Empty;

    /// <summary>Reopened, amended or returned and waiting for review again: still counted, and said so (D2).</summary>
    public bool AwaitingReview { get; init; }

    /// <summary>
    /// When the offense occurred, in the incident's own zone (the agency's for one with no zone recorded), or the
    /// reported date (else the entered date) when the occurrence is unknown, as NIBRS DE 3 reads it (<see cref="OccurredEstimated"/>).
    /// </summary>
    public DateOnly OccurredDate { get; init; }
    public int OccurredYear { get; init; }
    public int OccurredMonth { get; init; }

    /// <summary>The occurred date as a day number (<see cref="DateOnly.DayNumber"/>), for weeks and 28-day periods.</summary>
    public int OccurredDay { get; init; }

    /// <summary>The hour of day it occurred, 0 to 23; null when the occurrence is unknown.</summary>
    public int? OccurredHour { get; init; }

    /// <summary>The occurrence was unknown and the reported date (else the entered date) stands for it (D3: "date estimated").</summary>
    public bool OccurredEstimated { get; init; }

    /// <summary>The instant it occurred; null when unknown.</summary>
    public DateTime? OccurredAtUtc { get; init; }

    /// <summary>The agency-local date the incident was entered (its creation): what crime and activity counts use (D3).</summary>
    public DateOnly EnteredDate { get; init; }
    public int EnteredYear { get; init; }
    public int EnteredMonth { get; init; }
    public int EnteredDay { get; init; }
    public int EnteredHour { get; init; }
    public DateTime EnteredAtUtc { get; init; }

    /// <summary>
    /// The agency-local date the incident first left Draft (D3): <c>Incident.FirstOpenedAtUtc</c>, else its first
    /// approval's decision, else its creation. A processing date, for the daily activity list and the blotter.
    /// </summary>
    public DateOnly ApprovedDate { get; init; }
    public int ApprovedYear { get; init; }
    public int ApprovedMonth { get; init; }
    public int ApprovedDay { get; init; }
    public int ApprovedHour { get; init; }
    public DateTime ApprovedAtUtc { get; init; }

    /// <summary>The location record on the report, or null ("No location", D6).</summary>
    public Guid? LocationId { get; init; }

    /// <summary>The location's ZIP code as it read when the facts were built, by its five digits (D6, <c>AreaKeys</c>).</summary>
    public string? AreaZip { get; init; }

    /// <summary>The location's city as it read when the facts were built, spaces collapsed and upper-cased (D6).</summary>
    public string? AreaCity { get; init; }

    /// <summary>The location masked to its hundred block (D42).</summary>
    public string? HundredBlock { get; init; }

    /// <summary>Family violence by the agency's state's rule (D5).</summary>
    public bool FamilyViolence { get; init; }

    /// <summary>NIBRS DE 4, A to E, when the incident is cleared exceptionally; null otherwise.</summary>
    public string? ExceptionalClearance { get; init; }

    /// <summary>NIBRS DE 5, the agency-local date it was cleared exceptionally.</summary>
    public DateOnly? ExceptionalClearanceDate { get; init; }
    public int? ExceptionalClearanceYear { get; init; }
    public int? ExceptionalClearanceMonth { get; init; }
    public int? ExceptionalClearanceDay { get; init; }
}

/// <summary><c>IncidentFacts</c>: one row per reportable incident.</summary>
public sealed record IncidentFact : IncidentFactColumns
{
    public string ReviewStatus { get; init; } = string.Empty;

    /// <summary>The incident has at least one Group A offense that is not unfounded.</summary>
    public bool HasGroupAOffense { get; init; }

    /// <summary>The incident has offenses and every one is unfounded: kept in activity measures, left out of crime ones (D2).</summary>
    public bool AllOffensesUnfounded { get; init; }

    public bool BiasMotivation { get; init; }
    public bool FirearmUsed { get; init; }

    /// <summary>A call-for-service number is on the report (its value is not kept).</summary>
    public bool HasCfsNumber { get; init; }

    /// <summary>The incident's event counter when the rows were built (<c>RecordRevision</c>).</summary>
    public long SourceVersion { get; init; }

    /// <summary>The incident's content version when the rows were built (<c>RecordRevision</c>).</summary>
    public Guid SourceContentVersion { get; init; }
}

/// <summary><c>OffenseFacts</c>: one row per incident and NIBRS offense code.</summary>
public sealed record OffenseFact : IncidentFactColumns
{
    public string OffenseCode { get; init; } = string.Empty;

    /// <summary>The FBI category (D5): Violent, Property or Other.</summary>
    public string FbiCategory { get; init; } = string.Empty;

    /// <summary>Person, Property, Society or Not a Crime.</summary>
    public string CrimeAgainst { get; init; } = string.Empty;

    /// <summary>DE 7 is A.</summary>
    public bool Attempted { get; init; }

    /// <summary>DE 7 is U: left out of every crime measure (D2).</summary>
    public bool Unfounded { get; init; }

    /// <summary>DE 9, the location type code.</summary>
    public string? LocationType { get; init; }

    /// <summary>DE 11, the method of entry (burglary).</summary>
    public string? MethodOfEntry { get; init; }

    /// <summary>A firearm among the weapons (DE 13).</summary>
    public bool FirearmUsed { get; init; }

    /// <summary>A bias motivation other than none or unknown (DE 8A).</summary>
    public bool BiasMotivation { get; init; }

    /// <summary>
    /// DE 13, the weapon or force codes, space-separated in the order entered, without the automatic weapon indicator; null
    /// when none was recorded. The builder groups them into categories when the report runs (1.28, "weapon or force").
    /// </summary>
    public string? Weapons { get; init; }

    /// <summary>DE 12, the criminal activity or gang information codes, space-separated in the order entered; null for none.</summary>
    public string? CriminalActivities { get; init; }
}

/// <summary><c>VictimFacts</c>: one row per victim and each offense it is connected to.</summary>
public sealed record VictimFact : IncidentFactColumns
{
    public Guid VictimId { get; init; }
    public string OffenseCode { get; init; } = string.Empty;
    public string FbiCategory { get; init; } = string.Empty;
    public string CrimeAgainst { get; init; } = string.Empty;
    public bool Attempted { get; init; }
    public bool Unfounded { get; init; }

    /// <summary>DE 25, the victim type code.</summary>
    public string VictimType { get; init; } = string.Empty;

    /// <summary>The NIBRS age band (<see cref="ReportAgeBands"/>).</summary>
    public string AgeBand { get; init; } = string.Empty;

    public string? Sex { get; init; }
    public string? Race { get; init; }
    public string? Ethnicity { get; init; }
    public string? ResidentStatus { get; init; }

    /// <summary>An injury other than none (DE 33).</summary>
    public bool InjuryPresent { get; init; }

    /// <summary>The closest relationship to an offender (<see cref="ReportRelationshipCategories"/>).</summary>
    public string RelationshipCategory { get; init; } = string.Empty;
}

/// <summary>The columns an arrest and its charge rows share.</summary>
public abstract record ArrestFactColumns : IReportFact
{
    public Guid ArrestId { get; init; }
    public Guid JurisdictionId { get; init; }
    public Guid AgencyId { get; init; }
    public long RecordNumber { get; init; }
    public Guid? OwningUnitId { get; init; }
    public string Status { get; init; } = string.Empty;

    /// <summary>The arrest date in the arrest's own zone (NIBRS DE 42's rule).</summary>
    public DateOnly ArrestDate { get; init; }
    public int ArrestYear { get; init; }
    public int ArrestMonth { get; init; }
    public int ArrestDay { get; init; }

    /// <summary>The hour of the arrest; null when no time was entered.</summary>
    public int? ArrestHour { get; init; }
    public DateTime? ArrestedAtUtc { get; init; }

    /// <summary>DE 43, the type of arrest (O, S, T).</summary>
    public string? ArrestType { get; init; }

    /// <summary>DE 45, the arrest offense recorded for NIBRS.</summary>
    public string? NibrsArrestOffenseCode { get; init; }

    /// <summary>The charge the arrest is counted under (D8); null when it is not decided.</summary>
    public Guid? MostSeriousChargeId { get; init; }

    /// <summary>That charge's level, as its DPS code (FX to M*), or its catalog level outside Texas.</summary>
    public string? MostSeriousLevel { get; init; }

    /// <summary>That charge's NIBRS code.</summary>
    public string? MostSeriousNibrsCode { get; init; }

    /// <summary>The person arrested: their name record, for distinct arrestees.</summary>
    public Guid? PersonNameId { get; init; }

    /// <summary>The person's NIBRS age band at the arrest, from the arrest's own copy of the person.</summary>
    public string AgeBand { get; init; } = string.Empty;

    public string? Sex { get; init; }
    public string? Race { get; init; }
    public string? Ethnicity { get; init; }

    public Guid? LocationId { get; init; }
    public string? AreaZip { get; init; }
    public string? AreaCity { get; init; }
    public string? HundredBlock { get; init; }

    public int ChargeCount { get; init; }
}

/// <summary><c>ArrestFacts</c>: one row per reportable arrest (past Draft, not deleted).</summary>
public sealed record ArrestFact : ArrestFactColumns
{
    public long SourceVersion { get; init; }
    public Guid SourceContentVersion { get; init; }
}

/// <summary><c>ArrestChargeFacts</c>: one row per arrest and charge.</summary>
public sealed record ArrestChargeFact : ArrestFactColumns
{
    public Guid ChargeId { get; init; }

    /// <summary>The charge's level, as <see cref="ArrestFactColumns.MostSeriousLevel"/> gives one.</summary>
    public string? Level { get; init; }

    /// <summary>The charge's NIBRS code, its FBI category and its crime-against value.</summary>
    public string? NibrsCode { get; init; }
    public string? FbiCategory { get; init; }
    public string? CrimeAgainst { get; init; }

    /// <summary>The Texas DPS offense code, for a Texas agency's charge (D44).</summary>
    public string? DpsOffenseCode { get; init; }
}

/// <summary>The columns a citation and its violation rows share.</summary>
public abstract record CitationFactColumns : IReportFact
{
    public Guid CitationId { get; init; }
    public Guid JurisdictionId { get; init; }
    public Guid AgencyId { get; init; }
    public long RecordNumber { get; init; }
    public Guid? OwningUnitId { get; init; }
    public string Status { get; init; } = string.Empty;

    /// <summary>The issue date in the citation's own zone.</summary>
    public DateOnly IssueDate { get; init; }
    public int IssueYear { get; init; }
    public int IssueMonth { get; init; }
    public int IssueDay { get; init; }
    public int? IssueHour { get; init; }
    public DateTime? IssuedAtUtc { get; init; }

    public Guid? CourtId { get; init; }

    /// <summary>
    /// The officer printed on the citation (D16): their name record ("name:" and its id), else their badge or identifier
    /// trimmed and upper-cased ("badge:" and it), else null for "Not recorded". Never the user who typed it in.
    /// </summary>
    public string? OfficerKey { get; init; }

    /// <summary>The person cited: their name record.</summary>
    public Guid? PersonNameId { get; init; }

    public string AgeBand { get; init; } = string.Empty;
    public string? Sex { get; init; }
    public string? Race { get; init; }
    public string? Ethnicity { get; init; }

    public Guid? LocationId { get; init; }
    public string? AreaZip { get; init; }
    public string? AreaCity { get; init; }
    public string? HundredBlock { get; init; }

    public int ViolationCount { get; init; }
}

/// <summary><c>CitationFacts</c>: one row per issued citation that is not deleted.</summary>
public sealed record CitationFact : CitationFactColumns
{
    public long SourceVersion { get; init; }
    public Guid SourceContentVersion { get; init; }
}

/// <summary><c>ViolationFacts</c>: one row per issued citation and charge.</summary>
public sealed record ViolationFact : CitationFactColumns
{
    public Guid ChargeId { get; init; }
    public string? Level { get; init; }
    public string? NibrsCode { get; init; }
    public string? FbiCategory { get; init; }
    public string? CrimeAgainst { get; init; }
    public string? DpsOffenseCode { get; init; }
}

/// <summary>
/// <c>ClearanceFacts</c>: one row per reportable incident and each reportable arrest or citation whose link reports it
/// as the incident's arrestee (D7). Written by the incident's builder, so it always agrees with the incident's rows.
/// </summary>
public sealed record ClearanceFact : IReportFact
{
    public Guid IncidentId { get; init; }

    /// <summary>The arrest's or citation's id.</summary>
    public Guid SourceId { get; init; }

    /// <summary><see cref="ReportFactRecordTypes.Arrest"/> or <see cref="ReportFactRecordTypes.Citation"/>.</summary>
    public string SourceType { get; init; } = string.Empty;

    public Guid JurisdictionId { get; init; }

    /// <summary>The incident's agency.</summary>
    public Guid AgencyId { get; init; }

    /// <summary>The incident's owning unit.</summary>
    public Guid? OwningUnitId { get; init; }

    /// <summary>The date it cleared the incident: the arrest date (DE 42) or the citation's issue date, in its own zone.</summary>
    public DateOnly ClearedDate { get; init; }
    public int ClearedYear { get; init; }
    public int ClearedMonth { get; init; }
    public int ClearedDay { get; init; }
}

/// <summary><c>CaseFacts</c>: one row per case whose incident is reportable (neither voided nor deleted).</summary>
public sealed record CaseFact : IReportFact
{
    public Guid CaseId { get; init; }
    public Guid IncidentId { get; init; }
    public Guid JurisdictionId { get; init; }
    public Guid AgencyId { get; init; }
    public long IncidentRecordNumber { get; init; }

    /// <summary>The incident's owning unit.</summary>
    public Guid? OwningUnitId { get; init; }

    /// <summary><c>CaseStatus</c>: Unassigned, Active, the pending statuses, Suspended or Closed.</summary>
    public string Status { get; init; } = string.Empty;
    public string? Disposition { get; init; }
    public Guid? AssignedUnitId { get; init; }
    public Guid? InvestigatorUserId { get; init; }

    /// <summary>The agency-local date the case was opened.</summary>
    public DateOnly OpenedDate { get; init; }
    public int OpenedYear { get; init; }
    public int OpenedMonth { get; init; }
    public int OpenedDay { get; init; }

    /// <summary>The agency-local date of the current assignment; null while unassigned.</summary>
    public DateOnly? AssignedDate { get; init; }
    public int? AssignedYear { get; init; }
    public int? AssignedMonth { get; init; }
    public int? AssignedDay { get; init; }

    /// <summary>The agency-local date the case was closed; null while it is not.</summary>
    public DateOnly? ClosedDate { get; init; }
    public int? ClosedYear { get; init; }
    public int? ClosedMonth { get; init; }
    public int? ClosedDay { get; init; }

    /// <summary>The agency-local date the status last changed (a suspended case is aged from it, D9).</summary>
    public DateOnly StatusChangedDate { get; init; }

    /// <summary>The agency-local date of the latest activity, for "stalled" computed when the report runs (D9).</summary>
    public DateOnly? LastActivityDate { get; init; }

    /// <summary>The agency-local date of the first activity logged since the current assignment (D9, time to first activity).</summary>
    public DateOnly? FirstActivityDate { get; init; }

    public int OpenTaskCount { get; init; }

    /// <summary>The earliest due date of an open task, for "task overdue" computed when the report runs.</summary>
    public DateOnly? NextTaskDueOn { get; init; }

    public string? ScreeningDecision { get; init; }
    public int SolvabilityFactorCount { get; init; }
    public string? LatestFilingStatus { get; init; }

    /// <summary>The case's event counter when the rows were built.</summary>
    public long SourceVersion { get; init; }
}

/// <summary>
/// <c>ReportFactAreas</c>: which area of one of the agency's layers a counted record is in (roadmap 1.12, D24), one row per record and layer its
/// record is stamped in (<see cref="Modules.Records.Domain.Entities.Areas.ReportAreaStamp"/>). A record not stamped in a layer yet has none.
/// </summary>
/// <remarks>
/// It says where the record happened, so it is read only for the rows of records the reader was found to see, and only for a reader who may read
/// locations (<see cref="ReportFactVisibility.AreasIn"/>).
/// </remarks>
public sealed record ReportFactArea : IReportFact
{
    /// <summary>The incident's, arrest's or citation's id.</summary>
    public Guid RecordId { get; init; }

    public Guid LayerId { get; init; }

    /// <summary><see cref="ReportFactRecordTypes.Incident"/>, <see cref="ReportFactRecordTypes.Arrest"/> or <see cref="ReportFactRecordTypes.Citation"/>.</summary>
    public string RecordType { get; init; } = string.Empty;

    public Guid JurisdictionId { get; init; }
    public Guid AgencyId { get; init; }

    /// <summary>
    /// The area's code in capitals, so that one a later version of the layer writes otherwise ("n1", "N1") is still one row of a report; null for a
    /// record in no area, which <see cref="Method"/> tells apart.
    /// </summary>
    public string? AreaCode { get; init; }

    /// <summary>One of <see cref="Modules.Records.Domain.Entities.Areas.AreaAssignmentMethods"/>.</summary>
    public string Method { get; init; } = string.Empty;

    /// <summary>The record happened before the layer's first boundaries, which it was placed by (D21): a report that counts it says so.</summary>
    public bool Retro { get; init; }
}

/// <summary>The kinds of record the fact tables are built from, and the kinds of request the queue holds.</summary>
public static class ReportFactRecordTypes
{
    public const string Incident = "Incident";
    public const string Arrest = "Arrest";
    public const string Citation = "Citation";
    public const string Case = "Case";

    /// <summary>A location corrected: every record at it is queued (D33).</summary>
    public const string Location = "Location";

    /// <summary>A charge of the catalog changed: every arrest and citation holding it is queued (D33).</summary>
    public const string Charge = "Charge";

    /// <summary>Every record of the agency: the first fill, or a change to a setting every row depends on (D33, D34).</summary>
    public const string Agency = "Agency";

    public const int MaxLength = 20;

    /// <summary>The types whose rows a builder writes.</summary>
    public static readonly IReadOnlyList<string> Records = [Incident, Arrest, Citation, Case];
}

/// <summary>The NIBRS age bands the fact rows keep (the builder's victim, arrestee and cited person ages).</summary>
public static class ReportAgeBands
{
    public const string Under10 = "0-9";
    public const string From10To17 = "10-17";
    public const string From18To24 = "18-24";
    public const string From25To34 = "25-34";
    public const string From35To44 = "35-44";
    public const string From45To54 = "45-54";
    public const string From55To64 = "55-64";
    public const string From65 = "65+";
    public const string Unknown = "Unknown";

    public const int MaxLength = 10;

    public static readonly IReadOnlyList<string> All =
        [Under10, From10To17, From18To24, From25To34, From35To44, From45To54, From55To64, From65, Unknown];

    /// <summary>The band of an age in whole years; <see cref="Unknown"/> for none.</summary>
    public static string Of(int? age) => age switch
    {
        null or < 0 => Unknown,
        < 10 => Under10,
        < 18 => From10To17,
        < 25 => From18To24,
        < 35 => From25To34,
        < 45 => From35To44,
        < 55 => From45To54,
        < 65 => From55To64,
        _ => From65,
    };
}

/// <summary>How a victim was related to the offenders, by the closest relationship recorded (the builder's victim field).</summary>
public static class ReportRelationshipCategories
{
    public const string Family = "Family";
    public const string IntimatePartner = "IntimatePartner";
    public const string Acquaintance = "Acquaintance";
    public const string Stranger = "Stranger";
    public const string Unknown = "Unknown";

    public const int MaxLength = 20;

    private static readonly IReadOnlySet<string> Partners = new HashSet<string>(StringComparer.Ordinal) { "SE", "CS", "XS", "BG", "XR" };
    private static readonly IReadOnlySet<string> Relatives = new HashSet<string>(StringComparer.Ordinal)
    {
        "PA", "SB", "CH", "GP", "GC", "IL", "SP", "SC", "SS", "OF",
    };
    private static readonly IReadOnlySet<string> Strangers = new HashSet<string>(StringComparer.Ordinal) { "ST" };
    private static readonly IReadOnlySet<string> Unknowns = new HashSet<string>(StringComparer.Ordinal) { "RU" };

    /// <summary>The closest category among the codes: an intimate partner, then family, then an acquaintance, then a stranger.</summary>
    public static string Of(IEnumerable<string> relationshipCodes)
    {
        var codes = relationshipCodes.ToHashSet(StringComparer.Ordinal);
        if (codes.Overlaps(Partners))
            return IntimatePartner;
        if (codes.Overlaps(Relatives))
            return Family;
        if (codes.Except(Strangers).Except(Unknowns).Any())
            return Acquaintance;
        if (codes.Overlaps(Strangers))
            return Stranger;
        return Unknown;
    }
}
