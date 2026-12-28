namespace Modules.Records.Domain.Common;

/// <summary>
/// The five race-or-ethnicity categories of a state whose law sets one combined list for the record of a traffic
/// citation (<see cref="StateProfile.CitationRaceOrEthnicityAuthority"/>: in Texas, Transportation Code sec. 543.202(a),
/// the same five as Code of Criminal Procedure art. 2B.0051).
/// </summary>
public enum RaceOrEthnicityCategory
{
    AlaskaNativeOrAmericanIndian,
    AsianOrPacificIslander,
    Black,
    White,
    HispanicOrLatino,
}

/// <summary>
/// How a citation's defendant falls into the state's combined list (<see cref="RaceOrEthnicityCategory"/>), worked out
/// from the two codes the record holds: NCIC's race (<see cref="PicklistTypes.Race"/>) and ethnicity
/// (<see cref="PicklistTypes.Ethnicity"/>). Hispanic or Latino ethnicity gives Hispanic or Latino whatever the race;
/// otherwise the race decides: Asian or Native Hawaiian or Other Pacific Islander gives Asian or Pacific Islander,
/// American Indian or Alaskan Native gives Alaska native or American Indian, and Black and White give themselves. An
/// unknown or unanswered race gives none, and so does an item an agency added to its race list, which the form prints
/// as the agency labelled it.
/// <para>
/// This describes the person as the record does. It is neither the race or ethnicity of a stop (what the driver stated
/// or the officer determined, roadmap 1.17) nor the NIBRS arrestee answers a citation in place of arrest reports to the
/// state (<c>Citation.NibrsRace</c>, <c>NibrsEthnicity</c>): those are separate answers, and none fills another.
/// </para>
/// </summary>
public static class CitationRaceOrEthnicity
{
    /// <summary>NCIC's ethnicity code for Hispanic or Latino (<see cref="PicklistTypes.Ethnicity"/>).</summary>
    public const string HispanicOrLatinoEthnicity = "H";

    /// <summary>NCIC's ethnicity code for not Hispanic or Latino.</summary>
    public const string NotHispanicOrLatinoEthnicity = "N";

    /// <summary>NCIC's race code for unknown (<see cref="PicklistTypes.Race"/>).</summary>
    public const string UnknownRace = "U";

    /// <summary>NCIC's race codes (<see cref="PicklistTypes.Race"/>); any other code is an item an agency added.</summary>
    public static readonly IReadOnlyList<string> NcicRaces = ["A", "B", "I", "P", "W", UnknownRace];

    /// <summary>The category the two codes give, or null when they give none (unknown, unanswered, an agency's own race).</summary>
    public static RaceOrEthnicityCategory? Category(string? raceCode, string? ethnicityCode)
    {
        if (ethnicityCode == HispanicOrLatinoEthnicity)
            return RaceOrEthnicityCategory.HispanicOrLatino;

        return raceCode switch
        {
            "A" or "P" => RaceOrEthnicityCategory.AsianOrPacificIslander,
            "I" => RaceOrEthnicityCategory.AlaskaNativeOrAmericanIndian,
            "B" => RaceOrEthnicityCategory.Black,
            "W" => RaceOrEthnicityCategory.White,
            _ => null,
        };
    }

    /// <summary>The race codes that give a category of their own (<see cref="Category"/>), for a database query.</summary>
    public static readonly IReadOnlyList<string> CategoryRaces = ["A", "P", "I", "B", "W"];

    /// <summary>
    /// Whether the race and ethnicity give one of the statute's categories (<see cref="Category"/> is not null): what the
    /// agency-chosen issue element <see cref="CitationIssueRequirements.DefendantRaceOrEthnicity"/> asks for. An agency's
    /// own race item does not meet it without Hispanic or Latino ethnicity, since it is none of the five.
    /// <c>CitationIssueReadiness</c> restates it for the database.
    /// </summary>
    public static bool GivesCategory(string? raceCode, string? ethnicityCode) => Category(raceCode, ethnicityCode) is not null;

    /// <summary>
    /// Whether the record states a race or an ethnicity at all: a race other than unknown (an agency's own item included)
    /// or Hispanic or Latino or not. What the issue element asks for in a state with no combined list, where no category
    /// is printed (<see cref="StateProfile.HasCitationRaceOrEthnicityList"/> false).
    /// </summary>
    public static bool IsStated(string? raceCode, string? ethnicityCode) =>
        (raceCode is not null && raceCode != UnknownRace) || ethnicityCode is HispanicOrLatinoEthnicity or NotHispanicOrLatinoEthnicity;

    /// <summary>Whether the race code is one of NCIC's, as opposed to an item an agency added to its race list.</summary>
    public static bool IsNcicRace(string? raceCode) => raceCode is not null && NcicRaces.Contains(raceCode);

    /// <summary>The category in the statute's words.</summary>
    public static string Label(RaceOrEthnicityCategory category) => category switch
    {
        RaceOrEthnicityCategory.AlaskaNativeOrAmericanIndian => "Alaska native or American Indian",
        RaceOrEthnicityCategory.AsianOrPacificIslander => "Asian or Pacific Islander",
        RaceOrEthnicityCategory.Black => "Black",
        RaceOrEthnicityCategory.White => "White",
        RaceOrEthnicityCategory.HispanicOrLatino => "Hispanic or Latino",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null),
    };

    /// <summary>
    /// The category as the citation form's RACE box prints it: the statute's words where they fit the box, a short form of
    /// them where they do not (the box holds about a short word, as the State master's does).
    /// </summary>
    public static string PrintedForm(RaceOrEthnicityCategory category) => category switch
    {
        RaceOrEthnicityCategory.AlaskaNativeOrAmericanIndian => "Am Ind/AK",
        RaceOrEthnicityCategory.AsianOrPacificIslander => "Asian/PI",
        RaceOrEthnicityCategory.Black => "Black",
        RaceOrEthnicityCategory.White => "White",
        RaceOrEthnicityCategory.HispanicOrLatino => "Hispanic",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, null),
    };
}
