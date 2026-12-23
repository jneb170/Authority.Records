using Modules.Records.Domain.ProtectionOrders;

namespace Modules.Records.Domain.Common;

/// <summary>
/// Defaults for the protection order picklists (roadmap 1.18, D8 to D10, D16). Types and conditions depend on the
/// agency's state: a Texas agency gets the Texas order types and conditions, each citing the statute it comes from
/// (every citation verified in <c>.claude/skills/texas-arrest-to-court/references/statutes-and-deadlines.md</c>,
/// "Protective orders"); every other state gets the generic list with no statute. The nine NCIC PCO conditions are
/// seeded everywhere, worded from NIEM 6.0's code list in plain language.
/// </summary>
public static partial class PicklistDefaults
{
    /// <summary>The picklist types whose defaults depend on the agency's state.</summary>
    public static readonly IReadOnlySet<string> StateDependent = new HashSet<string>(StringComparer.Ordinal)
    {
        PicklistTypes.ProtectionOrderType,
        PicklistTypes.ProtectionOrderCondition,
        PicklistTypes.WarrantType,
    };

    /// <summary>
    /// Defaults for <paramref name="picklistType"/> under the law of <paramref name="state"/>. For a type whose defaults
    /// do not depend on the state, the same as <see cref="For(string)"/>.
    /// </summary>
    public static IReadOnlyList<(string Value, string Label)> For(string picklistType, StateProfile state) =>
        StateDependent.Contains(picklistType) ? ProtectionOrderDefaults(picklistType, state) : For(picklistType);

    /// <summary>
    /// Whether <paramref name="value"/> may be in the list of an agency of <paramref name="state"/> that did not write it
    /// itself. Another state's is not: one marked for it (<see cref="StateMarkedValues"/>), or, in a list that follows the
    /// state, a default that only other states start with, as the generic warrant types are beside Texas's own.
    /// </summary>
    public static bool IsForState(string picklistType, string value, StateProfile state) =>
        StateMarkedValues.IsAvailableFor(value, state.Code)
        && (!StateDependent.Contains(picklistType)
            || !DefaultsOfAnyState.Value[picklistType].Contains(value)
            || For(picklistType, state).Any(d => string.Equals(d.Value, value, StringComparison.OrdinalIgnoreCase)));

    private static readonly Lazy<IReadOnlyDictionary<string, HashSet<string>>> DefaultsOfAnyState = new(() =>
        StateDependent.ToDictionary(
            type => type,
            type => UsStates.All.SelectMany(s => For(type, StateProfile.FromConfigValue(s.Code))).Select(d => d.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            StringComparer.Ordinal));

    private static IReadOnlyList<(string Value, string Label)> ProtectionOrderDefaults(string picklistType, StateProfile? state) =>
        picklistType switch
        {
            PicklistTypes.ProtectionOrderType => state?.IsTexas == true ? TexasOrderTypes : GenericOrderTypes,
            PicklistTypes.ProtectionOrderCondition => state?.IsTexas == true ? [.. NcicConditions, .. TexasConditions] : NcicConditions,
            PicklistTypes.ProtectionOrderRelationship =>
            [
                ("Spouse",                 "Spouse"),
                ("FormerSpouse",           "Former spouse"),
                ("DatingPartner",          "Dating partner"),
                ("FormerDatingPartner",    "Former dating partner"),
                ("ParentOfChild",          "Parent of their child"),
                ("Parent",                 "Parent"),
                ("Child",                  "Child"),
                ("Sibling",                "Sibling"),
                ("OtherRelative",          "Other relative"),
                ("HouseholdMember",        "Member of their household"),
                ("FormerHouseholdMember",  "Former member of their household"),
                ("Other",                  "Other"),
                ("Unknown",                "Unknown"),
            ],
            PicklistTypes.ProtectionOrderServiceMethod =>
            [
                ("InPerson",       "In person"),
                ("Electronic",     "Electronically"),
                ("AtMagistration", "By the magistrate or designee at magistration"),
                ("Substituted",    "Substituted service as the court ordered"),
                ("Other",          "Other"),
            ],
            _ => WarrantDefaults(picklistType, state)
        };

    private static readonly IReadOnlyList<(string Value, string Label)> GenericOrderTypes =
    [
        ("EMERGENCY", "Emergency protective order"),
        ("TEMPORARY", "Temporary (ex parte) protective order"),
        ("FINAL",     "Protective order after a hearing"),
        ("BOND",      "Bond conditions protecting a victim"),
        ("FOREIGN",   "Order of another state, tribe or territory"),
        ("OTHER",     "Other order"),
    ];

    private static readonly IReadOnlyList<(string Value, string Label)> TexasOrderTypes =
    [
        (TexasProtectionOrderTypes.EmergencyProtection,             "Magistrate's order for emergency protection (CCP art. 17.292(a) or (b)(1))"),
        (TexasProtectionOrderTypes.EmergencyProtectionDeadlyWeapon, "Magistrate's order for emergency protection, deadly weapon (CCP art. 17.292(b)(2))"),
        (TexasProtectionOrderTypes.TemporaryExParte,                "Temporary ex parte order (Family Code ch. 83)"),
        (TexasProtectionOrderTypes.ProtectiveOrder,                 "Protective order (Family Code ch. 85)"),
        (TexasProtectionOrderTypes.DivorceSuit,                     "Protective order in a divorce suit (Family Code 6.504)"),
        (TexasProtectionOrderTypes.AbuseOrNeglect,                  "Protective order in a case of abuse or neglect (Family Code ch. 261, subch. F)"),
        (TexasProtectionOrderTypes.VictimTemporaryExParte,          "Temporary ex parte order for a victim of sexual assault, stalking or trafficking (CCP art. 7B.002)"),
        (TexasProtectionOrderTypes.VictimProtectiveOrder,           "Protective order for a victim of sexual assault, stalking or trafficking (CCP art. 7B.003)"),
        (TexasProtectionOrderTypes.BondConditions,                  "Bond conditions protecting a victim (CCP art. 17.40, 17.49)"),
        (TexasProtectionOrderTypes.OtherJurisdiction,               "Order of another state, tribe or territory (Family Code ch. 88)"),
        ("OTHER",                                                   "Other order"),
    ];

    // NCIC PCO 01 to 09 (NIEM 6.0 PCOCodeSimpleType), in plain language. Locked: an agency may relabel, never switch off.
    private static readonly IReadOnlyList<(string Value, string Label)> NcicConditions =
    [
        (NcicProtectionOrderConditions.NoAbuseOrStalking,              "No assaulting, threatening, abusing, harassing, following, interfering with or stalking the protected person or their child"),
        (NcicProtectionOrderConditions.NoThreatsToFamily,              "No threatening a member of the protected person's family or household"),
        (NcicProtectionOrderConditions.ExclusivePossessionOfResidence, "The protected person has exclusive possession of the residence"),
        (NcicProtectionOrderConditions.StayAway,                       "Stay away from the residence, property, school or workplace of the protected person or a family or household member"),
        (NcicProtectionOrderConditions.NoCommunication,                "No communication with the protected person (in person, in writing or by phone), their employer or co-workers, or others where it would cause alarm"),
        (NcicProtectionOrderConditions.SubjectHasVisitationOrCustody,  "The restrained person has visitation or custody rights to the named children"),
        (NcicProtectionOrderConditions.NoFirearms,                     "No possessing or buying a firearm or other weapon (see the details)"),
        (NcicProtectionOrderConditions.Other,                          "Other terms (see the details)"),
        (NcicProtectionOrderConditions.ProtectedPersonHasCustody,      "The protected person has temporary exclusive custody of the named children"),
    ];

    // Texas conditions no PCO code covers (they go to NCIC as 08 with their text).
    private static readonly IReadOnlyList<(string Value, string Label)> TexasConditions =
    [
        ("TX:TRACKING",          "No tracking or monitoring the protected person's property or vehicle (CCP art. 17.292(c)(5); Family Code 85.022(b)(8))"),
        ("TX:PETS",              "No harming, threatening or interfering with a pet or assistance animal (Family Code 85.022(b)(7))"),
        ("TX:GPS",               "Global positioning monitoring (CCP art. 17.292(c-1), 17.49(b))"),
        ("TX:HANDGUN-LICENSE",   "Licence to carry a handgun suspended (CCP art. 17.292(l); Family Code 85.022(d))"),
        ("TX:BIPP",              "Battering intervention and prevention program (Family Code 85.022(a))"),
        ("TX:CHILD-REMOVAL",     "No removing a child from a named person's possession or the court's jurisdiction (Family Code 85.021(1)(A))"),
        ("TX:PROPERTY-DISPOSAL", "No transferring or disposing of jointly owned or leased property (Family Code 85.021(1)(B))"),
    ];
}
