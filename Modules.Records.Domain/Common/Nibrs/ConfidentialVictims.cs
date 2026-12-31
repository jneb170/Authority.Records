namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// Whose name the law keeps from the public whether or not they asked for it: a victim of a sexual offense, stalking, trafficking or family violence
/// (roadmap 1.20 PR 7c-2, on a paper for a person who is not a criminal justice agency). Told by the offense's NIBRS code and never by a statute, so it is the
/// same in every state. An offense that can be one of them and does not say so counts as one: a victim is then "Victim", which tells nobody anything, where the
/// other mistake cannot be taken back.
/// </summary>
public static class ConfidentialVictims
{
    /// <summary>
    /// Offenses that are none of the four by themselves. Every other code keeps the victim's name, one that nobody knows among them: the sexual offenses
    /// (11A to 11D, 36A, 36B, 360, 370) and what is reported with them (40A to 40C), kidnapping (100), intimidation (13C, which stalking is reported
    /// under), extortion (210, a threat to publish a picture), trafficking (64A, 64B) and smuggling (30C), nonviolent family offenses (90F), disorderly conduct (90C), which
    /// indecent exposure is reported under, and "all other offenses" (90Z), which holds the violation of a protective order and whatever a state has that the FBI has no name
    /// for.
    /// </summary>
    private static readonly HashSet<string> Ordinary = new(StringComparer.OrdinalIgnoreCase)
    {
        "101", "103", "200", "220", "23A", "23B", "23C", "23D", "23E", "23F", "23G", "23H", "240", "250", "26A", "26B", "26C", "26D", "26E", "26F", "26G",
        "26H", "270", "280", "290", "30A", "30B", "30D", "35A", "35B", "39A", "39B", "39C", "39D", "49A", "49B", "49C", "510", "520", "521", "522", "526", "58A",
        "58B", "61A", "61B", "620", "720", "90B", "90D", "90G", "90J", "90K", "90L", "90M",
    };

    /// <summary>Offenses that hold too much for their code to say what happened: they can be one of the four, and mostly are none.</summary>
    private static readonly HashSet<string> HoldsAnything = new(StringComparer.OrdinalIgnoreCase) { "90C", "90Z" };

    /// <summary>Violence that is family violence or not, by who they were to each other: killings, robbery and the two assaults.</summary>
    private static readonly HashSet<string> BetweenAnybody = new(StringComparer.OrdinalIgnoreCase) { "09A", "09B", "09C", "120", "13A", "13B" };

    /// <summary>
    /// Relationships that are neither family nor household nor dating, wherever the line is drawn. What is left says nothing ("otherwise known", "unknown", a
    /// victim who was an offender too) or is on the line (a cohabitant, a partner's child).
    /// </summary>
    private static readonly HashSet<string> Strangers = new(StringComparer.OrdinalIgnoreCase) { "ST", "AQ", "FR", "NE", "EE", "ER" };

    /// <param name="offenseCodes">The NIBRS code of every offense and charge of the matter, an empty one for each that has none.</param>
    /// <param name="familyViolence">Whether the matter is family violence (<see cref="IsFamilyViolence"/>); null while nobody can say.</param>
    public static bool AreConcealed(IReadOnlyCollection<string> offenseCodes, bool? familyViolence) =>
        familyViolence == true
        || offenseCodes.Count == 0
        || offenseCodes.Any(code => !Ordinary.Contains(code) && !(familyViolence == false && BetweenAnybody.Contains(code)));

    /// <summary>
    /// Whether one of the codes says so by itself, which a missing code, one that nobody knows, disorderly conduct and "all other offenses" do not: what a citation on a report
    /// says of the report's victims. Most of them are for the traffic, and have no code.
    /// </summary>
    public static bool SaySo(IReadOnlyCollection<string> offenseCodes, bool? familyViolence) =>
        familyViolence == true || offenseCodes.Any(code => NibrsOffenses.IsKnown(code) && !HoldsAnything.Contains(code) && AreConcealed([code], familyViolence));

    /// <summary>
    /// What a report says of it: yes where its officer said so or left it open, or where a victim was, or can have been, family to an offender; no where the
    /// officer said no and nothing else on the report says otherwise, or where every victim of violence was somebody who is none; else nothing.
    /// </summary>
    /// <param name="answer">The report's own family violence section (<see cref="FamilyViolenceAnswers"/>).</param>
    /// <param name="indicator">What the officer set in the state's addendum, where there is one.</param>
    /// <param name="relationships">For each victim who is a person, what they were to the offenders.</param>
    public static bool? IsFamilyViolence(string? answer, bool? indicator, IReadOnlyCollection<IReadOnlyCollection<string>> relationships)
    {
        var known = relationships.SelectMany(r => r).ToList();
        if (FamilyViolenceAnswers.Concerns(answer) || indicator == true
            || known.Any(r => NibrsOffenseGroups.FamilyRelationships.Contains(r) || TexasNibrsCodes.FamilyRelationships.Contains(r)))
            return true;
        if (answer == FamilyViolenceAnswers.No || indicator == false)
            return false;
        return relationships.Count > 0 && relationships.All(r => r.Count > 0 && r.All(Strangers.Contains)) ? false : null;
    }

    /// <summary>
    /// A report's word and that of the charges on its arrests and citations, together: one yes is enough, a report's no stands for charges that nobody answered
    /// for, and without a report every charge has to say no.
    /// </summary>
    /// <param name="hasReport">Whether there is a report at all: without one <paramref name="report"/> says nothing.</param>
    /// <param name="charges">What is said of each charge: marked as family violence, marked as none, or neither.</param>
    public static bool? Together(bool hasReport, bool? report, IReadOnlyCollection<bool?> charges) =>
        report == true || charges.Contains(true) ? true
        : hasReport ? report
        : charges.Count > 0 && charges.All(c => c == false) ? false
        : null;
}
