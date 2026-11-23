namespace Modules.Records.Domain.Common.Nibrs;

public enum NibrsFindingSeverity
{
    /// <summary>The FBI would reject the incident.</summary>
    Error,

    /// <summary>The FBI would accept the incident but flags the data as doubtful.</summary>
    Warning,
}

/// <summary>One rule of the NIBRS check: the FBI error number, the segment and data elements it reads, and what it says.</summary>
public sealed record NibrsRule(string Number, NibrsFindingSeverity Severity, string Segment, string Elements, string Summary);

/// <summary>
/// The rules <see cref="NibrsIncidentCheck"/> applies, keyed by FBI error number (NIBRS Technical
/// Specification 2025.0, sections 3.3 and 5). Several FBI numbers are generic ("must contain
/// data", 201 and 401); the finding's message names the element. Rules that need structures not
/// built yet, such as the Property Segment (074 to 084) and arrestees (6xx), are not listed.
/// Source: the nibrs-ucr-reporting skill, <c>references/data-elements-*.md</c> and
/// <c>references/error-codes-*.md</c>.
/// </summary>
public static class NibrsRules
{
    private const NibrsFindingSeverity E = NibrsFindingSeverity.Error;
    private const NibrsFindingSeverity W = NibrsFindingSeverity.Warning;

    public static readonly IReadOnlyList<NibrsRule> All =
    [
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
        new("481", W, "Victim", "DE 24, 26", "The victim of a statutory rape should be under 18."),
        new("482", E, "Victim", "DE 24, 25", "A law enforcement officer victim must be connected to murder or an assault."),
        new("483", E, "Victim", "DE 25A, 25B, 25C", "Officer details can be entered only for a law enforcement officer victim."),
        new("490", E, "Incident", "DE 3, 25", "The incident hour is required when an officer is killed or assaulted."),
        new("550", E, "Offender", "DE 35, 37", "An offender who is a spouse cannot be under 13."),
        new("559", E, "Offender", "DE 6, 37-39", "A justifiable homicide needs at least one offender with known age, sex and race."),
    ];

    private static readonly Dictionary<string, NibrsRule> ByNumber = All.ToDictionary(r => r.Number);

    public static NibrsRule Get(string number) => ByNumber[number];
}
