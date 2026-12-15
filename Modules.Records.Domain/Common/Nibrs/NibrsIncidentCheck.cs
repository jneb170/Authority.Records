using Modules.Records.Domain.Entities;

namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// A problem the NIBRS check found: the FBI error number, where it is and what to do.
/// <paramref name="ItemId"/> is the offense, victim or offender, the arrest or citation that supplies
/// an arrestee, or null for the incident.
/// <paramref name="ErrorNumber"/> is the rule's number in <see cref="NibrsRules"/> (an RMS check
/// is numbered "RMS-001" and so on), or empty for a finding no rule numbers.
/// </summary>
public sealed record NibrsFinding(
    string ErrorNumber,
    NibrsFindingSeverity Severity,
    string Segment,
    Guid? ItemId,
    string ItemLabel,
    string Message)
{
    /// <summary>
    /// Who defines the rule and its number, as a screen names it (<see cref="NibrsRules.Describe"/>): "FBI error 557",
    /// "DPS warning T-1863", "RMS check RMS-001", or "RMS check" for a finding no rule numbers.
    /// </summary>
    public string SourceLabel => NibrsRules.Describe(ErrorNumber);
}

/// <summary>
/// Checks an incident's offense, victim and offender segments against the FBI edits in
/// <see cref="NibrsRules"/> and returns every problem found. It never changes the incident and
/// never blocks a save: an officer can keep a half-finished draft, and the findings say what is
/// left. The intended points to run it are when a report is submitted for approval and again at
/// export (nibrs-ucr-reporting skill, working method 4).
/// </summary>
public static partial class NibrsIncidentCheck
{
    /// <summary>DE 2 is 12 characters.</summary>
    public const int IncidentNumberMaxLength = 12;

    /// <summary>What a DE 2 finding asks for: this report's number corrected, and new reports numbered so NIBRS takes them.</summary>
    private const string FixTheNumber =
        "Correct this report's number (Correct incident number), and change the agency's incident number format if it made it.";

    // Offense groups named by the edits that use them.
    internal static readonly HashSet<string> Homicides = ["09A", "09B", "09C"];

    /// <summary>The DE 13 value a homicide can't take (edit 267): 99 = None.</summary>
    internal static readonly IReadOnlySet<string> HomicideWeaponsNotAllowed = new HashSet<string> { "99" };

    /// <summary>13B Simple Assault, which can't involve a firearm (edit 269): it would be 13A.</summary>
    internal const string SimpleAssault = "13B";

    /// <summary>09C Justifiable Homicide, whose only bias motivation is <see cref="JustifiableHomicideBias"/> (edit 270).</summary>
    internal const string JustifiableHomicide = "09C";

    /// <summary>The only DE 8A value a justifiable homicide takes (edit 270): 88 = None.</summary>
    internal static readonly IReadOnlySet<string> JustifiableHomicideBias = new HashSet<string> { "88" };
    internal static readonly HashSet<string> MustBeCompleted = ["09A", "09B", "09C", "13A", "13B", "13C"];

    internal static readonly HashSet<string> CyberspaceAllowed =
    [
        "210", "250", "270", "280", "290", "370", "510", "26A", "26B", "26C", "26D", "26E", "26F", "26G",
        "39A", "39B", "39C", "13C", "35A", "35B", "520", "64A", "64B", "40A", "40B", "40C",
    ];

    /// <summary>The offenses that take DE 11 Method of Entry (edits 253, 254): 220 Burglary.</summary>
    internal static readonly IReadOnlySet<string> MethodOfEntryOffenses = new HashSet<string> { "220" };

    /// <summary>The offenses that take DE 10 Number of Premises Entered at <see cref="PremisesEnteredLocations"/> (edits 252, 257): 220 Burglary.</summary>
    internal static readonly IReadOnlySet<string> PremisesEnteredOffenses = new HashSet<string> { "220" };

    /// <summary>The DE 9 locations at which a burglary takes DE 10 Number of Premises Entered (edits 252, 257): 14 = Hotel/Motel/Etc. and 19 = Rental Storage Facility.</summary>
    internal static readonly IReadOnlySet<string> PremisesEnteredLocations = new HashSet<string> { "14", "19" };

    /// <summary>A person victim connected to the offense is related to each known offender (DE 34, 35): a crime against a person, robbery (120), or one that is not a crime (justifiable homicide).</summary>
    internal static bool RequiresRelationships(NibrsOffense offense) => offense.CrimeAgainst is "Person" or "Not a Crime" || offense.Code == "120";

    internal static readonly HashSet<string> WeaponOffenses =
    [
        "09A", "09B", "09C", "100", "11A", "11B", "11C", "11D", "120", "13A", "13B", "210", "520", "64A", "64B",
    ];

    internal static readonly HashSet<string> CriminalActivityRequired = ["250", "280", "35A", "35B", "39C", "370", "520", "720"];

    /// <summary>The DE 12 codes edit 219 allows for each offense; an offense not listed takes none.</summary>
    internal static readonly Dictionary<string, HashSet<string>> CriminalActivityAllowed = BuildCriminalActivityAllowed();

    /// <summary>For the offenses that require DE 12: the codes of which at least one must be entered (edit 219).</summary>
    private static readonly HashSet<string> CoreCriminalActivities = ["B", "C", "D", "E", "O", "P", "T", "U"];
    private static readonly HashSet<string> AnimalCrueltyActivities = ["A", "F", "I", "S"];

    internal static readonly HashSet<string> InjuryOffenses =
    [
        "100", "09A", "09B", "09C", "11A", "11B", "11C", "11D", "120", "13A", "13B", "210", "64A", "64B",
    ];

    internal static readonly HashSet<string> CircumstanceOffenses = ["09A", "09B", "09C", "13A"];

    internal static readonly Dictionary<string, HashSet<string>> CircumstancesByOffense = new()
    {
        ["13A"] = ["01", "02", "03", "04", "05", "06", "08", "09", "10"],
        ["09A"] = ["01", "02", "03", "04", "05", "06", "07", "08", "09", "10"],
        ["09B"] = ["30", "31", "32", "33", "34"],
        ["09C"] = ["20", "21"],
    };

    internal static readonly HashSet<string> OfficerOffenses = ["09A", "13A", "13B", "13C"];

    /// <summary>Edit 478: offenses that cannot both happen to one victim (mutually exclusive or lesser included).</summary>
    private static readonly HashSet<(string, string)> ExclusiveOffensePairs = BuildExclusivePairs();

    /// <summary>
    /// Runs every rule that applies to the incident. <paramref name="context"/> carries the agency's
    /// settings and the dates the date rules compare (see <see cref="NibrsCheckContext"/>).
    /// </summary>
    public static IReadOnlyList<NibrsFinding> Run(Incident incident, NibrsCheckContext context)
    {
        var findings = new List<NibrsFinding>();
        var offenses = incident.Offenses;
        var victims = incident.Victims;
        var offenders = incident.Offenders;
        var texas = context.State.HasTexasNibrsAddendum;

        // Texas Segment 9 can stand alone, with no Group A offense (DPS, "Standalone Segment 9").
        if (texas)
            CheckTexasSexualAssault(incident, findings);

        if (offenses.Count == 0)
        {
            // Nothing entered: the incident is not a Group A report yet. A Group A charge on the
            // incident is a prompt to add one, which the application layer raises.
            return findings;
        }

        CheckAdministrative(incident, offenses, offenders, context, findings);
        CheckIncident(incident, offenses, victims, offenders, findings);

        foreach (var offense in offenses)
            CheckOffense(offense, findings);

        foreach (var victim in victims)
            CheckVictim(victim, offenses, offenders, victims.Count, findings);

        CheckRelationshipsAcrossVictims(victims, offenders, findings);

        CheckArrestees(incident, offenses, offenders, context, findings);

        CheckProperty(incident, context, findings);

        if (texas)
        {
            CheckTexasSegments(offenses, victims, offenders, findings);
            CheckTexasFamilyViolence(incident, findings);
        }

        return findings;
    }

    // ---------------------------------------------------------------------
    // Administrative segment: DE 1 to DE 5 and DE 2A (roadmap 1.2)
    // ---------------------------------------------------------------------

    private static void CheckAdministrative(
        Incident incident,
        IReadOnlyList<IncidentOffense> offenses,
        IReadOnlyList<IncidentOffender> offenders,
        NibrsCheckContext context,
        List<NibrsFinding> findings)
    {
        void Report(string number, string message) => Add(findings, number, "Administrative", null, "Incident", message);

        // DE 1 ORI: the agency's setting.
        if (context.Ori is not { } ori)
        {
            Report("101", "The agency's ORI (DE 1) is not set. An administrator enters it in the agency settings (AgencyOri).");
        }
        else if (context.State.Code.Length == 2 && NibrsSettings.OriStatePrefix(context.State.Code) is var prefix
                 && !ori.StartsWith(prefix, StringComparison.Ordinal))
        {
            Report("059", $"The agency's ORI {ori} does not start with {prefix}, the code of the agency's state. Correct the ORI or the agency's state.");
        }

        // DE 2 Incident Number (always present: IncidentDetails requires it). The agency's numbering
        // format decides its shape; a report's own number is fixed by Correct incident number (the owner's ruling of
        // 14 December 2026).
        var number = incident.IncidentNum.Trim();
        if (number.Contains(' '))
            Report("115", $"The incident number \"{number}\" has a blank inside it (DE 2). {FixTheNumber}");

        if (number.Any(c => c != ' ' && c != '-' && !char.IsAsciiLetterOrDigit(c)))
            Report("117", $"The incident number \"{number}\" uses a character other than A-Z, 0-9 or a hyphen (DE 2). {FixTheNumber}");

        if (number.Length > IncidentNumberMaxLength)
            Report("RMS-001", $"The incident number \"{number}\" is longer than {IncidentNumberMaxLength} characters, so it can't be reported (DE 2). {FixTheNumber}");

        // DE 3 Incident Date. When it is unknown the report date is reported instead, with R.
        if (context.IncidentDate is { } incidentDate)
        {
            if (incidentDate > context.Today)
                Report("105", "The incident date (DE 3) is after today. Correct when it occurred.");
            else if (incidentDate < NibrsCheckContext.EarliestIncidentDate)
                Report("172", "The incident date (DE 3) is before 1 January 1991, when the FBI began accepting NIBRS data. Correct when it occurred.");
        }

        // DE 2A Cargo Theft, for an agency that reports it.
        if (context.ReportsCargoTheft)
        {
            var cargoOffense = offenses.Any(o => NibrsCodes.CargoTheftOffenses.Contains(o.OffenseCode));
            if (cargoOffense && incident.CargoTheft is null)
                Report("122", "Say whether this was a cargo theft (DE 2A): Y = Yes or N = No.");
            else if (!cargoOffense && incident.CargoTheft is not null)
                Report("119", "Cargo theft (DE 2A) applies only to robbery, extortion, burglary, some larcenies, motor vehicle theft, some frauds, embezzlement and bribery. Clear it.");
        }

        // DE 4 and DE 5 Exceptional Clearance.
        if (!incident.IsClearedExceptionally)
            return;

        if (context.IncidentDate is { } occurred && incident.ExceptionalClearanceDate < occurred)
            Report("155", "The exceptional clearance date (DE 5) is earlier than the incident date (DE 3).");

        if (offenders.Count > 0 && offenders.All(o => o.IsUnknown))
        {
            Add(findings, "557", "Offender", null, "Incident",
                "An incident cleared exceptionally has an identified offender, so it can't report only the unknown offender (00). Enter the offender.");
        }
        else if (offenders.Count > 0 && !offenders.Any(o => o.HasKnownAgeSexAndRace))
        {
            Add(findings, "558", "Offender", null, "Incident",
                "An incident cleared exceptionally needs at least one offender whose age, sex and race are all known.");
        }

        if (offenses.All(o => o.AttemptedCompleted == "U"))
        {
            Report("1101", "Every offense is U = Unfounded, so the incident should not be cleared exceptionally. Remove the clearance or correct the offenses.");
        }
    }

    // ---------------------------------------------------------------------
    // Incident level
    // ---------------------------------------------------------------------

    private static void CheckIncident(
        Incident incident,
        IReadOnlyList<IncidentOffense> offenses,
        IReadOnlyList<IncidentVictim> victims,
        IReadOnlyList<IncidentOffender> offenders,
        List<NibrsFinding> findings)
    {
        if (victims.Count == 0)
            Add(findings, "075", "Incident", null, "Incident", "Add at least one victim. Every Group A incident has a Victim Segment.");

        if (offenders.Count == 0)
        {
            Add(findings, "075", "Incident", null, "Incident",
                "Add at least one offender. If nothing at all is known about the offenders, add the unknown offender (00).");
        }

        foreach (var offense in offenses)
        {
            if (victims.Count > 0 && !victims.Any(v => v.OffenseCodeList.Contains(offense.OffenseCode)))
            {
                Add(findings, "065", "Offense", offense.Id, OffenseLabel(offense),
                    $"No victim is connected to {OffenseLabel(offense)}. Connect at least one victim to it.");
            }
        }

        if (offenses.Any(o => o.OffenseCode == "09C") && offenses.Count > 1)
        {
            Add(findings, "266", "Offense", null, "Incident",
                "A justifiable homicide is reported in an incident of its own. Report the other offenses in a separate incident.");
        }

        if (offenses.All(o => o.Offense.CrimeAgainst == "Society") &&
            (victims.Count > 1 || victims.Any(v => v.VictimType != NibrsCodes.VictimSociety)))
        {
            Add(findings, "080", "Victim", null, "Incident",
                "Every offense here is a crime against society, so the incident has exactly one victim, S = Society/Public.");
        }

        if (offenses.Any(o => o.OffenseCode == "09C") && offenders.Count > 0 && !offenders.Any(o => o.HasKnownAgeSexAndRace))
        {
            Add(findings, "559", "Offender", null, "Incident",
                "A justifiable homicide needs at least one offender with known age, sex and race.");
        }

        if (incident.OccurredOn is null && victims.Any(v =>
                v.VictimType == NibrsCodes.VictimLawEnforcement && v.OffenseCodeList.Any(OfficerOffenses.Contains)))
        {
            Add(findings, "490", "Incident", null, "Incident",
                "An officer was killed or assaulted, so the incident's date and hour are required. Enter when it occurred.");
        }
    }

    // ---------------------------------------------------------------------
    // Offense segment
    // ---------------------------------------------------------------------

    private static void CheckOffense(IncidentOffense offense, List<NibrsFinding> findings)
    {
        var code = offense.OffenseCode;
        var label = OffenseLabel(offense);
        void Report(string number, string message) => Add(findings, number, "Offense", offense.Id, label, message);

        if (offense.AttemptedCompleted is null)
            Report("201", "DE 7 Attempted/Completed is blank.");
        else if (MustBeCompleted.Contains(code) && offense.AttemptedCompleted != "C")
            Report("256", "Assaults and homicides are always C = Completed. An attempted murder is an aggravated assault.");

        if (offense.OffenderSuspectedOfUsingCodes.Count == 0)
            Report("201", "DE 8 Offender Suspected of Using is blank. Enter N = Not Applicable if none applies.");

        var bias = offense.BiasMotivationCodes;
        if (bias.Count == 0)
            Report("201", "DE 8A Bias Motivation is blank. Enter 88 = None if there was no bias.");
        else if (code == JustifiableHomicide && !(bias.Count == 1 && JustifiableHomicideBias.Contains(bias[0])))
            Report("270", "A justifiable homicide has bias motivation 88 = None.");

        if (offense.LocationType is null)
            Report("201", "DE 9 Location Type is blank.");
        else if (offense.LocationType == NibrsCodes.CyberspaceLocationType && !CyberspaceAllowed.Contains(code))
            Report("205", $"58 = Cyberspace is not a valid location for {label}.");

        var usesPremises = NibrsOffenseFields.UsesPremisesEntered(code, offense.LocationType);
        if (usesPremises && offense.PremisesEntered is null)
            Report("257", "Enter the number of rooms or units entered (DE 10) for a burglary of a hotel or rental storage facility.");
        else if (offense.PremisesEntered is not null && !usesPremises)
            Report("252", "DE 10 Number of Premises Entered applies only to a burglary of a hotel (14) or rental storage facility (19). Clear it.");

        var usesMethodOfEntry = NibrsOffenseFields.UsesMethodOfEntry(code);
        if (usesMethodOfEntry && offense.MethodOfEntry is null)
            Report("253", "Enter the method of entry (DE 11): F = Force or N = No Force.");
        else if (!usesMethodOfEntry && offense.MethodOfEntry is not null)
            Report("254", "DE 11 Method of Entry applies only to a burglary. Clear it.");

        CheckCriminalActivity(offense, Report);

        var weapons = offense.WeaponList;
        if (WeaponOffenses.Contains(code))
        {
            if (weapons.Count == 0)
                Report("221", "DE 13 Type Weapon/Force Involved is required for this offense. Enter 99 = None if no weapon or force was used.");
        }
        else if (weapons.Count > 0)
        {
            Report("222", $"DE 13 Type Weapon/Force Involved can't be entered for {label}. Clear it.");
        }

        if (Homicides.Contains(code) && weapons.Any(w => HomicideWeaponsNotAllowed.Contains(w.Code)))
            Report("267", "A homicide always involves a weapon or force. Replace 99 = None; use 95 = Unknown if it isn't known.");

        if (code == SimpleAssault && weapons.Any(w => NibrsCodes.FirearmWeapons.Contains(w.Code)))
            Report("269", "A firearm was involved, so this is 13A Aggravated Assault, not 13B Simple Assault. Reclassify the offense.");
    }

    private static void CheckCriminalActivity(IncidentOffense offense, Action<string, string> report)
    {
        var code = offense.OffenseCode;
        var activities = offense.CriminalActivityCodes;

        if (CriminalActivityRequired.Contains(code))
        {
            if (activities.Count == 0)
            {
                report("220", "DE 12 Type Criminal Activity is required for this offense: what the offender was doing, such as P = Possessing/Concealing.");
                return;
            }

            var core = code == "720" ? AnimalCrueltyActivities : CoreCriminalActivities;
            if (!activities.Any(core.Contains))
            {
                report("219", $"Enter at least one of {string.Join(", ", core.Order())} in DE 12 for this offense; gang and conspiracy codes alone are not enough.");
            }
        }

        if (activities.Count == 0)
            return;

        if (!CriminalActivityAllowed.TryGetValue(code, out var allowed))
        {
            report("219", $"DE 12 Type Criminal Activity/Gang Information can't be entered for {OffenseLabel(offense)}. Clear it.");
            return;
        }

        var notAllowed = activities.Where(a => !allowed.Contains(a)).ToList();
        if (notAllowed.Count > 0)
        {
            report("219", $"DE 12 value {string.Join(", ", notAllowed.Select(NibrsCodes.CriminalActivity.Describe))} is not allowed for {OffenseLabel(offense)}.");
        }
    }

    // ---------------------------------------------------------------------
    // Victim segment
    // ---------------------------------------------------------------------

    private static void CheckVictim(
        IncidentVictim victim,
        IReadOnlyList<IncidentOffense> offenses,
        IReadOnlyList<IncidentOffender> offenders,
        int victimCount,
        List<NibrsFinding> findings)
    {
        var label = $"Victim {victim.SequenceLabel}";
        void Report(string number, string message) => Add(findings, number, "Victim", victim.Id, label, message);

        var codes = victim.OffenseCodeList;
        var connected = offenses.Where(o => codes.Contains(o.OffenseCode)).Select(o => o.Offense).ToList();
        var type = victim.VictimType;
        var isPerson = victim.IsPerson;

        if (codes.Count == 0)
            Report("401", "Connect the victim to at least one offense (DE 24).");

        // Type of victim against what was done to them.
        if (connected.Any(o => o.CrimeAgainst is "Person" or "Not a Crime") && !isPerson)
            Report("464", "This victim suffered a crime against a person, so the type is I = Individual or L = Law Enforcement Officer.");

        if (connected.Any(o => o.CrimeAgainst == "Society") && type != NibrsCodes.VictimSociety)
            Report("465", "This victim is connected to a crime against society, so the type is S = Society/Public.");

        if (connected.Any(o => o.CrimeAgainst == "Property") && type == NibrsCodes.VictimSociety)
            Report("467", "A crime against property has a victim who owns the property, not S = Society/Public.");

        if (type == NibrsCodes.VictimLawEnforcement && codes.Count > 0 && !codes.Any(OfficerOffenses.Contains))
            Report("482", "A law enforcement officer victim is reported only for murder (09A) or assault (13A, 13B, 13C). Use I = Individual otherwise.");

        // Person descriptors.
        var age = victim.ParsedAge;
        if (type == NibrsCodes.VictimIndividual && (age is null || victim.Sex is null || victim.Race is null))
            Report("453", $"Enter the victim's {Missing(age is null, "age", victim.Sex is null, "sex", victim.Race is null, "race")}. Use the unknown value when it isn't known.");

        if (type == NibrsCodes.VictimLawEnforcement &&
            (age is null || victim.Sex is null || victim.Race is null || victim.OfficerActivity is null || victim.OfficerAssignment is null))
        {
            Report("454", $"For an officer victim enter {Missing(age is null, "age", victim.Sex is null, "sex", victim.Race is null, "race",
                victim.OfficerActivity is null, "activity (DE 25A)", victim.OfficerAssignment is null, "assignment (DE 25B)")}.");
        }

        if (!isPerson && (age is not null || victim.Sex is not null || victim.Race is not null || victim.Ethnicity is not null ||
                          victim.ResidentStatus is not null || victim.InjuryCodes.Count > 0 || victim.RelationshipList.Count > 0))
        {
            Report("458", "Age, sex, race, ethnicity, resident status, injury and relationships apply only to an individual or officer victim. Clear them.");
        }

        if (type != NibrsCodes.VictimLawEnforcement &&
            (victim.OfficerActivity is not null || victim.OfficerAssignment is not null || victim.OfficerOtherOri is not null))
        {
            Report("483", "Officer activity, assignment and other-agency ORI apply only to a law enforcement officer victim. Clear them.");
        }

        // The DE 26 guidance says the only valid range for an officer is within 17-98, so both ends
        // of a range are tested here, not the stored average used by 450 and 550.
        if (type == NibrsCodes.VictimLawEnforcement && age is { IsUnknown: false } && (age.IsInfant || age.Low < 17 || age.High > 98))
            Report("452", "An officer victim's age is 17 to 98, or 00 if unknown.");

        if (codes.Any(c => c is "11A" or "36B") && isPerson && victim.Sex is not ("M" or "F"))
            Report("469", "The victim of rape or statutory rape is reported as M = Male or F = Female.");

        if (codes.Contains("36B") && age is { IsUnknown: false } && !age.IsJuvenile)
            Report("481", "A statutory rape victim is normally under 18. Check the age or the offense.");

        // Offense combinations on one victim.
        foreach (var pair in ExclusivePairsIn(codes))
            Report("478", $"{pair.Item1} and {pair.Item2} can't both be reported for the same victim. One is a lesser included or mutually exclusive offense of the other.");

        CheckCircumstances(victim, codes, Report);
        CheckInjuries(victim, codes, connected, isPerson, Report);
        CheckRelationships(victim, connected, offenders, isPerson, Report);

        // 480 (warning): Other Felony Involved needs another felony, as another offense or another victim.
        if (victim.CircumstanceCodes.Contains("08") && offenses.Count == 1 && victimCount == 1)
            Report("480", "Circumstance 08 = Other Felony Involved needs another offense, or another victim, on the incident. Check the circumstance.");

        // 486: a gunshot wound was made by a firearm.
        if (victim.InjuryCodes.Contains("G") &&
            !offenses.Where(o => codes.Contains(o.OffenseCode)).SelectMany(o => o.WeaponList).Any(w => NibrsCodes.FirearmWeapons.Contains(w.Code)))
        {
            Report("486", "The victim has a gunshot wound (G), but no firearm is among the weapons of the victim's offenses (DE 13). Correct the injury or the weapon.");
        }
    }

    private static void CheckCircumstances(IncidentVictim victim, IReadOnlyList<string> codes, Action<string, string> report)
    {
        var circumstances = victim.CircumstanceCodes;
        var circumstanceOffenses = codes.Where(CircumstanceOffenses.Contains).ToList();

        if (circumstanceOffenses.Count > 0 && circumstances.Count == 0)
            report("401", "Enter the aggravated assault or homicide circumstances (DE 31). Use 10 = Unknown Circumstances if they aren't known.");

        if (circumstances.Count > 0 && circumstanceOffenses.Count == 0)
            report("419", "Circumstances (DE 31) apply only to murder, negligent manslaughter, justifiable homicide and aggravated assault. Clear them.");

        if (circumstanceOffenses.Count > 0)
        {
            var permitted = circumstanceOffenses.SelectMany(c => CircumstancesByOffense[c]).ToHashSet();
            foreach (var circumstance in circumstances.Where(c => !permitted.Contains(c)))
            {
                var described = NibrsCodes.Circumstances.Describe(circumstance);
                if (circumstanceOffenses.Contains("09C"))
                    report("463", $"A justifiable homicide takes circumstance 20 or 21, not {described}.");
                else if (circumstanceOffenses.SequenceEqual(["13A"]))
                    report("462", $"An aggravated assault takes circumstances 01 to 06 or 08 to 10, not {described}.");
                else
                    report("477", $"{described} is not a circumstance of the offenses this victim is connected to.");
            }
        }

        var justifiableCircumstance = NibrsOffenseFields.UsesJustifiableHomicideCircumstance(circumstances);
        if (justifiableCircumstance && victim.JustifiableHomicideCircumstance is null)
            report("455", "Enter the additional justifiable homicide circumstance (DE 32).");
        else if (!justifiableCircumstance && victim.JustifiableHomicideCircumstance is not null)
            report("457", "DE 32 applies only with circumstance 20 or 21 (a justifiable homicide). Clear it.");
    }

    private static void CheckInjuries(
        IncidentVictim victim,
        IReadOnlyList<string> codes,
        IReadOnlyList<NibrsOffense> connected,
        bool isPerson,
        Action<string, string> report)
    {
        var injuries = victim.InjuryCodes;
        var injuryOffenses = codes.Where(InjuryOffenses.Contains).ToList();

        if (isPerson && injuryOffenses.Count > 0 && injuries.Count == 0)
            report("401", "Enter the victim's injury (DE 33). Use N = None if there was no injury.");

        if (injuries.Count > 0 && injuryOffenses.Count == 0)
            report("419", "Injury (DE 33) applies only to homicide, kidnapping, sex offenses, robbery, assault, extortion and human trafficking. Clear it.");

        var personCrimes = connected.Where(o => o.CrimeAgainst == "Person").Select(o => o.Code).ToList();
        if (personCrimes.SequenceEqual(["13B"]) && injuries.Any(NibrsCodes.MajorInjuries.Contains))
            report("479", "A major injury with simple assault as the only person crime suggests 13A Aggravated Assault. Reclassify the offense or correct the injury.");
    }

    private static void CheckRelationships(
        IncidentVictim victim,
        IReadOnlyList<NibrsOffense> connected,
        IReadOnlyList<IncidentOffender> offenders,
        bool isPerson,
        Action<string, string> report)
    {
        var relationships = victim.RelationshipList;
        var needsRelationships = isPerson && connected.Any(RequiresRelationships);
        var known = offenders.Where(o => !o.IsUnknown).OrderBy(o => o.SequenceNumber).Take(IncidentVictim.MaxRelationships).ToList();

        if (needsRelationships)
        {
            var missing = known.Where(o => relationships.All(r => r.OffenderSequenceNumber != o.SequenceNumber)).ToList();
            if (missing.Count > 0)
            {
                report("401", $"Enter the victim's relationship (DE 35) to offender {string.Join(", ", missing.Select(o => o.SequenceLabel))}. "
                    + "Use RU = Relationship Unknown if it isn't known.");
            }
        }

        foreach (var relationship in relationships)
        {
            var offender = offenders.FirstOrDefault(o => o.SequenceNumber == relationship.OffenderSequenceNumber);
            if (offender is null)
                continue;

            if (offender.HasAllUnknownDescriptors && relationship.Code != NibrsCodes.RelationshipUnknown)
            {
                report("472", $"Offender {offender.SequenceLabel}'s age, sex and race are all unknown, so the relationship is RU = Relationship Unknown.");
            }

            CheckAgesFitRelationship(victim, offender, relationship.Code, report);

            if (relationship.Code == NibrsCodes.RelationshipSpouse)
            {
                // DE 26 and DE 37 store a range as its truncated average, which is the age these
                // edits read: "1015" is stored as 12 and is rejected.
                if (victim.ParsedAge is { IsUnknown: false } victimAge && victimAge.Years < 13)
                    report("450", "A victim under 13 can't be reported as the offender's spouse.");

                if (offender.ParsedAge is { IsUnknown: false } offenderAge && offenderAge.Years < 13)
                    report("550", $"Offender {offender.SequenceLabel} is under 13 and can't be reported as the victim's spouse.");
            }
        }

        var victimWasOffender = relationships.Count(r => r.Code == NibrsCodes.RelationshipVictimWasOffender);
        if (victimWasOffender > 1)
            report("471", "A victim can be VO = Victim Was Offender for one offender only.");
    }

    /// <summary>Relationships that say the victim is younger (child, foster child, grandchild) or older (parent, foster parent, grandparent) than the offender (error 554).</summary>
    private static readonly HashSet<string> VictimYounger = ["CH", "FC", "GC"];
    private static readonly HashSet<string> VictimOlder = ["PA", "FP", "GP"];

    /// <summary>
    /// Error 554: the ages must reflect the relationship. Ages compare as the FBI stores them (an
    /// age range by its truncated average); an unknown age is not compared.
    /// </summary>
    private static void CheckAgesFitRelationship(IncidentVictim victim, IncidentOffender offender, string code, Action<string, string> report)
    {
        if (victim.ParsedAge is not { IsUnknown: false } victimAge || offender.ParsedAge is not { IsUnknown: false } offenderAge)
            return;

        var label = NibrsCodes.Relationship.Describe(code);
        if (VictimYounger.Contains(code) && victimAge.Years >= offenderAge.Years)
            report("554", $"{label}: the victim should be younger than offender {offender.SequenceLabel}. Check the ages or the relationship.");
        else if (VictimOlder.Contains(code) && victimAge.Years <= offenderAge.Years)
            report("554", $"{label}: the victim should be older than offender {offender.SequenceLabel}. Check the ages or the relationship.");
    }

    private static void CheckRelationshipsAcrossVictims(
        IReadOnlyList<IncidentVictim> victims,
        IReadOnlyList<IncidentOffender> offenders,
        List<NibrsFinding> findings)
    {
        var all = victims.SelectMany(v => v.RelationshipList.Select(r => (Victim: v, Relationship: r))).ToList();

        if (all.Any(x => x.Relationship.Code == NibrsCodes.RelationshipVictimWasOffender) &&
            (victims.Count < 2 || offenders.Count(o => !o.IsUnknown) < 2))
        {
            Add(findings, "470", "Victim", null, "Incident",
                "VO = Victim Was Offender describes a fight or mutual assault, so the incident needs at least two victims and two offenders.");
        }

        foreach (var group in all.Where(x => x.Relationship.Code == NibrsCodes.RelationshipVictimWasOffender)
                     .GroupBy(x => x.Relationship.OffenderSequenceNumber)
                     .Where(g => g.Count() > 1))
        {
            Add(findings, "474", "Victim", null, "Incident",
                $"More than one victim is VO = Victim Was Offender for offender {group.Key:00}. Each offender can be only one of the victims.");
        }

        foreach (var group in all.Where(x => x.Relationship.Code == NibrsCodes.RelationshipSpouse)
                     .GroupBy(x => x.Relationship.OffenderSequenceNumber)
                     .Where(g => g.Count() > 1))
        {
            Add(findings, "476", "Victim", null, "Incident",
                $"More than one victim is the spouse of offender {group.Key:00}. An offender can have only one spouse.");
        }
    }

    // ---------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------

    private static string OffenseLabel(IncidentOffense offense) => $"{offense.OffenseCode} {offense.Offense.Name}";

    internal static void Add(List<NibrsFinding> findings, string number, string segment, Guid? itemId, string itemLabel, string message) =>
        findings.Add(new NibrsFinding(number, NibrsRules.Get(number).Severity, segment, itemId, itemLabel, message));

    internal static string Missing(params object[] pairs)
    {
        var names = new List<string>();
        for (var i = 0; i < pairs.Length; i += 2)
        {
            if ((bool)pairs[i])
                names.Add((string)pairs[i + 1]);
        }

        return names.Count switch
        {
            0 => string.Empty,
            1 => names[0],
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };
    }

    private static IEnumerable<(string, string)> ExclusivePairsIn(IReadOnlyList<string> codes)
    {
        for (var i = 0; i < codes.Count; i++)
        {
            for (var j = i + 1; j < codes.Count; j++)
            {
                if (ExclusiveOffensePairs.Contains((codes[i], codes[j])))
                    yield return (codes[i], codes[j]);
            }
        }
    }

    private static HashSet<(string, string)> BuildExclusivePairs()
    {
        var larcenies = new[] { "23A", "23B", "23C", "23D", "23E", "23F", "23G", "23H" };
        var table = new Dictionary<string, string[]>
        {
            ["09A"] = ["09B", "13A", "13B", "13C"],
            ["09B"] = ["13A", "13B", "13C"],
            ["11A"] = ["36A", "36B", "13A", "13B", "13C", "11D"],
            ["11B"] = ["36A", "36B", "13A", "13B", "13C", "11D"],
            ["11C"] = ["36A", "36B", "13A", "13B", "13C", "11D"],
            ["11D"] = ["36A", "36B", "13B", "13C"],
            ["120"] = ["13A", "13B", "13C", "240", .. larcenies],
            ["13A"] = ["13B", "13C"],
            ["13B"] = ["13C"],
        };

        var pairs = new HashSet<(string, string)>();
        foreach (var (offense, excluded) in table)
        {
            foreach (var other in excluded)
            {
                pairs.Add((offense, other));
                pairs.Add((other, offense));
            }
        }

        return pairs;
    }

    private static Dictionary<string, HashSet<string>> BuildCriminalActivityAllowed()
    {
        var map = new Dictionary<string, HashSet<string>>();
        void Allow(IEnumerable<string> offenses, params string[] codes)
        {
            foreach (var offense in offenses)
            {
                if (!map.TryGetValue(offense, out var set))
                    map[offense] = set = [];
                set.UnionWith(codes);
            }
        }

        // Edit 219, one call per part of the source's table. Where an offense appears in two
        // parts (13C, 09B: marked VERIFY in the reference), it accepts the codes of both.
        Allow(["250", "39C", "370"], "B", "C", "D", "E", "O", "P", "T", "U", "W");
        Allow(["280", "35A", "35B"], "B", "C", "D", "E", "O", "P", "T", "U", "J", "G", "N", "W");
        Allow(["520"], "B", "C", "D", "E", "O", "P", "T", "U", "R", "W");
        Allow(["09A", "09B", "100", "11A", "11B", "11C", "11D", "120", "13A", "13B", "13C", "210"], "J", "G", "N", "O", "W", "R");
        Allow(["13C", "200", "220", "240", "270", "290", "510", "23A", "23B", "23C", "23D", "23E", "23F", "23G", "23H",
               "26A", "26B", "26C", "26E", "26G", "39A", "39B", "39D", "40A", "40B"], "J", "G", "N", "O", "W");
        Allow(["64A", "64B"], "J", "G", "N", "E", "T", "W", "R");
        Allow(["26F"], "J", "G", "N", "D", "O", "W");
        Allow(["09B"], "J", "G", "N", "R");
        Allow(["26D"], "O", "W");
        Allow(["720"], "A", "F", "I", "S", "J", "G", "N", "O", "W");
        return map;
    }
}
