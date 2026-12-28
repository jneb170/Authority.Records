namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The FBI-defined values of the NIBRS offense, victim and offender data elements, from the
/// <em>NIBRS Technical Specification</em> 2025.0 (16 June 2025), section 3.3. Source: the
/// nibrs-ucr-reporting skill, <c>references/data-elements-1-22.md</c> and
/// <c>references/data-elements-23-52.md</c>.
/// <para>
/// These are fixed national code tables, not agency picklists: an agency cannot add a value the
/// FBI would reject. Offense codes themselves are in <see cref="NibrsOffenses"/>.
/// </para>
/// </summary>
public static partial class NibrsCodes
{
    private static NibrsCode C(string code, string meaning) => new(code, meaning);

    // ---------------------------------------------------------------------
    // Administrative segment
    // ---------------------------------------------------------------------

    /// <summary>
    /// DE 4 Cleared Exceptionally, without N = Not Applicable, which is what an incident reports
    /// when it has no exceptional clearance. The meanings are the User Manual's.
    /// </summary>
    public static readonly NibrsCodeList ClearedExceptionally = new("DE 4", "Cleared Exceptionally",
    [
        C("A", "Death of Offender"),
        C("B", "Prosecution Declined (by the prosecutor for a reason other than lack of probable cause)"),
        C("C", "In Custody of Other Jurisdiction (includes extradition denied)"),
        C("D", "Victim Refused to Cooperate (in the prosecution)"),
        C("E", "Juvenile/No Custody (a juvenile handled by notice to the parents or guardian, without custody)"),
    ]);

    /// <summary>
    /// The four conditions the FBI requires before an incident is cleared by exceptional means, which the user confirms
    /// (<c>SetExceptionalClearanceCommand</c>'s <c>ConditionsConfirmed</c>; NIBRS User Manual, "Exceptional clearance").
    /// </summary>
    public static readonly IReadOnlyList<string> ExceptionalClearanceConditions =
    [
        "The offender is identified.",
        "There is enough to arrest, charge and turn the offender over to the court for prosecution.",
        "The offender's exact location is known, so the offender could be taken into custody now.",
        "A reason outside the agency's control prevents arresting, charging and prosecuting the offender.",
    ];

    /// <summary>DE 4's value for an incident not cleared exceptionally.</summary>
    public const string NotClearedExceptionally = "N";

    /// <summary>The offenses for which DE 2A Cargo Theft applies (errors 119 and 122).</summary>
    public static readonly IReadOnlySet<string> CargoTheftOffenses = new HashSet<string>
    {
        "120", "210", "220", "23D", "23F", "23H", "240", "26A", "26B", "26C", "26E", "26F", "26G", "270", "510",
    };

    // ---------------------------------------------------------------------
    // Arrestee segment and Group B Arrest Report segment (DE 40 to 52)
    // ---------------------------------------------------------------------

    public static readonly NibrsCodeList TypeOfArrest = new("DE 43", "Type of Arrest",
    [
        C("O", "On-View Arrest (without a warrant or previous incident report)"),
        C("S", "Summoned/Cited (not taken into custody)"),
        C("T", "Taken Into Custody (based on a warrant and/or previously submitted incident report)"),
    ]);

    /// <summary>A citation is always reported with DE 43 = S, summoned or cited.</summary>
    public const string SummonedOrCited = "S";

    public static readonly NibrsCodeList MultipleArresteeSegments = new("DE 44", "Multiple Arrestee Segments Indicator",
    [
        C("C", "Count Arrestee"),
        C("M", "Multiple"),
        C("N", "Not Applicable"),
    ]);

    /// <summary>DE 46. 01 = Unarmed cannot be entered with another value (errors 607, 707).</summary>
    public static readonly NibrsCodeList ArresteeArmedWith = new("DE 46", "Arrestee Was Armed With",
    [
        C("01", "Unarmed"),
        C("11", "Firearm (type not stated)"),
        C("12", "Handgun"),
        C("13", "Rifle"),
        C("14", "Shotgun"),
        C("15", "Other Firearm"),
        C("16", "Lethal Cutting Instrument"),
        C("17", "Club/Blackjack/Brass Knuckles"),
    ], "01");

    public static readonly NibrsCodeList ArresteeResidentStatus = new("DE 51", "Resident Status of Arrestee",
    [
        C("R", "Resident"),
        C("N", "Nonresident"),
        C("U", "Unknown"),
    ]);

    public const string JuvenileHandledWithin = "H";
    public const string JuvenileReferred = "R";

    public static readonly NibrsCodeList JuvenileDisposition = new("DE 52", "Disposition of Arrestee Under 18",
    [
        C(JuvenileHandledWithin, "Handled Within Department (released to parents, released with warning, etc.)"),
        C(JuvenileReferred, "Referred to Other Authorities (juvenile court, probation, welfare agency, other police agency, adult court, etc.)"),
    ]);

    /// <summary>DE 52 applies to an arrestee under 18 by the FBI's definition, whatever the state's adult age.</summary>
    public const int JuvenileDispositionAgeLimit = 18;

    // ---------------------------------------------------------------------
    // Offense segment
    // ---------------------------------------------------------------------

    /// <summary>
    /// DE 7. A new offense starts as C = Completed (the owner's ruling of 6 December 2026 on #497), as the classic page
    /// always started it: most offenses are completed, and the officer changes it for an attempt.
    /// </summary>
    public static readonly NibrsCodeList AttemptedCompleted = new("DE 7", "Offense Attempted/Completed/Unfounded",
    [
        C("A", "Attempted"),
        C("C", "Completed"),
        C("U", "Unfounded"),
    ])
    {
        Default = "C",
    };

    public static readonly NibrsCodeList OffenderSuspectedOfUsing = new("DE 8", "Offender Suspected of Using",
    [
        C("A", "Alcohol"),
        C("C", "Computer Equipment (Handheld Devices)"),
        C("D", "Drugs/Narcotics"),
        C("R", "Drone/Unmanned Aircraft System"),
        C("N", "Not Applicable"),
    ], "N");

    public static readonly NibrsCodeList BiasMotivation = new("DE 8A", "Bias Motivation",
    [
        C("88", "None (no bias)"),
        C("99", "Unknown (offender's motivation not known)"),
        C("11", "Anti-White"),
        C("12", "Anti-Black or African American"),
        C("13", "Anti-American Indian or Alaska Native"),
        C("14", "Anti-Asian"),
        C("15", "Anti-Multiple Races, Group"),
        C("16", "Anti-Native Hawaiian or Other Pacific Islander"),
        C("31", "Anti-Arab"),
        C("32", "Anti-Hispanic or Latino"),
        C("33", "Anti-Other Race/Ethnicity/Ancestry"),
        C("21", "Anti-Jewish"),
        C("22", "Anti-Catholic"),
        C("23", "Anti-Protestant"),
        C("24", "Anti-Islamic (Muslim)"),
        C("25", "Anti-Other Religion"),
        C("26", "Anti-Multiple Religions, Group"),
        C("27", "Anti-Atheism/Agnosticism"),
        C("28", "Anti-Church of Jesus Christ"),
        C("29", "Anti-Jehovah's Witness"),
        C("81", "Anti-Eastern Orthodox (Russian, Greek, Other)"),
        C("82", "Anti-Other Christian"),
        C("83", "Anti-Buddhist"),
        C("84", "Anti-Hindu"),
        C("85", "Anti-Sikh"),
        C("41", "Anti-Gay (Male)"),
        C("42", "Anti-Lesbian (Female)"),
        C("43", "Anti-Lesbian, Gay, Bisexual, or Transgender (Mixed Group)"),
        C("44", "Anti-Heterosexual"),
        C("45", "Anti-Bisexual"),
        C("51", "Anti-Physical Disability"),
        C("52", "Anti-Mental Disability"),
        C("61", "Anti-Male"),
        C("62", "Anti-Female"),
        C("71", "Anti-Transgender"),
        C("72", "Anti-Gender Non-Conforming"),
    ], "88", "99");

    /// <summary>DE 9 58 = Cyberspace, allowed only for the offenses edit 205 lists (<see cref="NibrsOffenseFields.AllowsCyberspace"/>).</summary>
    public const string CyberspaceLocationType = "58";

    public static readonly NibrsCodeList LocationType = new("DE 9", "Location Type",
    [
        C("01", "Air/Bus/Train Terminal"),
        C("02", "Bank/Savings and Loan"),
        C("03", "Bar/Nightclub"),
        C("04", "Church/Synagogue/Temple/Mosque"),
        C("05", "Commercial/Office Building"),
        C("06", "Construction Site"),
        C("07", "Convenience Store"),
        C("08", "Department/Discount Store"),
        C("09", "Drug Store/Doctor's Office/Hospital"),
        C("10", "Field/Woods"),
        C("11", "Government/Public Building"),
        C("12", "Grocery/Supermarket"),
        C("13", "Highway/Road/Alley/Street/Sidewalk"),
        C("14", "Hotel/Motel/Etc."),
        C("15", "Jail/Prison/Penitentiary/Corrections Facility"),
        C("16", "Lake/Waterway/Beach"),
        C("17", "Liquor Store"),
        C("18", "Parking/Drop Lot/Garage"),
        C("19", "Rental Storage Facility"),
        C("20", "Residence/Home"),
        C("21", "Restaurant"),
        C("23", "Service/Gas Station"),
        C("24", "Specialty Store"),
        C("25", "Other/Unknown"),
        C("37", "Abandoned/Condemned Structure"),
        C("38", "Amusement Park"),
        C("39", "Arena/Stadium/Fairgrounds/Coliseum"),
        C("40", "ATM Separate from Bank"),
        C("41", "Auto Dealership New/Used"),
        C("42", "Camp/Campground"),
        C("44", "Daycare Facility"),
        C("45", "Dock/Wharf/Freight/Modal Terminal"),
        C("46", "Farm Facility"),
        C("47", "Gambling Facility/Casino/Race Track"),
        C("48", "Industrial Site"),
        C("49", "Military Installation"),
        C("50", "Park/Playground"),
        C("51", "Rest Area"),
        C("52", "School-College/University"),
        C("53", "School-Elementary/Secondary"),
        C("54", "Shelter-Mission/Homeless"),
        C("55", "Shopping Mall"),
        C("56", "Tribal Lands"),
        C("57", "Community Center"),
        C("58", "Cyberspace"),
    ]);

    public static readonly NibrsCodeList MethodOfEntry = new("DE 11", "Method of Entry",
    [
        C("F", "Force"),
        C("N", "No Force"),
    ]);

    /// <summary>
    /// DE 12. N (None/Unknown) is mutually exclusive with the gang codes J and G only, so it is
    /// not listed in <see cref="NibrsCodeList.MutuallyExclusive"/>; <see cref="NibrsCodeRules"/>
    /// checks it.
    /// </summary>
    public static readonly NibrsCodeList CriminalActivity = new("DE 12", "Type Criminal Activity/Gang Information",
    [
        C("A", "Simple/Gross Neglect"),
        C("B", "Buying/Receiving"),
        C("C", "Cultivating"),
        C("D", "Distributing/Selling"),
        C("E", "Exploiting Children"),
        C("F", "Organized Abuse (Dog Fighting and Cock Fighting)"),
        C("I", "Intentional Abuse and Torture"),
        C("O", "Operating/Promoting/Assisting/Abetting"),
        C("P", "Possessing/Concealing"),
        C("R", "Stolen Firearm"),
        C("S", "Animal Sexual Abuse (Bestiality)"),
        C("T", "Transporting/Transmitting/Importing"),
        C("U", "Using/Consuming"),
        C("W", "Conspiracy"),
        C("J", "Juvenile Gang"),
        C("G", "Other Gang"),
        C("N", "None/Unknown (gang involvement)"),
    ]);

    public static readonly NibrsCodeList WeaponForce = new("DE 13", "Type Weapon/Force Involved",
    [
        C("11", "Firearm"),
        C("12", "Handgun"),
        C("13", "Rifle"),
        C("14", "Shotgun"),
        C("15", "Other Firearm"),
        C("20", "Knife/Cutting Instrument"),
        C("30", "Blunt Object"),
        C("35", "Motor Vehicle/Vessel"),
        C("40", "Personal Weapons (hands, fists, feet, arms, teeth, etc.)"),
        C("50", "Poison"),
        C("60", "Explosives"),
        C("65", "Fire/Incendiary Device"),
        C("70", "Drugs/Narcotics/Sleeping Pills"),
        C("85", "Asphyxiation"),
        C("90", "Other (BB and pellet guns, tasers, pepper spray, etc.)"),
        C("95", "Unknown"),
        C("99", "None"),
    ], "99");

    /// <summary>The DE 13 codes that are firearms: the only ones that can carry the automatic weapon indicator.</summary>
    public static readonly IReadOnlySet<string> FirearmWeapons = new HashSet<string> { "11", "12", "13", "14", "15" };

    // ---------------------------------------------------------------------
    // Victim segment
    // ---------------------------------------------------------------------

    public const string VictimIndividual = "I";
    public const string VictimLawEnforcement = "L";
    public const string VictimSociety = "S";

    /// <summary>
    /// The DE 25 types that are people: only their victims carry age, sex, race, ethnicity, resident status, injuries
    /// and relationships (DE 26 to 30, 33 to 35), and only they can be linked to a person of the name index.
    /// </summary>
    public static readonly IReadOnlySet<string> PersonVictimTypes = new HashSet<string> { VictimIndividual, VictimLawEnforcement };

    /// <summary>
    /// The DE 25 types that are organizations (B, F, G, R, O): their victim can be linked to an organization of the name index
    /// (roadmap 1.13, D17), and nothing is read from it into the segment. Society/Public (S) and Unknown (U) link nothing.
    /// </summary>
    public static readonly IReadOnlySet<string> OrganizationVictimTypes = new HashSet<string> { "B", "F", "G", "R", "O" };

    /// <summary>
    /// The DE 25 type suggested for an organization of each type (<see cref="OrganizationTypes"/>; roadmap 1.13, D17): a school
    /// or a health care organization is a government's when public and a business when private, which the officer knows and
    /// the record does not, so it has none, nor does a club, society or association, or "Other". A suggestion only: the
    /// screen pre-selects it when no type is chosen, and no server rule picks DE 25.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> SuggestedVictimTypes = new Dictionary<string, string>
    {
        [OrganizationTypes.Business] = "B",
        [OrganizationTypes.FinancialInstitution] = "F",
        [OrganizationTypes.Government] = "G",
        [OrganizationTypes.LawEnforcementAgency] = "G",
        [OrganizationTypes.Religious] = "R",
    };

    public static readonly NibrsCodeList VictimType = new("DE 25", "Type of Victim",
    [
        C("I", "Individual"),
        C("L", "Law Enforcement Officer"),
        C("B", "Business"),
        C("F", "Financial Institution"),
        C("G", "Government"),
        C("R", "Religious Organization"),
        C("S", "Society/Public"),
        C("O", "Other"),
        C("U", "Unknown"),
    ]);

    public static readonly NibrsCodeList OfficerActivity = new("DE 25A", "Type of Officer Activity/Circumstance",
    [
        C("01", "Responding to Disturbance Call"),
        C("02", "Burglaries in Progress or Pursuing Burglary Suspects"),
        C("03", "Robberies in Progress or Pursuing Robbery Suspects"),
        C("04", "Attempting Other Arrests"),
        C("05", "Civil Disorder (Riot, Mass Disobedience)"),
        C("06", "Handling, Transporting, Custody of Prisoners"),
        C("07", "Investigating Suspicious Persons or Circumstances"),
        C("08", "Ambush-No Warning"),
        C("09", "Handling Persons with Mental Illness"),
        C("10", "Traffic Pursuits and Stops"),
        C("11", "All Other"),
    ]);

    public static readonly NibrsCodeList OfficerAssignment = new("DE 25B", "Officer Assignment Type",
    [
        C("F", "Two-Officer Vehicle"),
        C("G", "One-Officer Vehicle (Alone)"),
        C("H", "One-Officer Vehicle (Assisted)"),
        C("I", "Detective or Special Assignment (Alone)"),
        C("J", "Detective or Special Assignment (Assisted)"),
        C("K", "Other (Alone)"),
        C("L", "Other (Assisted)"),
    ]);

    /// <summary>DE 27 and DE 38. The same letters as NCIC SEX for M and F.</summary>
    public static readonly NibrsCodeList Sex = new("DE 27/38", "Sex",
    [
        C("M", "Male"),
        C("F", "Female"),
        C("U", "Unknown"),
    ]);

    /// <summary>DE 28 and DE 39. The same letters as NCIC RAC.</summary>
    public static readonly NibrsCodeList Race = new("DE 28/39", "Race",
    [
        C("W", "White"),
        C("B", "Black or African American"),
        C("I", "American Indian or Alaska Native"),
        C("A", "Asian"),
        C("P", "Native Hawaiian or Other Pacific Islander"),
        C("U", "Unknown"),
    ]);

    /// <summary>DE 29 and DE 39A. The same letters as NCIC ETN.</summary>
    public static readonly NibrsCodeList Ethnicity = new("DE 29/39A", "Ethnicity",
    [
        C("H", "Hispanic or Latino"),
        C("N", "Not Hispanic or Latino"),
        C("U", "Unknown"),
    ]);

    public static readonly NibrsCodeList ResidentStatus = new("DE 30", "Resident Status of Victim",
    [
        C("R", "Resident"),
        C("N", "Nonresident"),
        C("U", "Unknown"),
    ]);

    public static readonly NibrsCodeList Circumstances = new("DE 31", "Aggravated Assault/Homicide Circumstances",
    [
        C("01", "Argument"),
        C("02", "Assault on Law Enforcement Officer"),
        C("03", "Drug Dealing"),
        C("04", "Gangland (Organized Crime Involvement)"),
        C("05", "Juvenile Gang"),
        C("06", "Domestic Violence"),
        C("07", "Mercy Killing (homicide only)"),
        C("08", "Other Felony Involved"),
        C("09", "Other Circumstances"),
        C("10", "Unknown Circumstances"),
        C("20", "Criminal Killed by Private Citizen"),
        C("21", "Criminal Killed by Police Officer"),
        C("30", "Child Playing With Weapon"),
        C("31", "Gun-Cleaning Accident"),
        C("32", "Hunting Accident"),
        C("33", "Other Negligent Weapon Handling"),
        C("34", "Other Negligent Killing"),
    ], "10");

    /// <summary>The DE 31 values of a justifiable homicide, with which DE 32 is required and without which it is not allowed (edits 455, 457).</summary>
    public static readonly IReadOnlySet<string> JustifiableHomicideCircumstances = new HashSet<string> { "20", "21" };

    public static readonly NibrsCodeList JustifiableHomicideCircumstance = new("DE 32", "Additional Justifiable Homicide Circumstances",
    [
        C("A", "Criminal Attacked Police Officer and That Officer Killed Criminal"),
        C("B", "Criminal Attacked Police Officer and Criminal Killed by Another Police Officer"),
        C("C", "Criminal Attacked a Civilian"),
        C("D", "Criminal Attempted Flight from a Crime"),
        C("E", "Criminal Killed in Commission of a Crime"),
        C("F", "Criminal Resisted Arrest"),
        C("G", "Unable to Determine/Not Enough Information"),
    ]);

    /// <summary>
    /// DE 33. Edit 407 says one value cannot be entered with any other but prints it as a
    /// placeholder; N = None is the only value that contradicts the others, so it is treated as
    /// the mutually exclusive one.
    /// </summary>
    public static readonly NibrsCodeList Injury = new("DE 33", "Type Injury",
    [
        C("N", "None"),
        C("M", "Apparent Minor Injury"),
        C("B", "Apparent Broken Bones"),
        C("G", "Gunshot Wound"),
        C("I", "Possible Internal Injury"),
        C("L", "Severe Laceration"),
        C("O", "Other Major Injury"),
        C("T", "Loss of Teeth"),
        C("U", "Unconsciousness"),
    ], "N");

    /// <summary>DE 33 values that are major injuries for edit 479 (everything except None and Minor).</summary>
    public static readonly IReadOnlySet<string> MajorInjuries = new HashSet<string> { "B", "G", "I", "L", "O", "T", "U" };

    public const string RelationshipSpouse = "SE";
    public const string RelationshipUnknown = "RU";
    public const string RelationshipVictimWasOffender = "VO";

    public static readonly NibrsCodeList Relationship = new("DE 35", "Relationship of Victim to Offender",
    [
        C("SE", "Victim Was Spouse"),
        C("CS", "Victim Was Common-Law Spouse"),
        C("PA", "Victim Was Parent"),
        C("SB", "Victim Was Sibling"),
        C("CH", "Victim Was Child"),
        C("GP", "Victim Was Grandparent"),
        C("GC", "Victim Was Grandchild"),
        C("IL", "Victim Was In-law"),
        C("SP", "Victim Was Step-parent"),
        C("SC", "Victim Was Step-child"),
        C("SS", "Victim Was Step-sibling"),
        C("OF", "Victim Was Other Family Member"),
        C("CO", "Cohabitant (non-intimate relationship)"),
        C("FP", "Victim Was Foster Parent"),
        C("FC", "Victim Was Foster Child"),
        C("AQ", "Victim Was Acquaintance"),
        C("FR", "Victim Was Friend"),
        C("NE", "Victim Was Neighbor"),
        C("BE", "Victim Was Babysittee (the baby/child in the care of a babysitter)"),
        C("BG", "Victim Was Boyfriend/Girlfriend"),
        C("CF", "Victim Was Child of Boyfriend/Girlfriend"),
        C("XR", "Victim Was Ex-Relationship (ex-boyfriend/ex-girlfriend)"),
        C("XS", "Victim Was Ex-Spouse"),
        C("EE", "Victim Was Employee"),
        C("ER", "Victim Was Employer"),
        C("OK", "Victim Was Otherwise Known"),
        C("ST", "Victim Was Stranger"),
        C("VO", "Victim Was Offender"),
        C("RU", "Relationship Unknown"),
    ]);
}
