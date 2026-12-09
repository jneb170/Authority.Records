namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// What a rule or a writer refusal is about, by segment: the names <see cref="NibrsRule.Segment"/> files the check's rules
/// under, and <see cref="Report"/> for a refusal about the report or the file as a whole (roadmap 1.15; owner's answer on
/// #644, question 3). A reader is told of a finding or a held report's reason by what it is about: one about an arrestee
/// (<see cref="Arrestee"/>, <see cref="GroupB"/>) only if they may open every arrest and citation behind the report, one
/// about property (<see cref="Property"/>, Texas Segment 8's drug part included) only if they may read property.
/// </summary>
public static class NibrsSegments
{
    public const string Administrative = "Administrative";
    public const string Offense = "Offense";
    public const string Property = "Property";
    public const string Victim = "Victim";
    public const string Offender = "Offender";
    public const string Arrestee = "Arrestee";
    public const string GroupB = "Group B";

    /// <summary>The incident's segments together (error 075: an offense, a victim and an offender).</summary>
    public const string Incident = "Incident";

    /// <summary>Texas DPS Segment 8's family violence indicator, and its header.</summary>
    public const string FamilyViolence = "Family violence";

    /// <summary>Texas DPS Segment 9, but for its arrest numbers (<see cref="Arrestee"/>).</summary>
    public const string SexualAssault = "Sexual assault";

    /// <summary>The report or the file as a whole: its version, its place in the file, the zero report, the format.</summary>
    public const string Report = "Report";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        Administrative, Offense, Property, Victim, Offender, Arrestee, GroupB, Incident, FamilyViolence, SexualAssault, Report,
    };

    /// <summary>
    /// The rules the writers give (<c>NibrsWriteRefusal.Rule</c>) that the check's catalogue does not list, by the segment
    /// they are about; a held rule is told to a reader by it as a held reason is (<c>NibrsHeldDetail</c>). A new writer rule
    /// the catalogue does not list goes here (<c>WriteRefusalSegmentTests</c> compares each refusal's rule with it).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> WriterRules = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["028"] = Report, ["029"] = Report,
        ["152"] = Administrative, ["170"] = Administrative, ["197"] = Administrative,
        ["615"] = Arrestee, ["T-943"] = Arrestee,
        ["715"] = GroupB, ["797"] = GroupB,
        ["T-840"] = Property,
        ["T-932"] = SexualAssault, ["T-935"] = SexualAssault,
    };

    /// <summary>The segment a rule is about: where the check's catalogue files it, else <see cref="WriterRules"/>; null when neither knows it.</summary>
    public static string? OfRule(string rule) =>
        NibrsRules.All.FirstOrDefault(r => r.Number == rule)?.Segment ?? WriterRules.GetValueOrDefault(rule);

    /// <summary>Whether a finding or refusal filed under <paramref name="segment"/> is about an arrestee (Level 6, or a Group B report's Level 7).</summary>
    public static bool IsAboutArrestee(string? segment) => segment is Arrestee or GroupB;

    /// <summary>Whether a finding or refusal filed under <paramref name="segment"/> is about property (Level 3, Texas Segment 8's drug part).</summary>
    public static bool IsAboutProperty(string? segment) => segment is Property;

    /// <summary>
    /// The segment a line of a level is about, unless its field says otherwise (<c>NibrsField.Segment</c>): Texas Segment 8
    /// is the family violence indicator's but for its drug part, and Segment 9 the sexual assault's but for its arrest numbers.
    /// </summary>
    public static string OfLevel(char level) => level switch
    {
        '0' => Report,
        '1' => Administrative,
        '2' => Offense,
        '3' => Property,
        '4' => Victim,
        '5' => Offender,
        '6' => Arrestee,
        '7' => GroupB,
        '8' => FamilyViolence,
        '9' => SexualAssault,
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "No NIBRS segment has this level."),
    };

    /// <summary>The name itself, when it is one of <see cref="All"/>; anything else throws.</summary>
    public static string Require(string segment) =>
        All.Contains(segment) ? segment : throw new ArgumentException($"Not a NIBRS segment: {segment}.", nameof(segment));
}
