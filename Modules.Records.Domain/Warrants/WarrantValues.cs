namespace Modules.Records.Domain.Warrants;

// The fixed lists of roadmap 1.16 (Documents/specs/1.16-warrants.md). They are facts the court, NCIC or the agency
// records, not agency policy, so they are not picklists.

/// <summary>Where a warrant stands in this agency's file (D5). Changed only by a recorded entry.</summary>
public enum WarrantStatus
{
    Active,
    Served,
    Recalled,
    Quashed,
    Expired,
    ReturnedUnserved,
    Superseded,
    Cancelled,
}

/// <summary>Whether the warrant is for a felony or a misdemeanor (D10): NCIC picks the EXL code by it.</summary>
public enum WarrantLevel
{
    Felony,
    Misdemeanor,
}

/// <summary>What the warrant says about bond (D11).</summary>
public enum WarrantBondKind
{
    NotStated,
    NoBond,
    Amount,
}

/// <summary>
/// The six NCIC extradition limitation meanings (D13; NIEM 6.0 <c>EXLCodeSimpleType</c>, verified 2026-11-27). The
/// code sent is derived from the meaning and the warrant's level (<see cref="ExtraditionCodes"/>).
/// </summary>
public enum ExtraditionLimit
{
    /// <summary>Full extradition (01 felony, A misdemeanor).</summary>
    Full,

    /// <summary>Limited extradition, see MIS (02, B).</summary>
    Limited,

    /// <summary>Extradition surrounding states only (03, C).</summary>
    SurroundingStatesOnly,

    /// <summary>No extradition, in-state pick-up only (04, D).</summary>
    InStatePickupOnly,

    /// <summary>Extradition arrangements pending, see MIS (05, E).</summary>
    ArrangementsPending,

    /// <summary>Pending extradition determination (06, F).</summary>
    PendingDetermination,
}

/// <summary>Who enters the warrant in the state file and keeps it there (D32).</summary>
public enum WarrantStateFileOwner
{
    ThisAgency,
    OtherAgency,
    NotEntered,
}

/// <summary>The NCIC EXL code for an extradition meaning at a level (NIEM 6.0, "Warrants Extradition Limitation (EXL) Field Codes").</summary>
public static class ExtraditionCodes
{
    public static string For(ExtraditionLimit limit, WarrantLevel level) => (limit, level) switch
    {
        (ExtraditionLimit.Full, WarrantLevel.Felony) => "01",
        (ExtraditionLimit.Limited, WarrantLevel.Felony) => "02",
        (ExtraditionLimit.SurroundingStatesOnly, WarrantLevel.Felony) => "03",
        (ExtraditionLimit.InStatePickupOnly, WarrantLevel.Felony) => "04",
        (ExtraditionLimit.ArrangementsPending, WarrantLevel.Felony) => "05",
        (ExtraditionLimit.PendingDetermination, WarrantLevel.Felony) => "06",
        (ExtraditionLimit.Full, _) => "A",
        (ExtraditionLimit.Limited, _) => "B",
        (ExtraditionLimit.SurroundingStatesOnly, _) => "C",
        (ExtraditionLimit.InStatePickupOnly, _) => "D",
        (ExtraditionLimit.ArrangementsPending, _) => "E",
        _ => "F",
    };

    /// <summary>The meanings whose limits NCIC carries in MIS, so the warrant must state them (D13).</summary>
    public static bool NeedsLimitsText(ExtraditionLimit limit) =>
        limit is ExtraditionLimit.Limited or ExtraditionLimit.InStatePickupOnly or ExtraditionLimit.ArrangementsPending;

    public static string Describe(ExtraditionLimit limit) => limit switch
    {
        ExtraditionLimit.Full => "Full extradition",
        ExtraditionLimit.Limited => "Limited extradition",
        ExtraditionLimit.SurroundingStatesOnly => "Extradition from surrounding states only",
        ExtraditionLimit.InStatePickupOnly => "No extradition: in-state pick-up only",
        ExtraditionLimit.ArrangementsPending => "Extradition arrangements pending",
        _ => "Extradition not yet determined",
    };
}

/// <summary>
/// The eighteen NCIC caution and medical condition codes (D12; NIEM 6.0 <c>CMCCodeSimpleType</c>, verified 2026-11-27).
/// Seeded on every agency's <c>WarrantCaution</c> list and locked: an agency may relabel them, never switch them off.
/// </summary>
public static class NcicCautionCodes
{
    public const string ArmedAndDangerous = "00";
    public const string Other = "01";

    public static readonly IReadOnlyList<(string Value, string Label)> All =
    [
        (ArmedAndDangerous, "Armed and dangerous"),
        (Other,            "Other caution (see the caution note)"),
        ("05",             "Violent tendencies"),
        ("10",             "Martial arts expert"),
        ("15",             "Explosive expertise"),
        ("20",             "Known to abuse drugs"),
        ("25",             "Escape risk"),
        ("30",             "Sexually violent predator: contact the entering agency for details"),
        ("35",             "Sex offender"),
        ("40",             "International flight risk"),
        ("50",             "Heart condition"),
        ("55",             "Alcoholic"),
        ("60",             "Allergies"),
        ("65",             "Epilepsy"),
        ("70",             "Suicidal"),
        ("80",             "Medication required"),
        ("85",             "Hemophiliac"),
        ("90",             "Diabetic"),
    ];

    public static readonly IReadOnlySet<string> Values = All.Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
}

/// <summary>The Texas warrant type values (D4, L1 to L9), marked for Texas with <c>TX:</c>.</summary>
public static class TexasWarrantTypes
{
    public const string ArrestWarrant = "TX:ARREST";
    public const string Capias = "TX:CAPIAS";
    public const string CapiasProFine = "TX:CAPIAS-PRO-FINE";
    public const string AliasCapias = "TX:ALIAS-CAPIAS";
    public const string JusticeOrMunicipalWarrant = "TX:JP-MUNI";
    public const string DirectiveToApprehend = "TX:DIRECTIVE";
    public const string ParoleDivisionWarrant = "TX:BLUE";
    public const string CommunitySupervisionViolation = "TX:CSV";
}

/// <summary>The values of the <c>SealedWarrantNotice</c> setting (D21).</summary>
public static class SealedWarrantNoticeModes
{
    public const string Hidden = "Hidden";
    public const string RestrictedNotice = "RestrictedNotice";
    /// <summary>The conductor's ruling of 2026-11-27 (spec D21): an officer must never release a wanted person because the file showed nothing.</summary>
    public const string Default = RestrictedNotice;
    public static readonly IReadOnlyList<string> All = [Hidden, RestrictedNotice];
}

/// <summary>The validation cycle's limits (D22).</summary>
public static class WarrantValidationLimits
{
    public const int MinFirstDays = 30;
    public const int MaxFirstDays = 90;
    public const int MinMonths = 1;
    public const int MaxMonths = 12;
}
