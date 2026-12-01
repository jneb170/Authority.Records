using System.Globalization;
using System.Text.Json.Serialization;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.Reports.Facts;
using Modules.Records.Application.Reports.Measures;
using Modules.Records.Domain.Common;
using Modules.Records.Domain.Common.Nibrs;
using Modules.Records.Domain.Entities;
using M = Modules.Records.Application.Reports.Measures.ReportMeasures;

namespace Modules.Records.Application.Reports.Builder;

/// <summary>What a catalog field may be used as in a definition (D23, D24).</summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<ReportFieldUses>))]
public enum ReportFieldUses
{
    None = 0,

    /// <summary>A row or column of the table (and the bar chart's dimension).</summary>
    Dimension = 1,

    /// <summary>"Is one of" in a filter.</summary>
    Filter = 2,

    /// <summary>A column of row-level output.</summary>
    Row = 4,
}

/// <summary>One value of a coded field: its key (what a filter names and a row's key is) and its label.</summary>
public sealed record ReportFieldValue(string Key, string Label);

/// <summary>
/// One field of the builder's allow-list (D23): what it is, what it may be used as, the permissions it needs beyond its
/// source's read, whether public statistics may use it (D41), and its values when they are a closed list.
/// </summary>
public sealed record ReportFieldDefinition
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    public required ReportFieldUses Uses { get; init; }

    /// <summary>
    /// The permissions it needs beyond its source's read (D23): a dimension or filter without one is refused, naming it
    /// (D25); a column of row-level output without one is left out and named (D11).
    /// </summary>
    public IReadOnlyList<string> Needs { get; init; } = [];

    /// <summary>Whether public statistics may use it (D23, D41). The builder's output is internal whatever this says.</summary>
    public bool PublicSafe { get; init; }

    /// <summary>The field's values, when they are a closed list; null when the values are open (<see cref="ValuesAre"/>).</summary>
    public IReadOnlyList<ReportFieldValue>? Values { get; init; }

    /// <summary>What an open field's values are, for a client and for the validator's message.</summary>
    public string? ValuesAre { get; init; }

    /// <summary>A record can hold several of its values (an offense's weapons): it is in each of their rows.</summary>
    public bool MultiValued { get; init; }

    /// <summary>Sorted by its labels only, never by a measure, and with no top N or threshold (D16, D24).</summary>
    public bool ByNameOnly { get; init; }

    /// <summary>Offered only to an agency whose state profile has the Texas DPS offense code list (D44).</summary>
    public bool TexasOnly { get; init; }

    /// <summary>The value a filter names for a record that has none ("No location", "Not recorded").</summary>
    public const string None = "none";

    internal bool Can(ReportFieldUses use) => (Uses & use) == use;

    /// <summary>Whether <paramref name="value"/> is one this field takes in a filter.</summary>
    internal bool Accepts(string value) => Values is { } values
        ? values.Any(v => v.Key == value)
        : OpenValue(Key, value);

    /// <summary>
    /// A charge level as the facts spell it, or null when <paramref name="value"/> is none: a Texas agency's rows hold the
    /// DPS level code (<c>F1</c>, <c>MA</c>), every other agency's "Felony" or "Misdemeanor" (the charge's level name). Either
    /// is taken in any case and written as the rows hold it.
    /// </summary>
    internal static string? ChargeLevelKey(string value)
    {
        var text = value.Trim();
        if (OffenseLevels.TryFromDpsCode(text, out var level))
            return level.ToDpsCode();
        foreach (var name in (string[])["Felony", "Misdemeanor"])
        {
            if (string.Equals(text, name, StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return null;
    }

    // A ZIP+4 only with its hyphen: nine digits in a row are an SSN's shape, which the audit row would mask.
    private static bool IsZip(string value) => value.Length switch
    {
        5 => value.All(char.IsAsciiDigit),
        10 => value[5] == '-' && value.Remove(5, 1).All(char.IsAsciiDigit),
        _ => false,
    };

    /// <summary>
    /// A DPS offense code as the charge catalog holds it: eight digits (<see cref="Charge.DpsOffenseCodeLength"/>), never
    /// the nine of an SSN or the ten of a phone number.
    /// </summary>
    internal static bool IsDpsOffenseCode(string value) =>
        value.Length == Charge.DpsOffenseCodeLength && value.All(char.IsAsciiDigit);

    /// <summary>The most digits a number a filter names takes (a solvability score, a count of violations).</summary>
    private const int MaxNumberDigits = 3;

    /// <summary>The checks of an open field's values, by its key.</summary>
    private static bool OpenValue(string key, string value) => key switch
    {
        ReportFieldCatalog.OffenseCode => ReportLabelsOf.IsGroupA(value),
        ReportFieldCatalog.NibrsCode or ReportFieldCatalog.NibrsArrestOffense or ReportFieldCatalog.MostSeriousNibrsCode =>
            value == None || NibrsOffenses.IsKnown(value),
        ReportFieldCatalog.OwningUnit or ReportFieldCatalog.AssignedUnit or ReportFieldCatalog.Court
            or ReportFieldCatalog.Charge or ReportFieldCatalog.MostSeriousCharge or ReportFieldCatalog.Investigator =>
            value == None || Guid.TryParseExact(value, "D", out _),
        ReportFieldCatalog.CodeGroup => Guid.TryParseExact(value, "D", out _),
        // D6: a ZIP code is read by its five digits (AreaKeys.Zip), so a value is five digits or a ZIP+4 with its hyphen; a
        // city is words of letters with the marks city names use. So, with the DPS codes' eight digits and the numbers'
        // three, no value a filter takes has an SSN's or a phone number's shape.
        ReportFieldCatalog.Zip => IsZip(value.Trim()),
        ReportFieldCatalog.City => value.Trim().Length > 0
            && value.All(c => char.IsLetter(c) || c is ' ' or '-' or '.' or '\'' or '\u2019'),
        ReportFieldCatalog.Officer => value == None
            || (value.StartsWith("name:", StringComparison.Ordinal) && Guid.TryParseExact(value[5..], "D", out _))
            || (value.StartsWith("badge:", StringComparison.Ordinal) && value.Length > 6),
        ReportFieldCatalog.ChargeLevel or ReportFieldCatalog.MostSeriousLevel => value == None || ChargeLevelKey(value) is not null,
        ReportFieldCatalog.DpsCode => value == None || IsDpsOffenseCode(value),
        ReportFieldCatalog.Solvability or ReportFieldCatalog.ViolationCount => value.Length <= MaxNumberDigits
            && int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 0,
        _ => false,
    };
}

/// <summary>A date that places a record in the period (D3), among the source's.</summary>
/// <param name="Describes">How the counting note names it ("the date the case was opened, in the agency's time zone").</param>
public sealed record ReportDateField(string Key, string Label, string Describes);

/// <summary>
/// One source of the builder (D22): one fact table at one grain, the permission that reads it, the dates that place its
/// records in the period, its measures (from <see cref="ReportMeasures"/>, D1) and its fields.
/// </summary>
public sealed record ReportSourceDefinition
{
    public required string Key { get; init; }
    public required string Label { get; init; }

    /// <summary>What one row is ("Offense: one incident and NIBRS code").</summary>
    public required string Grain { get; init; }

    /// <summary>The permissions that read the source: its record type's read (a case's also its incident's).</summary>
    public required IReadOnlyList<string> Needs { get; init; }

    /// <summary>The dates a record may be placed by; the first is the default.</summary>
    public required IReadOnlyList<ReportDateField> DateFields { get; init; }

    /// <summary>The measures of the source (D24); the first is the default.</summary>
    public required IReadOnlyList<string> Measures { get; init; }

    public required IReadOnlyList<ReportFieldDefinition> Fields { get; init; }

    public ReportFieldDefinition? Field(string? key) => key is null ? null : Fields.FirstOrDefault(f => f.Key == key);

    public ReportDateField? DateField(string? key) => key is null ? DateFields[0] : DateFields.FirstOrDefault(d => d.Key == key);
}

/// <summary>
/// The builder's allow-listed field catalog (roadmap 1.28, <c>Documents/specs/1.21-reports.md</c>, D22 to D24, "Sources
/// and their fields"): fixed in code, so a field is added by a PR with its permission and a test. Every field's value comes
/// from its source's fact table (D33) or, for a field derived from another record (an incident's clearance or case, an
/// arrest's link to an incident), through that record type's visible set (D7, D10, D23). No source offers a name, a date of
/// birth, an identifier, a narrative, a description, a common place name, coordinates or any other typed text; an exact
/// address only as a column of internal row-level output, with <c>location.read</c> (D23).
/// </summary>
public static class ReportFieldCatalog
{
    // ---- Sources (D22) ----
    public const string Incidents = "incidents";
    public const string Offenses = "offenses";
    public const string Victims = "victims";
    public const string Arrests = "arrests";
    public const string ArrestCharges = "arrest-charges";
    public const string Citations = "citations";
    public const string Violations = "violations";
    public const string Cases = "cases";

    // ---- Dates (D3) ----
    public const string Occurred = "occurred";
    public const string Entered = "entered";
    public const string Approved = "approved";
    public const string ArrestDate = "arrest-date";
    public const string IssueDate = "issue-date";
    public const string Opened = "opened";
    public const string Assigned = "assigned";
    public const string Closed = "closed";

    // ---- Fields ----
    public const string Status = "status";
    public const string ReviewStatus = "review-status";
    public const string AwaitingReview = "awaiting-review";
    public const string OwningUnit = "owning-unit";
    public const string Zip = "zip";
    public const string City = "city";
    public const string HundredBlock = "hundred-block";
    public const string Address = "address";
    public const string Hour = "hour";
    public const string DayOfWeek = "day-of-week";
    public const string FamilyViolence = "family-violence";
    public const string HasGroupA = "has-group-a";
    public const string Cleared = "cleared";
    public const string CaseStatus = "case-status";
    public const string CfsNumber = "cfs-number";
    public const string OffenseCode = "offense-code";
    public const string FbiCategory = "fbi-category";
    public const string CrimeAgainst = "crime-against";
    public const string Attempted = "attempted";
    public const string Unfounded = "unfounded";
    public const string CodeGroup = "code-group";
    public const string LocationType = "location-type";
    public const string Weapon = "weapon";
    public const string Firearm = "firearm";
    public const string Bias = "bias";
    public const string MethodOfEntry = "method-of-entry";
    public const string CriminalActivity = "criminal-activity";
    public const string VictimType = "victim-type";
    public const string AgeBand = "age-band";
    public const string Sex = "sex";
    public const string Race = "race";
    public const string Ethnicity = "ethnicity";
    public const string ResidentStatus = "resident-status";
    public const string Injury = "injury";
    public const string Relationship = "relationship";
    public const string ArrestType = "arrest-type";
    public const string MostSeriousCharge = "most-serious-charge";
    public const string MostSeriousLevel = "most-serious-level";
    public const string MostSeriousCategory = "most-serious-category";
    public const string MostSeriousNibrsCode = "most-serious-nibrs-code";
    public const string NibrsArrestOffense = "nibrs-arrest-offense";
    public const string Juvenile = "juvenile";
    public const string LinkedIncident = "linked-incident";
    public const string Charge = "charge";
    public const string Statute = "statute";
    public const string ChargeLevel = "charge-level";
    public const string NibrsCode = "nibrs-code";
    public const string ChargeCategory = "charge-category";
    public const string DpsCode = "dps-code";
    public const string Court = "court";
    public const string NeedsCorrection = "needs-correction";
    public const string Officer = "officer";
    public const string ViolationCount = "violation-count";
    public const string CaseState = "case-state";
    public const string Disposition = "disposition";
    public const string AssignedUnit = "assigned-unit";
    public const string Investigator = "investigator";
    public const string CaseAge = "case-age";
    public const string Stalled = "stalled";
    public const string Screening = "screening";
    public const string Solvability = "solvability";
    public const string TaskOverdue = "task-overdue";
    public const string FilingStatus = "filing-status";

    // ---- Value lists ----
    private static ReportFieldValue V(string key, string label) => new(key, label);
    private static readonly ReportFieldValue NoneValue = V(ReportFieldDefinition.None, "Not recorded");

    internal static readonly IReadOnlyList<ReportFieldValue> YesNo = [V("yes", "Yes"), V("no", "No")];

    private static IReadOnlyList<ReportFieldValue> Nibrs(NibrsCodeList list, bool withNone = true) =>
        [.. list.Codes.Select(c => V(c.Code, $"{c.Code} {c.Meaning}")), .. withNone ? new[] { NoneValue } : []];

    internal static readonly IReadOnlyList<ReportFieldValue> IncidentStatuses =
        [V("Open", "Open"), V("Closed", "Closed"), V("Archived", "Archived")];

    internal static readonly IReadOnlyList<ReportFieldValue> ReviewStatusValues =
    [
        V(ReviewStatuses.NotRequired, "Not required"), V(ReviewStatuses.NotSubmitted, "Not submitted"), V(ReviewStatuses.Pending, "Waiting for review"),
        V(ReviewStatuses.Returned, "Returned"), V(ReviewStatuses.Approved, "Approved"), V(ReviewStatuses.Reopened, "Reopened"),
        V(ReviewStatuses.Amended, "Amended"),
    ];

    internal static readonly IReadOnlyList<ReportFieldValue> Hours =
        [.. Enumerable.Range(0, 24).Select(h => V(h.ToString(CultureInfo.InvariantCulture), $"{h:00}:00 to {h:00}:59")), V(ReportFieldDefinition.None, "Time not recorded")];

    internal static readonly IReadOnlyList<ReportFieldValue> Days =
        Enum.GetValues<System.DayOfWeek>().Select(d => V(d.ToString(), d.ToString())).ToList();

    internal static readonly IReadOnlyList<ReportFieldValue> Categories =
    [
        V(NibrsOffenseGroups.Violent, "Violent crime"), V(NibrsOffenseGroups.Property, "Property crime (arson included)"),
        V(NibrsOffenseGroups.Other, "Other Group A offenses"),
    ];

    internal static readonly IReadOnlyList<ReportFieldValue> ChargeCategories =
        [.. Categories, V("group-b", "Group B offenses"), V(ReportFieldDefinition.None, "No NIBRS code")];

    internal static readonly IReadOnlyList<ReportFieldValue> CrimeAgainstValues =
        [V("Person", "Crimes against persons"), V("Property", "Crimes against property"), V("Society", "Crimes against society"), V("Not a Crime", "Not a crime (justifiable homicide)")];

    internal static readonly IReadOnlyList<ReportFieldValue> AttemptedValues = [V("completed", "Completed"), V("attempted", "Attempted")];

    internal static readonly IReadOnlyList<ReportFieldValue> ClearedValues =
        [V("arrest", "Cleared by arrest"), V("exceptional", "Cleared exceptionally"), V("not-cleared", "Not cleared")];

    internal static readonly IReadOnlyList<ReportFieldValue> CaseStatusValues =
        [.. Enum.GetValues<Domain.Common.CaseStatus>().Select(s => V(s.ToString(), CaseStatuses.Label(s)))];

    internal static readonly IReadOnlyList<ReportFieldValue> IncidentCaseValues = [V(ReportFieldDefinition.None, "No case"), .. CaseStatusValues];

    /// <summary>The weapon or force categories of NIBRS DE 13 (D23: public-safe).</summary>
    internal static readonly IReadOnlyList<ReportFieldValue> WeaponCategories =
    [
        V("firearm", "Firearm"), V("knife", "Knife or cutting instrument"), V("blunt", "Blunt object"), V("vehicle", "Motor vehicle or vessel"),
        V("personal", "Personal weapons (hands, fists, feet)"), V("poison", "Poison"), V("explosives", "Explosives"), V("fire", "Fire or incendiary device"),
        V("drugs", "Drugs, narcotics or sleeping pills"), V("asphyxiation", "Asphyxiation"), V("other", "Other weapon"), V("unknown", "Unknown"),
        V("none", "None"),
    ];

    /// <summary>The weapon or force category of a DE 13 code.</summary>
    internal static string WeaponCategoryOf(string code) => code switch
    {
        "11" or "12" or "13" or "14" or "15" => "firearm",
        "20" => "knife",
        "30" => "blunt",
        "35" => "vehicle",
        "40" => "personal",
        "50" => "poison",
        "60" => "explosives",
        "65" => "fire",
        "70" => "drugs",
        "85" => "asphyxiation",
        "90" => "other",
        "95" => "unknown",
        _ => "none",
    };

    internal static readonly IReadOnlyList<ReportFieldValue> AgeBands =
    [
        V(ReportAgeBands.Under10, "Under 10"), V(ReportAgeBands.From10To17, "10 to 17"), V(ReportAgeBands.From18To24, "18 to 24"),
        V(ReportAgeBands.From25To34, "25 to 34"), V(ReportAgeBands.From35To44, "35 to 44"), V(ReportAgeBands.From45To54, "45 to 54"),
        V(ReportAgeBands.From55To64, "55 to 64"), V(ReportAgeBands.From65, "65 and over"), V(ReportAgeBands.Unknown, "Age unknown"),
    ];

    internal static readonly IReadOnlyList<ReportFieldValue> Relationships =
    [
        V(ReportRelationshipCategories.Family, "Family"), V(ReportRelationshipCategories.IntimatePartner, "Intimate partner"),
        V(ReportRelationshipCategories.Acquaintance, "Acquaintance"), V(ReportRelationshipCategories.Stranger, "Stranger"),
        V(ReportRelationshipCategories.Unknown, "Relationship unknown"),
    ];

    internal static readonly IReadOnlyList<ReportFieldValue> CaseAgeBands =
    [
        V("0-30", "0 to 30 days"), V("31-60", "31 to 60 days"), V("61-90", "61 to 90 days"), V("91-180", "91 to 180 days"),
        V("181+", "Over 180 days"), V("suspended", "Suspended"), V("closed", "Closed"),
    ];

    internal static readonly IReadOnlyList<ReportFieldValue> Dispositions =
        [.. CaseDispositions.Suspension.Concat(CaseDispositions.Closing).Select(d => V(d.Code, d.Label)).DistinctBy(v => v.Key), NoneValue];

    internal static readonly IReadOnlyList<ReportFieldValue> ScreeningValues =
        [V(CaseScreening.Accepted, "Accepted for follow-up"), V(CaseScreening.Declined, "Declined at screening"), V(ReportFieldDefinition.None, "Not screened")];

    internal static readonly IReadOnlyList<ReportFieldValue> FilingStatuses =
        [.. CaseFilings.Statuses.Select(s => V(s.Code, s.Label)), V(ReportFieldDefinition.None, "No filing")];

    // ---- Field definitions shared by several sources ----

    private const ReportFieldUses DF = ReportFieldUses.Dimension | ReportFieldUses.Filter;
    private const ReportFieldUses DFR = DF | ReportFieldUses.Row;

    private static readonly string[] Location = [Permissions.LocationRead];

    private static ReportFieldDefinition Field(string key, string label, ReportFieldUses uses, IReadOnlyList<ReportFieldValue>? values = null,
        string[]? needs = null, bool isPublic = false, string? valuesAre = null) => new()
    {
        Key = key, Label = label, Uses = uses, Values = values, Needs = needs ?? [], PublicSafe = isPublic, ValuesAre = valuesAre,
    };

    /// <param name="address">
    /// Whether a list of records may show the exact address. A victim's row never does (D12: only the area and the hundred
    /// block), so a victim's list on screen and its file later hold the same columns.
    /// </param>
    private static IEnumerable<ReportFieldDefinition> Place(bool cityAndZip = true, bool address = true) =>
    [
        Field(OwningUnit, "Owning unit", DFR, valuesAre: "Unit ids of the agency; each takes the units beneath it in a filter"),
        Field(Zip, "ZIP code", DFR, needs: Location, valuesAre: "ZIP codes of five digits, or ZIP+4 (D6)"),
        Field(City, "City", DFR, needs: Location, valuesAre: "City names: letters, spaces and the marks . - ' (D6)"),
        Field(HundredBlock, "Hundred block", ReportFieldUses.Dimension | ReportFieldUses.Row, needs: Location, isPublic: true),
        .. address ? [Field(Address, "Address (internal only)", ReportFieldUses.Row, needs: Location)] : Array.Empty<ReportFieldDefinition>(),
    ];

    private static IEnumerable<ReportFieldDefinition> IncidentColumns(bool address = true) =>
    [
        Field(Status, "Status", DFR, IncidentStatuses, isPublic: true),
        Field(AwaitingReview, "Waiting for review again", DF, YesNo),
        .. Place(address: address),
        Field(Hour, "Hour of day", DF, Hours, isPublic: true),
        Field(DayOfWeek, "Day of week", DF, Days, isPublic: true),
        Field(FamilyViolence, "Family violence (the state's rule)", DF, YesNo),
        Field(Cleared, "Cleared, and how", DFR, ClearedValues, needs: [Permissions.ArrestRead, Permissions.CitationRead], isPublic: true),
        Field(CaseStatus, "Case and its status", DFR, IncidentCaseValues, needs: [Permissions.CaseRead]),
    ];

    private static IEnumerable<ReportFieldDefinition> OffenseColumns() =>
    [
        Field(OffenseCode, "Offense", DFR, valuesAre: "NIBRS Group A offense codes", isPublic: true),
        Field(FbiCategory, "FBI category", DFR, Categories, isPublic: true),
        Field(CrimeAgainst, "Crime against", DFR, CrimeAgainstValues, isPublic: true),
        Field(Attempted, "Attempted or completed", DFR, AttemptedValues, isPublic: true),
        Field(Unfounded, "Unfounded (left out unless a filter includes them)", DFR, YesNo),
        new ReportFieldDefinition
        {
            Key = CodeGroup, Label = "Agency code group (NIBRS)", Uses = DF, MultiValued = true,
            ValuesAre = "Ids of NIBRS code groups you may use (D26)",
        },
    ];

    private static IEnumerable<ReportFieldDefinition> PersonColumns(bool ageNeedsJuvenile) =>
    [
        // D11 withholds the bands under the adult age without restricted.juvenile. The field needs it whole: adult bands
        // shown beside withheld ones would let the rest read as none.
        Field(AgeBand, ageNeedsJuvenile ? "Age band (needs restricted.juvenile, as its bands under the adult age do)" : "Age band", DFR, AgeBands,
            needs: ageNeedsJuvenile ? [Permissions.RestrictedJuvenile] : null, isPublic: true),
        Field(Sex, "Sex", DFR, Nibrs(NibrsCodes.Sex), isPublic: true),
        Field(Race, "Race", DFR, Nibrs(NibrsCodes.Race), isPublic: true),
        Field(Ethnicity, "Ethnicity", DFR, Nibrs(NibrsCodes.Ethnicity), isPublic: true),
    ];

    private static IEnumerable<ReportFieldDefinition> ArrestColumns() =>
    [
        Field(ArrestType, "Type of arrest", DFR, Nibrs(NibrsCodes.TypeOfArrest)),
        Field(Hour, "Hour of the arrest", DF, Hours, isPublic: true),
        Field(DayOfWeek, "Day of week", DF, Days, isPublic: true),
        Field(MostSeriousCharge, "Most serious charge (D8)", DFR, valuesAre: "Charge ids of the catalog"),
        Field(MostSeriousLevel, "Level of the most serious charge", DFR, valuesAre: "Charge levels: a DPS level code (F1, MA) in Texas, Felony or Misdemeanor elsewhere", isPublic: true),
        Field(MostSeriousCategory, "FBI category of the most serious charge", DFR, ChargeCategories, isPublic: true),
        Field(MostSeriousNibrsCode, "NIBRS code of the most serious charge", DF, valuesAre: "NIBRS offense codes"),
        Field(NibrsArrestOffense, "NIBRS arrest offense (DE 45)", DFR, valuesAre: "NIBRS offense codes"),
        .. PersonColumns(ageNeedsJuvenile: true),
        Field(Juvenile, "Juvenile (under the agency's adult age)", DFR, YesNo, needs: [Permissions.RestrictedJuvenile]),
        .. Place(),
        Field(LinkedIncident, "Linked to an incident you may open", DFR, YesNo, needs: [Permissions.IncidentRead]),
    ];

    private static IEnumerable<ReportFieldDefinition> ChargeColumns(bool withNibrs) =>
    [
        Field(Charge, "Charge", DFR, valuesAre: "Charge ids of the catalog"),
        Field(Statute, "Statute", ReportFieldUses.Dimension | ReportFieldUses.Row),
        Field(ChargeLevel, "Level", DFR, valuesAre: "Charge levels: a DPS level code (F1, MA) in Texas, Felony or Misdemeanor elsewhere", isPublic: true),
        .. withNibrs
            ? new[]
            {
                Field(NibrsCode, "NIBRS code", DFR, valuesAre: "NIBRS offense codes"),
                Field(ChargeCategory, "FBI category", DFR, ChargeCategories, isPublic: true),
            }
            : [],
        new ReportFieldDefinition { Key = DpsCode, Label = "DPS offense code (Texas)", Uses = DFR, TexasOnly = true, ValuesAre = "Texas DPS offense codes of eight digits" },
        new ReportFieldDefinition
        {
            Key = CodeGroup, Label = "Agency code group", Uses = DF, MultiValued = true,
            ValuesAre = "Ids of code groups you may use (D26): NIBRS groups match the charge's NIBRS code, DPS groups its DPS offense code",
        },
    ];

    private static IEnumerable<ReportFieldDefinition> CitationColumns() =>
    [
        Field(Hour, "Hour of issue", DF, Hours, isPublic: true),
        Field(DayOfWeek, "Day of week", DF, Days, isPublic: true),
        Field(Court, "Court", DFR, valuesAre: "Court picklist item ids"),
        Field(NeedsCorrection, "Needs correction (now)", DF, YesNo),
        new ReportFieldDefinition
        {
            Key = Officer, Label = "Officer on the citation (D16)", Uses = DFR, Needs = [Permissions.ReportsOfficer], ByNameOnly = true,
            ValuesAre = "Officer keys: name: and a name record id, or badge: and the badge",
        },
        .. Place(),
        Field(ViolationCount, "Number of violations", DF, valuesAre: "Whole numbers"),
    ];

    private static readonly ReportDateField[] IncidentDates =
    [
        new(Occurred, "Occurred", ReportMeasures.DatedBy(ReportDateBasis.Occurred)),
        new(Entered, "Entered", ReportMeasures.DatedBy(ReportDateBasis.Entered)),
        new(Approved, "First left Draft", ReportMeasures.DatedBy(ReportDateBasis.Approved)),
    ];

    /// <summary>Every source and its fields.</summary>
    public static readonly IReadOnlyList<ReportSourceDefinition> Sources =
    [
        new()
        {
            Key = Incidents, Label = "Incidents", Grain = "One row per incident", Needs = [Permissions.IncidentRead],
            DateFields = IncidentDates, Measures = [M.IncidentsCounted],
            Fields =
            [
                .. IncidentColumns(),
                Field(ReviewStatus, "Review status", DFR, ReviewStatusValues),
                Field(HasGroupA, "Has a Group A offense", DF, YesNo, isPublic: true),
                Field(CfsNumber, "Call for service number recorded", DF, YesNo),
            ],
        },
        new()
        {
            Key = Offenses, Label = "Offenses", Grain = "One row per incident and NIBRS offense code", Needs = [Permissions.IncidentRead],
            DateFields = IncidentDates, Measures = [M.Offenses, M.IncidentsDistinct],
            Fields =
            [
                .. IncidentColumns(),
                .. OffenseColumns(),
                Field(LocationType, "Location type", DFR, Nibrs(NibrsCodes.LocationType), isPublic: true),
                new ReportFieldDefinition { Key = Weapon, Label = "Weapon or force", Uses = DFR, Values = WeaponCategories, MultiValued = true, PublicSafe = true },
                Field(Firearm, "Firearm used", DF, YesNo, isPublic: true),
                Field(Bias, "Bias motivation present", DF, YesNo),
                Field(MethodOfEntry, "Method of entry", DFR, Nibrs(NibrsCodes.MethodOfEntry)),
                new ReportFieldDefinition { Key = CriminalActivity, Label = "Criminal activity or gang information", Uses = DFR, Values = Nibrs(NibrsCodes.CriminalActivity), MultiValued = true },
            ],
        },
        new()
        {
            Key = Victims, Label = "Victims", Grain = "One row per victim and each offense against them", Needs = [Permissions.IncidentRead],
            DateFields = IncidentDates, Measures = [M.Victims, M.VictimIncidents],
            Fields =
            [
                .. IncidentColumns(address: false),
                .. OffenseColumns(),
                Field(VictimType, "Type of victim", DFR, Nibrs(NibrsCodes.VictimType, withNone: false)),
                .. PersonColumns(ageNeedsJuvenile: false),
                Field(ResidentStatus, "Resident status", DFR, Nibrs(NibrsCodes.ResidentStatus), isPublic: true),
                Field(Injury, "Injury", DF, YesNo),
                Field(Relationship, "Relationship to the offender", DFR, Relationships),
            ],
        },
        new()
        {
            Key = Arrests, Label = "Arrests", Grain = "One row per arrest", Needs = [Permissions.ArrestRead],
            DateFields = [new(ArrestDate, "Arrest date", "the arrest date in the arrest's own time zone (NIBRS data element 42)")],
            Measures = [M.Arrests, M.Arrestees],
            Fields = [.. ArrestColumns()],
        },
        new()
        {
            Key = ArrestCharges, Label = "Arrest charges", Grain = "One row per arrest and charge", Needs = [Permissions.ArrestRead],
            DateFields = [new(ArrestDate, "Arrest date", "the arrest date in the arrest's own time zone (NIBRS data element 42)")],
            Measures = [M.ArrestCharges],
            Fields = [.. ArrestColumns(), .. ChargeColumns(withNibrs: true)],
        },
        new()
        {
            Key = Citations, Label = "Citations", Grain = "One row per issued citation", Needs = [Permissions.CitationRead],
            DateFields = [new(IssueDate, "Issue date", "the issue date in the citation's own time zone")],
            Measures = [M.Citations],
            Fields = [.. CitationColumns()],
        },
        new()
        {
            Key = Violations, Label = "Violations", Grain = "One row per issued citation and charge", Needs = [Permissions.CitationRead],
            DateFields = [new(IssueDate, "Issue date", "the issue date in the citation's own time zone")],
            Measures = [M.Violations],
            Fields = [.. CitationColumns(), .. ChargeColumns(withNibrs: true)],
        },
        new()
        {
            Key = Cases, Label = "Cases", Grain = "One row per case", Needs = [Permissions.IncidentRead, Permissions.CaseRead],
            DateFields =
            [
                new(Opened, "Opened", "the date the case was opened, in the agency's time zone"),
                new(Assigned, "Assigned", "the date of the current assignment, in the agency's time zone"),
                new(Closed, "Closed", "the date the case was closed, in the agency's time zone"),
            ],
            Measures = [M.CasesCounted, M.CasesMedianAge, M.CasesMedianFirstActivity],
            Fields =
            [
                Field(CaseState, "Status", DFR, CaseStatusValues),
                Field(Disposition, "Disposition", DFR, Dispositions),
                Field(AssignedUnit, "Assigned unit", DFR, valuesAre: "Unit ids of the agency; each takes the units beneath it in a filter"),
                new ReportFieldDefinition
                {
                    Key = Investigator, Label = "Investigator", Uses = DFR, Needs = [Permissions.ReportsOfficer], ByNameOnly = true,
                    ValuesAre = "User ids",
                },
                Field(CaseAge, "Age (open cases, from assignment or opening; suspended and closed cases on rows of their own; now)", DF, CaseAgeBands),
                Field(Stalled, "No recent activity (now)", DF, YesNo),
                Field(Screening, "Screening decision", DFR, ScreeningValues),
                Field(Solvability, "Solvability factors present", DF, valuesAre: "Whole numbers"),
                Field(TaskOverdue, "A task overdue (now)", DF, YesNo),
                Field(FilingStatus, "Latest filing", DFR, FilingStatuses),
                Field(OwningUnit, "Incident's owning unit", DFR, valuesAre: "Unit ids of the agency; each takes the units beneath it in a filter"),
            ],
        },
    ];

    private static readonly IReadOnlyDictionary<string, ReportSourceDefinition> ByKey = Sources.ToDictionary(s => s.Key, StringComparer.Ordinal);

    public static ReportSourceDefinition? Find(string? key) => key is not null && ByKey.TryGetValue(key, out var source) ? source : null;
}

/// <summary>The NIBRS code checks the catalog's open values use.</summary>
internal static class ReportLabelsOf
{
    public static bool IsGroupA(string code) => NibrsOffenses.Find(code)?.Group == NibrsOffenseGroup.GroupA;
}
