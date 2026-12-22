using Modules.Records.Domain.Common;

namespace Modules.Records.Domain.FieldContacts;

/// <summary>One answer a question of the stop data offers: what is stored, and the words the state's form uses for it.</summary>
public sealed record StopDataCode(string Code, string Label);

/// <summary>Why a vehicle or a person was searched.</summary>
/// <param name="IsConsent">The driver consented, so the question whether they did is answered with it.</param>
/// <param name="NeedsTypedBasis">The officer says in their own words what justified it (A7 b).</param>
public sealed record StopSearchReason(string Code, string Label, bool IsConsent = false, bool NeedsTypedBasis = false);

/// <summary>How a stop ended: one answer of the form's list, never several.</summary>
/// <param name="IncludesCitation">A linked citation agrees with it (A8).</param>
/// <param name="IncludesArrest">A linked arrest agrees with it (A8), and the questions about the arrest are asked.</param>
public sealed record StopResult(string Code, string Label, bool IncludesCitation, bool IncludesArrest);

/// <summary>
/// What a state's stop data asks and the answers it takes (roadmap 1.17, amendments A2 and A3 of 20 December 2026): fixed
/// sets, in the words the state tabulates them by, not an agency's to rename, reorder or switch off. A state without a set
/// asks no stop data (<see cref="For"/> is null), and no other state's words are shown in it.
/// </summary>
public sealed class StopDataCodes
{
    private StopDataCodes() { }

    /// <summary>The kind of road or place the stop was made on; its address is the contact's place.</summary>
    public required IReadOnlyList<StopDataCode> PlaceKinds { get; init; }

    public required IReadOnlyList<StopDataCode> RacesOrEthnicities { get; init; }

    /// <summary>Whether the driver stated their race or ethnicity, or the officer determined it.</summary>
    public required IReadOnlyList<StopDataCode> RaceOrEthnicitySources { get; init; }

    public required IReadOnlyList<StopDataCode> Genders { get; init; }

    /// <summary>Why the vehicle was stopped.</summary>
    public required IReadOnlyList<StopDataCode> Reasons { get; init; }

    public required IReadOnlyList<StopSearchReason> SearchReasons { get; init; }

    /// <summary>The main kind of contraband or other evidence found: one, so that the kinds add up to the stops with a find.</summary>
    public required IReadOnlyList<StopDataCode> ContrabandKinds { get; init; }

    public required IReadOnlyList<StopResult> Results { get; init; }

    public required IReadOnlyList<StopDataCode> ArrestBases { get; init; }

    /// <summary>Who had a bodily injury from the force used.</summary>
    public required IReadOnlyList<StopDataCode> Injuries { get; init; }

    /// <summary>What the form's help says of a stop the results have no row for.</summary>
    public required string ResultHelp { get; init; }

    /// <summary>The set of <paramref name="state"/>, or null where the state asks no stop data.</summary>
    public static StopDataCodes? For(StateProfile state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.IsTexas ? Texas : null;
    }

    /// <summary>
    /// Texas: the questions of the Texas Commission on Law Enforcement's racial profiling report (read on 20 and 22 December
    /// 2026), with the race or ethnicity list of Code of Criminal Procedure art. 2B.0051. TCOLE may change its questions when it
    /// opens the window for a year's report, on 1 January.
    /// </summary>
    private static readonly StopDataCodes Texas = new()
    {
        PlaceKinds =
        [
            new("CityStreet", "City street"),
            new("UsHighway", "US highway"),
            new("StateHighway", "State highway"),
            new("CountyRoad", "County road"),
            new("PrivatePropertyOrOther", "Private property or other"),
        ],
        RacesOrEthnicities =
        [
            new("AlaskaNativeOrAmericanIndian", "Alaska Native or American Indian"),
            new("AsianOrPacificIslander", "Asian or Pacific Islander"),
            new("Black", "Black"),
            new("White", "White"),
            new("HispanicOrLatino", "Hispanic or Latino"),
        ],
        RaceOrEthnicitySources =
        [
            new("Stated", "Stated by the driver"),
            new("Determined", "Determined by the officer"),
        ],
        Genders = [new("Female", "Female"), new("Male", "Male")],
        Reasons =
        [
            new("ViolationOfLaw", "Violation of law"),
            new("PreExistingKnowledge", "Pre-existing knowledge"),
            new("MovingTrafficViolation", "Moving traffic violation"),
            new("VehicleTrafficViolation", "Vehicle traffic violation"),
        ],
        SearchReasons =
        [
            new("Consent", "Consent", IsConsent: true),
            new("Contraband", "Contraband or other evidence in plain view"),
            new("ProbableCause", "Probable cause", NeedsTypedBasis: true),
            new("Inventory", "Inventory"),
            new("IncidentToArrest", "Incident to arrest"),
        ],
        ContrabandKinds =
        [
            new("Drugs", "Drugs"),
            new("Weapons", "Weapons"),
            new("Currency", "Currency"),
            new("Alcohol", "Alcohol"),
            new("StolenProperty", "Stolen property"),
            new("Other", "Other"),
        ],
        Results =
        [
            new("VerbalWarning", "Verbal warning", IncludesCitation: false, IncludesArrest: false),
            new("WrittenWarning", "Written warning", IncludesCitation: false, IncludesArrest: false),
            new("Citation", "Citation", IncludesCitation: true, IncludesArrest: false),
            new("WrittenWarningAndArrest", "Written warning and arrest", IncludesCitation: false, IncludesArrest: true),
            new("CitationAndArrest", "Citation and arrest", IncludesCitation: true, IncludesArrest: true),
            new("Arrest", "Arrest", IncludesCitation: false, IncludesArrest: true),
        ],
        ArrestBases =
        [
            new("PenalCode", "Violation of the Penal Code"),
            new("TrafficLaw", "Violation of a traffic law"),
            new("CityOrdinance", "Violation of a city ordinance"),
            new("OutstandingWarrant", "Outstanding warrant"),
        ],
        Injuries = [new("Suspect", "Suspect"), new("Officer", "Officer"), new("Both", "Both")],
        ResultHelp = "Record a stop that ended with nothing said as a verbal warning. Ask your agency's TCOLE field service agent if you are unsure.",
    };

    private static readonly IReadOnlyList<StopDataCodes> All = [Texas];

    /// <summary>
    /// The result a stored code stands for, whatever the state: the links it agrees with and the review it needs do not change
    /// with an agency's state. Null for no answer.
    /// </summary>
    public static StopResult? FindResult(string? code) => All.SelectMany(s => s.Results).FirstOrDefault(r => r.Code == code);

    /// <summary>The words for a code of this set, or null for one that is not in it.</summary>
    public static string? Label(IReadOnlyList<StopDataCode> list, string? code) => list.FirstOrDefault(c => c.Code == code)?.Label;

    public StopSearchReason? SearchReason(string? code) => SearchReasons.FirstOrDefault(r => r.Code == code);

    public StopResult? Result(string? code) => Results.FirstOrDefault(r => r.Code == code);
}
