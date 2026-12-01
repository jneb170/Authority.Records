namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The FBI's conventional categories of NIBRS Group A offenses, fixed in code (roadmap 1.21, D5): what every report,
/// tile and public table means by "violent crime" and "property crime". Agencies group offenses their own way with
/// saved code lists in the report builder, never by changing these.
/// </summary>
public static class NibrsOffenseGroups
{
    public const string Violent = "Violent";
    public const string Property = "Property";
    public const string Other = "Other";

    /// <summary>The longest category value.</summary>
    public const int MaxLength = 10;

    /// <summary>
    /// Violent crime: murder and nonnegligent manslaughter, rape, sodomy, sexual assault with an object, robbery and
    /// aggravated assault. Justifiable homicide (09C) is never one: it is not a crime.
    /// </summary>
    public static readonly IReadOnlySet<string> ViolentCrime = new HashSet<string>(StringComparer.Ordinal)
    {
        "09A", "11A", "11B", "11C", "120", "13A",
    };

    /// <summary>Property crime: burglary, larceny-theft (23A to 23H), motor vehicle theft, and arson, which is in.</summary>
    public static readonly IReadOnlySet<string> PropertyCrime = new HashSet<string>(StringComparer.Ordinal)
    {
        "220", "23A", "23B", "23C", "23D", "23E", "23F", "23G", "23H", "240", "200",
    };

    /// <summary>
    /// The relationships of a victim to an offender that make an offense family violence outside Texas, after the FBI's
    /// domestic violence definition: the NIBRS family values and a current or former intimate partner. BE (babysittee)
    /// is not one.
    /// </summary>
    public static readonly IReadOnlySet<string> FamilyRelationships = new HashSet<string>(StringComparer.Ordinal)
    {
        "SE", "CS", "PA", "SB", "CH", "GP", "GC", "IL", "SP", "SC", "SS", "OF", "BG", "XS", "XR",
    };

    /// <summary>The category of an offense code: <see cref="Violent"/>, <see cref="Property"/> or <see cref="Other"/>.</summary>
    public static string CategoryOf(string offenseCode) =>
        ViolentCrime.Contains(offenseCode) ? Violent
        : PropertyCrime.Contains(offenseCode) ? Property
        : Other;

    /// <summary>The offense's crime-against value ("Person", "Property", "Society", "Not a Crime"), or null for an unknown code.</summary>
    public static string? CrimeAgainstOf(string offenseCode) => NibrsOffenses.Find(offenseCode)?.CrimeAgainst;

    /// <summary>A crime against a person, or robbery: the offenses family violence is decided for (D5).</summary>
    public static bool IsPersonCrimeOrRobbery(string offenseCode) =>
        offenseCode == "120" || CrimeAgainstOf(offenseCode) == "Person";

    /// <summary>
    /// Family violence outside Texas (D5): an incident with a crime against a person, or a robbery, where a victim's
    /// relationship to an offender is a family or intimate-partner value. Texas agencies use the addendum's indicator
    /// (<see cref="TexasFamilyViolence"/>) instead.
    /// </summary>
    public static bool IsFamilyViolence(IEnumerable<string> offenseCodes, IEnumerable<string> relationshipCodes) =>
        offenseCodes.Any(IsPersonCrimeOrRobbery) && relationshipCodes.Any(FamilyRelationships.Contains);
}
