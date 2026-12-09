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
/// 401); the finding's message names the element. Rules that need structures not built yet are not
/// listed; the Property Segment's are added rule by rule (roadmap 1.10N PR 4, specification
/// <c>Documents/specs/1.10N-nibrs-property-segment.md</c>, "The rules"), with the Texas DPS edits on the drug seizure in
/// the same segment (PR 5b, "Texas Segment 8: drug seizure"). Source: the nibrs-ucr-reporting skill,
/// <c>references/data-elements-*.md</c>, <c>references/error-codes-*.md</c> and
/// <c>references/data-quality-warnings.md</c>; the roadmap 1.2 specification
/// (<c>Documents/specs/1.2-nibrs-completion.md</c>) lists what is left out and why.
/// </summary>
public static class NibrsRules
{
    private const NibrsFindingSeverity E = NibrsFindingSeverity.Error;
    private const NibrsFindingSeverity W = NibrsFindingSeverity.Warning;
    private const NibrsRuleSource Rms = NibrsRuleSource.Rms, Dps = NibrsRuleSource.TexasDps;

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

        // Property Segment (roadmap 1.10N PRs 4a and 4b). Their findings name the report's items (D18) and are reduced for a
        // reader without property.read (D15): the segment name below is what the reduction keys on. The specification's
        // "Construction" rows (302 to 391, and warning 383) hold by how the segments are derived and are not listed.
        new("072", E, "Property", "DE 6, 14, 15", "Property reported recovered must also be reported stolen in the incident."),
        new("073", E, "Property", "DE 18, 19", "The number of recovered vehicles cannot be more than the number stolen."),
        new("074", E, "Property", "DE 6, Segment 3", "An offense that involves property needs a Property Segment."),
        new("076", E, "Property", "DE 6, Segment 3", "A Property Segment needs an offense on the incident that involves property."),
        new("077", E, "Property", "DE 6, 7, 14", "When every offense that involves property is attempted, the loss type is None or Unknown."),
        new("078", E, "Property", "DE 6, 7, 14", "A completed offense needs a Property Segment of a loss type it allows."),
        new("081", E, "Property", "DE 6, 7, 14", "The loss type needs an offense, attempted or completed, that allows it."),
        new("084", E, "Property", "DE 6, 15, 16", "Recovered property cannot be worth more than the same property reported stolen."),
        new("301", E, "Property", "DE 16, 20, 21, 22", "A mandatory property field is blank."),
        new("356", E, "Property", "DE 16, 17", "A recovered description with a recovery date needs a value."),
        new("382", E, "Property", "DE 6, 15, 16", "Drugs/Narcotics (10) need a value unless a 35A is on the incident."),
        new("305", E, "Property", "DE 3, 17", "The recovery date cannot be earlier than the incident date or after today."),
        new("306", E, "Property", "DE 20, 22", "A drug type is entered twice only in different measurement categories, and U only once."),
        new("351", E, "Property", "DE 15, 16", "A value of $0 is allowed only for 09, 22, 48, 65, 66 and 77."),
        new("358", E, "Property", "DE 6, 7, 14, 18", "A completed motor vehicle theft reports the number of vehicles stolen."),
        new("387", E, "Property", "DE 6, 14, 15", "Seized drug equipment needs a 35B, and seized drugs a 35A, when one is the only property offense."),
        new("390", E, "Property", "DE 6, 15", "The property description is illogical for the offenses on the incident."),
        new("392", E, "Property", "DE 6, 14, 20", "A 35A with no drugs seized (None) reports the drug types involved."),
        new("1302", W, "Property", "DE 14, 15, 16", "Property burned reported as 77 Other at $10,000 or more."),
        new("1304", W, "Property", "DE 6, 15", "An aircraft stolen in a larceny."),
        new("1305", W, "Property", "DE 6, 15", "Improbable property stolen from a coin-operated machine."),
        new("1306", W, "Property", "DE 6, 15", "A structure stolen in a larceny."),
        new("1308", W, "Property", "DE 18", "More than five vehicles stolen."),
        new("1310", W, "Property", "DE 6, 15", "Credit/debit cards stolen beside 26B: the use of the card is reported, not its theft."),
        new("1312", W, "Property", "DE 6, 15", "Radios/TVs/VCRs (26) stolen in a theft from a motor vehicle or of its parts."),
        new("1314", W, "Property", "DE 12, 14", "A 35B of possessing/concealing with no property seized."),
        new("1316", W, "Property", "DE 20, 22", "Crack, cocaine or marijuana measured in dosage units."),
        new("1317", W, "Property", "DE 7, 14", "Every property offense is unfounded, and property is recovered."),
        new("1318", W, "Property", "DE 6, 14, 16", "A drug equipment violation with property seized at $1."),
        new("1342", W, "Property", "DE 15, 16", "A property value of $1,000,000 or more."),
        new("1343", W, "Property", "DE 6, 14, 15", "A 280 and a 240 with a vehicle recovered and none stolen."),

        // The RMS checks of the Property Segment (roadmap 1.10N PR 4c), in the same segment, reduced the same way. RMS-017
        // runs only where the state profile has the Texas NIBRS addendum (StateProfile.HasTexasNibrsAddendum).
        new("RMS-012", W, "Property", "DE 15", "The item's description has changed since it was added to the report; the report still reports its copy.", Rms),
        new("RMS-013", W, "Property", "DE 14, 20", "A 35A is answered None, but the report has seized drugs.", Rms),
        new("RMS-014", W, "Property", "DE 16", "Part of a description's value is unknown; the known total is reported.", Rms),
        new("RMS-015", W, "Property", "DE 16", "The FBI fixes this description's value ($0, or $1 for Pending Inventory); the recorded value is not reported.", Rms),
        new("RMS-016", E, "Property", "DE 16, 21", "A total is too large for its field (DE 16 over 999,999,999; DE 21 over 999,999,999.999).", Rms),
        new("RMS-017", E, "Property", "Seg 8, DE 20", "Texas reports at most sixteen drug entries: two in Segment 3 and fourteen in Segment 8.", Rms),
        new("RMS-018", W, "Property", "DE 22", "Some of a drug is waiting for the lab (XX) and the rest is measured; only the measured quantity is reported.", Rms),
        new("RMS-019", W, "Property", "Segment 3", "A linked arrest or citation has property in a NIBRS role; only the incident's property is reported.", Rms),
        new("RMS-020", W, "Property", "DE 14", "An offense is answered None or Unknown, but the incident reports a loss type that offense allows.", Rms),

        // The Texas DPS edits on the drug seizure (roadmap 1.10N PR 5b), only where the state profile has the Texas NIBRS
        // addendum. In the Property segment: T-825's and T-843's findings name the report's drugs and items, so they are reduced
        // the same way (D15). T-847 is read as T-825 (open question 5); the other T-8xx rows are the save's or hold by
        // construction, and the file rules are 1.15's.
        new("T-825", E, "Property", "Seg 8, DE 20, 22", "A drug type is entered once per measurement category, and U once, counting Segment 8's drug entries.", Dps),
        new("T-841", E, "Property", "Seg 8, DE 20", "X (over 3 drug types) is reported only with Segment 8's drug overflow, which drugs not seized cannot fill.", Dps),
        new("T-842", E, "Property", "T4, T5, DE 20", "Marijuana fields and gardens are entered, but no seized marijuana (E) is reported.", Dps),
        new("T-843", E, "Property", "T4, T5, DE 20, 22", "Marijuana measured in plants (E, NP) needs the type and number of fields and gardens.", Dps),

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

        // Texas DPS addendum (roadmap 1.2, specification section 3): only when the agency's state
        // profile has the Texas NIBRS addendum (StateProfile.HasTexasNibrsAddendum).
        new("T-203", E, "Offense", "DE 6", "36B Statutory Rape is not reportable in Texas.", Dps),
        new("T-208", E, "Offense", "DE 9", "Every offense in a Texas incident has the same location type.", Dps),
        new("T-221", E, "Offense", "DE 13", "The weapon cannot be 99 = None for this offense.", Dps),
        new("T-285", E, "Offense", "DE 13", "Extortion/Blackmail (210) is reported with weapon 99 = None.", Dps),
        new("T-451", E, "Victim", "DE 6, 26", "An incest (36A) victim cannot be under 17.", Dps),
        new("T-473", E, "Victim", "DE 35", "VO = Victim Was Offender is not used for 11A, 11B, 11C or 11D.", Dps),
        new("T-484", E, "Victim", "DE 6, 13, 33", "13A with personal weapons (40) cannot have injury N or M.", Dps),
        new("T-486", E, "Victim", "DE 6, 35", "The relationship for incest (36A) is PA, SP, SB, CH, SC, GP, GC or OF.", Dps),
        new("T-487", E, "Victim", "DE 6, 25", "A robbery (120) has at least one individual victim.", Dps),
        new("T-551", E, "Offender", "DE 6, 37", "An incest (36A) offender cannot be under 17.", Dps),
        new("T-1920", W, "Offense", "DE 8A", "Bias 99 = Unknown is resubmitted after investigation as 88 or a bias code.", Dps),
        new("T-1921", W, "Offense", "DE 8A", "More than one bias code: check they are right.", Dps),

        // Texas Segment 8: family violence (T2).
        new("T-844", E, "Family violence", "T2, DE 35", "Family violence is Y, but no victim has a family relationship to an offender.", Dps),
        new("T-845", E, "Family violence", "T2, DE 35", "Family violence is N, but a relationship is a family relationship.", Dps),
        new("T-846", E, "Family violence", "T2, DE 6", "Family violence is Y, but no offense is one DPS collects for family violence.", Dps),
        new("T-850", E, "Family violence", "T2, DE 35", "A relationship is OK (or CO): say whether this is family violence.", Dps),
        new("T-1863", W, "Family violence", "T2, DE 35", "OK with family violence Y is only for roommates.", Dps),

        // Texas Segment 9: sexual assault.
        new("RMS-010", E, "Sexual assault", "Seg 9 victim, DE 23, 25", "A line without 03, 06 or 08 names a victim that is not an individual victim of this incident.", Rms),
        new("RMS-011", E, "Sexual assault", "Seg 9 offender, DE 36", "A line without 03, 06 or 08 names an offender that is not on this incident.", Rms),
        new("T-915", E, "Sexual assault", "Seg 9, DE 26", "Indecency with a child (02, 03): the victim is under 17.", Dps),
        new("T-916", E, "Sexual assault", "Seg 9, DE 26", "Sexual performance by a child (06): the victim is under 18.", Dps),
        new("T-928", E, "Sexual assault", "Seg 9, DE 6", "Sexual assault or aggravated sexual assault (04, 05) needs 11A, 11B or 11C on the incident.", Dps),
        new("T-929", E, "Sexual assault", "Seg 9, DE 6", "Sexual performance by a child (06) needs 370 on the incident.", Dps),
        new("T-939", E, "Sexual assault", "Seg 9 extended", "03, 06, 08: the victim's and offender's age, sex and race are required.", Dps),
        new("T-940", E, "Sexual assault", "Seg 9 extended", "03, 06, 08: the weapon is required.", Dps),
        new("T-942", E, "Sexual assault", "Seg 9", "With no Group A offense on the incident, the only codes allowed are 03 and 08.", Dps),
        new("T-951", E, "Sexual assault", "Seg 9", "07 and 08 cannot both be on one line.", Dps),
        new("T-952", E, "Sexual assault", "Seg 9 extended", "03, 06, 08: the injury is required.", Dps),
        new("T-953", E, "Sexual assault", "Seg 9 extended", "03, 06, 08: the location is required.", Dps),
        new("T-954", E, "Sexual assault", "Seg 9 extended", "03, 06, 08: offender suspected of using is required.", Dps),
        new("T-955", E, "Sexual assault", "Seg 9 extended", "03, 06, 08: the bias motivation is required.", Dps),
        new("T-958", E, "Sexual assault", "Seg 9, DE 35", "Each line has a relationship between its victim and offender.", Dps),
        new("T-980", E, "Sexual assault", "Seg 9, DE 6", "A victim of 11A, 11B or 11C needs a line with 01, 04 or 05.", Dps),
        new("T-981", E, "Sexual assault", "Seg 9, DE 6, 26", "A victim of 11D under 17 needs a line with 01, 02 or 07.", Dps),
        new("T-982", E, "Sexual assault", "Seg 9, DE 6, 26", "A victim of 11D aged 17 or older needs a line with 01 or 07.", Dps),
        new("T-983", E, "Sexual assault", "Seg 9, DE 6", "A victim of 11C needs a line with 01, 04, 05 or 09.", Dps),
        new("T-985", E, "Sexual assault", "Seg 9 extended, DE 9", "The extended location matches the offenses' location type.", Dps),
        new("T-990", E, "Sexual assault", "Seg 9 extended, DE 8A", "The extended bias matches the bias on the related Group A offense.", Dps),
        new("T-1864", W, "Sexual assault", "Seg 9", "The victim is the offender's parent and less than 15 years older.", Dps),
        new("T-1865", W, "Sexual assault", "Seg 9", "The victim is the offender's child and less than 15 years younger.", Dps),
        new("T-1866", W, "Sexual assault", "Seg 9", "The victim is the offender's spouse or ex-spouse and under 14.", Dps),
        new("T-1867", W, "Sexual assault", "Seg 9", "The victim is the offender's sibling or stepsibling with an age difference of 18 years or more.", Dps),
        new("T-1868", W, "Sexual assault", "Seg 9", "The victim is the offender's grandchild or stepchild and older than the offender.", Dps),
        new("T-1869", W, "Sexual assault", "Seg 9", "The victim is the offender's grandparent or stepparent and younger than the offender.", Dps),
        new("T-1870", W, "Sexual assault", "Seg 9", "The offender is 10 or younger.", Dps),
        new("T-1873", W, "Sexual assault", "DE 6, 26", "Human trafficking (64A) with a victim under 14 may also be continuous sexual abuse (01).", Dps),
        new("T-1923", W, "Sexual assault", "Seg 9", "The offender is 00 = Unknown or has unknown demographics.", Dps),
        new("T-1924", W, "Sexual assault", "Seg 9", "Continuous sexual abuse (01) needs a victim under 14 or a disabled person.", Dps),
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
