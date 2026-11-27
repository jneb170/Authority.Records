namespace Modules.Records.Domain.Common.Nibrs;

public enum NibrsFindingSeverity
{
    /// <summary>The FBI or the state program would reject the incident.</summary>
    Error,

    /// <summary>The report would be accepted, but the data is flagged as doubtful.</summary>
    Warning,
}

/// <summary>Who defines a rule, which decides how its number is written and shown.</summary>
public enum NibrsRuleSource
{
    /// <summary>An FBI edit or warning, numbered as in the NIBRS Technical Specification ("557", "1101").</summary>
    Fbi,

    /// <summary>A Texas DPS edit or warning, numbered as DPS prints it ("T-845").</summary>
    TexasDps,

    /// <summary>
    /// A check the RMS makes because the sources leave something unnumbered, such as a value too
    /// long for its field ("RMS-001"). It names the data element it protects in
    /// <see cref="NibrsRule.Elements"/> and is never shown as an FBI or DPS error.
    /// </summary>
    Rms,
}

/// <summary>One rule of the NIBRS check: its number, the segment and data elements it reads, what it says, and who defines it.</summary>
public sealed record NibrsRule(
    string Number,
    NibrsFindingSeverity Severity,
    string Segment,
    string Elements,
    string Summary,
    NibrsRuleSource Source = NibrsRuleSource.Fbi);

/// <summary>
/// The rules <see cref="NibrsIncidentCheck"/> applies, keyed by number: FBI error and warning
/// numbers (NIBRS Technical Specification 2025.0, sections 3.3 and 5), and RMS checks for what the
/// sources leave unnumbered. Several FBI numbers are generic ("must contain data", 101, 201 and
/// 401); the finding's message names the element. Rules that need structures not built yet, such
/// as the Property Segment (074 to 084), are not listed. Source: the nibrs-ucr-reporting skill,
/// <c>references/data-elements-*.md</c>, <c>references/error-codes-*.md</c> and
/// <c>references/data-quality-warnings.md</c>; the roadmap 1.2 specification
/// (<c>Documents/specs/1.2-nibrs-completion.md</c>) lists what is left out and why.
/// </summary>
public static class NibrsRules
{
    private const NibrsFindingSeverity E = NibrsFindingSeverity.Error;
    private const NibrsFindingSeverity W = NibrsFindingSeverity.Warning;
    private const NibrsRuleSource Rms = NibrsRuleSource.Rms;

    public static readonly IReadOnlyList<NibrsRule> All =
    [
        // Administrative segment (roadmap 1.2).
        new("059", E, "Administrative", "DE 1", "The ORI starts with the agency's state code."),
        new("101", E, "Administrative", "DE 1", "The agency's ORI is required."),
        new("105", E, "Administrative", "DE 3", "The incident date cannot be after today."),
        new("115", E, "Administrative", "DE 2", "The incident number cannot have a blank inside it."),
        new("117", E, "Administrative", "DE 2", "The incident number uses only A-Z, 0-9 and hyphens."),
        new("119", E, "Administrative", "DE 2A, DE 6", "Cargo theft can be entered only for certain offenses."),
        new("122", E, "Administrative", "DE 2A, DE 6", "Cargo theft (Y or N) is required for certain offenses."),
        new("155", E, "Administrative", "DE 3, DE 5", "The exceptional clearance date cannot be earlier than the incident date."),
        new("172", E, "Administrative", "DE 3", "The incident date cannot be before 1 January 1991."),
        new("1101", W, "Administrative", "DE 4, DE 7", "An incident whose offenses are all unfounded should not be cleared exceptionally."),
        new("RMS-001", E, "Administrative", "DE 2", "The incident number is at most 12 characters.", Rms),

        new("065", E, "Offense", "DE 6, DE 24", "Each offense must have at least one victim."),
        new("075", E, "Incident", "Segments 2, 4, 5", "A Group A incident needs an offense, a victim and an offender."),
        new("080", E, "Victim", "DE 25", "When every offense is a crime against society, there is one victim, S = Society/Public."),
        new("201", E, "Offense", "DE 7, 8, 8A, 9", "A mandatory offense field is blank."),
        new("205", E, "Offense", "DE 9", "Location 58 = Cyberspace is allowed only for certain offenses."),
        new("219", E, "Offense", "DE 12", "The criminal activity or gang code is not allowed for this offense."),
        new("220", E, "Offense", "DE 12", "Criminal activity is required for this offense."),
        new("221", E, "Offense", "DE 13", "A weapon or force is required for this offense."),
        new("222", E, "Offense", "DE 13", "A weapon or force can be entered only for certain offenses."),
        new("252", E, "Offense", "DE 10", "Premises entered applies only to a burglary of a hotel or rental storage facility."),
        new("253", E, "Offense", "DE 11", "Method of entry is required for a burglary."),
        new("254", E, "Offense", "DE 11", "Method of entry applies only to a burglary."),
        new("256", E, "Offense", "DE 7", "Assaults and homicides must be C = Completed."),
        new("257", E, "Offense", "DE 10", "Premises entered is required for a burglary of a hotel or rental storage facility."),
        new("266", E, "Offense", "DE 6", "A justifiable homicide is reported alone in its incident."),
        new("267", E, "Offense", "DE 13", "A homicide cannot have 99 = None as the weapon."),
        new("269", E, "Offense", "DE 13", "A simple assault with a firearm is an aggravated assault."),
        new("270", E, "Offense", "DE 8A", "Bias motivation must be 88 = None for a justifiable homicide."),
        new("401", E, "Victim", "DE 24, 31, 33, 34, 35", "A mandatory victim field is blank."),
        new("419", E, "Victim", "DE 31, 33", "Circumstances and injury can be entered only for certain offenses."),
        new("450", E, "Victim", "DE 26, 35", "A victim who is a spouse cannot be under 13."),
        new("452", E, "Victim", "DE 26", "A law enforcement officer victim is 17 to 98, or unknown."),
        new("453", E, "Victim", "DE 26, 27, 28", "Age, sex and race are required for an individual victim."),
        new("454", E, "Victim", "DE 25A, 25B, 26, 27, 28", "Officer activity, assignment, age, sex and race are required for a law enforcement officer victim."),
        new("455", E, "Victim", "DE 31, 32", "Additional justifiable homicide circumstances are required with circumstance 20 or 21."),
        new("457", E, "Victim", "DE 31, 32", "Additional justifiable homicide circumstances apply only with circumstance 20 or 21."),
        new("458", E, "Victim", "DE 26-30, 33, 34", "Person details can be entered only for an individual or law enforcement officer victim."),
        new("462", E, "Victim", "DE 31", "An aggravated assault takes circumstances 01 to 06 or 08 to 10."),
        new("463", E, "Victim", "DE 31", "A justifiable homicide takes circumstance 20 or 21."),
        new("464", E, "Victim", "DE 24, 25", "The victim of a crime against a person is an individual or a law enforcement officer."),
        new("465", E, "Victim", "DE 24, 25", "The victim of a crime against society is S = Society/Public."),
        new("467", E, "Victim", "DE 24, 25", "The victim of a crime against property cannot be S = Society/Public."),
        new("469", E, "Victim", "DE 24, 27", "The victim of rape or statutory rape is male or female."),
        new("470", E, "Victim", "DE 35", "VO = Victim Was Offender needs at least two victims and two offenders."),
        new("471", E, "Victim", "DE 34, 35", "A victim can be VO = Victim Was Offender for only one offender."),
        new("472", E, "Victim", "DE 35, 37-39", "When the offender's age, sex and race are all unknown, the relationship is RU = Relationship Unknown."),
        new("474", E, "Victim", "DE 34, 35", "Two victims cannot both be VO for the same offender."),
        new("476", E, "Victim", "DE 34, 35", "An offender can have only one spouse among the victims."),
        new("477", E, "Victim", "DE 31", "The circumstance is not permitted for the offenses this victim is connected to."),
        new("478", E, "Victim", "DE 24", "The victim is connected to offenses that cannot happen to the same victim."),
        new("479", E, "Victim", "DE 33", "A simple assault victim with a major injury suggests an aggravated assault."),
        new("480", W, "Victim", "DE 6, DE 31", "Other Felony Involved (08) needs another offense or another victim."),
        new("481", W, "Victim", "DE 24, 26", "The victim of a statutory rape should be under 18."),
        new("482", E, "Victim", "DE 24, 25", "A law enforcement officer victim must be connected to murder or an assault."),
        new("483", E, "Victim", "DE 25A, 25B, 25C", "Officer details can be entered only for a law enforcement officer victim."),
        new("486", E, "Victim", "DE 13, DE 33", "A gunshot wound needs a firearm among the offense's weapons."),
        new("554", E, "Victim", "DE 26, 35, 37", "The victim's and offender's ages must fit the relationship."),
        new("490", E, "Incident", "DE 3, 25", "The incident hour is required when an officer is killed or assaulted."),
        new("550", E, "Offender", "DE 35, 37", "An offender who is a spouse cannot be under 13."),

        new("557", E, "Offender", "DE 4, DE 36", "An incident cleared exceptionally cannot have only the unknown offender (00)."),
        new("558", E, "Offender", "DE 4, DE 37-39", "An incident cleared exceptionally needs an offender with known age, sex and race."),
        new("559", E, "Offender", "DE 6, 37-39", "A justifiable homicide needs at least one offender with known age, sex and race."),

        // Charges (roadmap 1.2, specification section 2A).
        new("RMS-008", W, "Offense", "DE 3, 6", "A linked charge was not in effect on the incident date.", Rms),

        // Arrestee Segment (roadmap 1.2).
        new("071", E, "Arrestee", "DE 4, 5, 42", "An arrestee cannot be arrested on or before the exceptional clearance date."),
        new("601", E, "Arrestee", "DE 43, 45, 46, 47, 48, 49", "A mandatory arrestee field is blank."),
        new("605", E, "Arrestee", "DE 42", "The arrest date cannot be after today."),
        new("617", E, "Arrestee", "DE 41", "The arrest transaction number uses only A-Z, 0-9 and hyphens."),
        new("652", E, "Arrestee", "DE 47, 52", "The disposition is required for an arrestee under 18."),
        new("653", E, "Arrestee", "DE 47, 52", "The disposition is entered only for an arrestee under 18."),
        new("656", E, "Arrestee", "DE 36, Segment 6", "An incident cannot have more arrestees than offenders, or arrestees with only the unknown offender."),
        new("665", E, "Arrestee", "DE 3, 42", "The arrest date cannot be earlier than the incident date."),
        new("669", E, "Arrestee", "DE 6", "A justifiable homicide cannot have arrestees."),
        new("1601", W, "Arrestee", "DE 47", "An arrestee under 3 may be a sequence number entered as an age."),
        new("1608", W, "Arrestee", "DE 45, 47", "Driving under the influence with an arrestee under 13."),
        new("1609", W, "Arrestee", "DE 45, 47", "Homicide, rape or robbery with an arrestee under 11."),
        new("1610", W, "Arrestee", "DE 7", "An incident whose offenses are all unfounded should have no arrestee."),
        new("1640", W, "Arrestee", "DE 47, 52", "An age range spanning 18 with a juvenile average and no disposition."),
        new("1641", W, "Arrestee", "DE 47", "Age 99 means over 98, not unknown."),
        new("1651", W, "Arrestee", "DE 47", "An age range of 01 to 98 or 99 says nothing."),
        new("RMS-002", E, "Arrestee", "DE 41", "The arrest transaction number is at most 12 characters.", Rms),
        new("RMS-004", W, "Arrestee", "Segment 6", "A linked arrest or citation is not reported until it is opened or issued.", Rms),
        new("RMS-005", W, "Arrestee", "DE 45", "Records reported as one apprehension have different arrest offenses: the primary record's is reported.", Rms),
        new("RMS-006", W, "Arrestee", "Segment 6, 7", "Several records are reported as one apprehension of the same person.", Rms),
        new("RMS-007", E, "Arrestee", "DE 41", "Another arrest or citation of the agency gives the same arrest transaction number.", Rms),

        // Group B Arrest Report Segment (roadmap 1.2).
        new("088", E, "Group B", "DE 2, 41", "A Group B arrest transaction number cannot equal an incident number of the agency."),
        new("701", E, "Group B", "DE 1, 43, 45, 46, 47, 48, 49", "A mandatory Group B arrest field is blank."),
        new("705", E, "Group B", "DE 42", "The arrest date cannot be after today."),
        new("717", E, "Group B", "DE 41", "The arrest transaction number uses only A-Z, 0-9 and hyphens."),
        new("752", E, "Group B", "DE 47, 52", "The disposition is required for an arrestee under 18."),
        new("753", E, "Group B", "DE 47, 52", "The disposition is entered only for an arrestee under 18."),
        new("1701", W, "Group B", "DE 47", "An arrestee under 3 may be a sequence number entered as an age."),
        new("1708", W, "Group B", "DE 45, 47", "Driving under the influence with an arrestee under 13."),
        new("1740", W, "Group B", "DE 47, 52", "An age range spanning 18 with a juvenile average and no disposition."),
        new("1741", W, "Group B", "DE 47", "Age 99 means over 98, not unknown."),
        new("1751", W, "Group B", "DE 47", "An age range of 01 to 98 or 99 says nothing."),
        new("RMS-003", W, "Group B", "DE 45, Segment 6", "The arrest offense is Group A, but no linked incident reports a Group A offense yet.", Rms),
    ];

    private static readonly Dictionary<string, NibrsRule> ByNumber = All.ToDictionary(r => r.Number);

    public static NibrsRule Get(string number) => ByNumber[number];

    /// <summary>How the screen names a finding's rule: "FBI error 557", "DPS warning T-1863", "RMS check RMS-001".</summary>
    public static string Describe(string number)
    {
        if (!ByNumber.TryGetValue(number, out var rule))
            return string.IsNullOrEmpty(number) ? "RMS check" : number;

        var kind = rule.Severity == NibrsFindingSeverity.Error ? "error" : "warning";
        return rule.Source switch
        {
            NibrsRuleSource.Fbi => $"FBI {kind} {rule.Number}",
            NibrsRuleSource.TexasDps => $"DPS {kind} {rule.Number}",
            _ => $"RMS check {rule.Number}",
        };
    }
}
