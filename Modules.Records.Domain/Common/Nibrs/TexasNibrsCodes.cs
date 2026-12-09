namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The code lists of the Texas DPS NIBRS addendum (roadmap 1.2, specification section 3): the
/// family violence indicator's relationships and offenses (Segment 8) and the Texas sex offense codes
/// (Segment 9). Used only when the agency's state profile has the addendum
/// (<see cref="StateProfile.HasTexasNibrsAddendum"/>).
/// </summary>
public static class TexasNibrsCodes
{
    /// <summary>
    /// DE 35 relationships that are family under Texas Family Code secs. 71.003 and 71.0021: the
    /// relationships T-845 lists, and FP and FC (a foster parent and foster child), which DPS's
    /// lists predate.
    /// </summary>
    public static readonly IReadOnlySet<string> FamilyRelationships = new HashSet<string>
    {
        "SE", "CS", "PA", "SB", "CH", "OF", "GP", "GC", "IL", "SP", "SC", "SS", "BG", "XS", "XR", "FP", "FC",
    };

    /// <summary>
    /// Relationships that can be family violence or not, so the officer says which (T-850): OK =
    /// Otherwise Known (DPS uses it for roommates) and CO = Cohabitant, a household member under sec.
    /// 71.005.
    /// </summary>
    public static readonly IReadOnlySet<string> ChoiceRelationships = new HashSet<string> { "OK", "CO" };

    /// <summary>The offenses DPS collects family violence for (T-846).</summary>
    public static readonly IReadOnlySet<string> FamilyViolenceOffenses = new HashSet<string>
    {
        "13A", "13B", "13C", "09A", "09B", "09C", "100", "120", "11A", "11B", "11C", "11D", "36A", "36B", "64A", "64B",
    };

    /// <summary>Offenses whose weapon cannot be 99 = None in Texas (T-221).</summary>
    public static readonly IReadOnlySet<string> WeaponRequiredOffenses = new HashSet<string>
    {
        "09A", "09B", "09C", "100", "11A", "11B", "11C", "11D", "120", "13A", "13B", "520",
    };

    /// <summary>The relationships an incest (36A) victim can have to the offender (T-486).</summary>
    public static readonly IReadOnlySet<string> IncestRelationships = new HashSet<string> { "PA", "SP", "SB", "CH", "SC", "GP", "GC", "OF" };

    /// <summary>The forcible sex offenses, for T-473 and T-980.</summary>
    public static readonly IReadOnlySet<string> ForcibleSexOffenses = new HashSet<string> { "11A", "11B", "11C", "11D" };

    /// <summary>The age under which incest victims and offenders are refused (T-451, T-551) and a child is one for indecency (T-915).</summary>
    public const int ChildAge = 17;

    /// <summary>The Texas sex offense codes (Segment 9), with the Penal Code section DPS gives for each.</summary>
    public static readonly NibrsCodeList SexOffense = new("Seg 9", "Texas Sex Offense",
    [
        new("01", "Continuous Sexual Abuse of Young Child (under 14 years old) or Disabled Individual (Penal Code 21.02)"),
        new("02", "Indecency with a Child by Contact (21.11(a)(1))"),
        new("03", "Indecency with a Child by Exposure (21.11(a)(2))"),
        new("04", "Sexual Assault (22.011)"),
        new("05", "Aggravated Sexual Assault (22.021)"),
        new("06", "Sexual Performance by a Child (43.25)"),
        new("07", "Indecent Assault – Group A (11D) (22.012(a)(1))"),
        new("08", "Indecent Assault – Group B (90C) (22.012(a)(2) to (4))"),
        new("09", "Sexual Assault Donor without Consent (22.011(b)(12))"),
    ]);

    /// <summary>Codes whose line carries its own victim and offender data, the extended block (T-935).</summary>
    public static readonly IReadOnlySet<string> ExtendedCodes = new HashSet<string> { "03", "06", "08" };

    public const int MaxSexOffenseCodes = 10;
    public const int MaxExtendedWeapons = 3;
    public const int MaxExtendedInjuries = 5;
    public const int MaxExtendedSuspectedOfUsing = 3;
    public const int MaxExtendedBias = 5;

    /// <summary>Victim and offender sequence numbers a Segment 9 line can use (T-904, T-905).</summary>
    public const int MaxVictimSequence = 999;
    public const int MaxOffenderSequence = 99;

    /// <summary>
    /// Segment 8's Type Marijuana Fields and Gardens (data element T4, T-830; roadmap 1.10N, D17). Where several types were
    /// seized, DPS asks for the one the largest amount came from.
    /// </summary>
    public static readonly NibrsCodeList MarijuanaFieldType = new("T4", "Type Marijuana Fields and Gardens",
    [
        new("1", "Gardens"),
        new("2", "Wild Fields"),
        new("3", "Cultivated Fields"),
        new("4", "Greenhouses"),
    ]);

    /// <summary>
    /// Segment 8's Type of Drug Manufactured in the clandestine labs seized (data element T7, "a code of 1-6"), in the order
    /// of the six character spaces, 259 to 264, that hold each type's number of labs (T6).
    /// </summary>
    public static readonly NibrsCodeList LabDrugType = new("T7", "Type of Drug Manufactured",
    [
        new("1", "Methamphetamine"),
        new("2", "Amphetamines"),
        new("3", "P2P – Phenylacetone"),
        new("4", "PCP – Phencyclidine"),
        new("5", "“Crack” cocaine"),
        new("6", "Other (Controlled Substances)"),
    ]);

    /// <summary>
    /// Segment 8's Type Measurement for Precursor Chemical Seized (data element T9, T-833): weight and capacity only, in the
    /// order DPS lists them, which is the order the precursors are stored and reported in.
    /// </summary>
    public static readonly NibrsCodeList PrecursorMeasurement = new("T9", "Type Measurement for Precursor Chemical",
    [
        new("GM", "Gram"),
        new("KG", "Kilogram"),
        new("OZ", "Ounce"),
        new("LB", "Pound"),
        new("ML", "Milliliter"),
        new("LT", "Liter"),
        new("FO", "Fluid Ounce"),
        new("GL", "Gallon"),
    ]);

    /// <summary>The number of marijuana fields and gardens (T5, T-831) and of labs of one drug type (T6, T-838): one digit, 1 to 9.</summary>
    public const int MaxSeizureCount = 9;

    /// <summary>Precursor chemicals per incident: DPS's six occurrences of T8 and T9, one per measurement (T-883).</summary>
    public const int MaxPrecursors = 6;

    /// <summary>The largest precursor quantity (T8): a whole number in seven characters (T-832).</summary>
    public const int MaxPrecursorQuantity = 9_999_999;
}
