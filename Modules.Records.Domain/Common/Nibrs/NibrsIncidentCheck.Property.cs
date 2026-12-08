namespace Modules.Records.Domain.Common.Nibrs;

/// <summary>
/// The Property Segment's offense tables (roadmap 1.10N). The derivation of the segments
/// (<see cref="NibrsPropertySegments"/>) and the entry screens (<see cref="NibrsOffenseFields"/>) read them; the property
/// rules that use them (074 to 084, 301 to 392) are added with 1.10N PR 4.
/// </summary>
public static partial class NibrsIncidentCheck
{
    /// <summary>
    /// The offenses that need property (errors 074, 076 and 077): the crimes against property, 100 Kidnapping/Abduction,
    /// the drug offenses (35A, 35B) and the gambling offenses (39A to 39D). The federal and tribal codes on the FBI's lists
    /// are left out, as everywhere in the check. 076's printed list leaves out the crimes against property (the skill's
    /// VERIFY); it is read as 074's list (specification 1.10N, Risks 1).
    /// </summary>
    internal static readonly IReadOnlySet<string> PropertyOffenses = new HashSet<string>(
    [
        "120", "200", "210", "220", "23A", "23B", "23C", "23D", "23E", "23F", "23G", "23H", "240", "250",
        "26A", "26B", "26C", "26D", "26E", "26F", "26G", "270", "280", "290", "510",
        "100", "35A", "35B", "39A", "39B", "39C", "39D",
    ], StringComparer.Ordinal);

    /// <summary>
    /// The offenses error 081 allows 1 = None for when completed. Every offense in <see cref="PropertyOffenses"/> allows
    /// None when attempted (the 081 table in the skill's <c>data-elements-1-22.md</c>). 081's printed None list leaves out
    /// 23H All Other Larceny, though its Unknown list has 23H attempted and 077 asks None or Unknown of every attempted
    /// property offense; that is read as a printing omission, so an attempted 23H takes None (specification 1.10N, Risks 1,
    /// a question for DPS).
    /// </summary>
    internal static readonly IReadOnlySet<string> CompletedNoneOffenses =
        new HashSet<string>(["100", "220", "280", "35A", "35B", "510"], StringComparer.Ordinal);

    /// <summary>
    /// The offenses error 081 allows 8 = Unknown for when completed. Every offense in <see cref="PropertyOffenses"/> allows
    /// Unknown when attempted.
    /// </summary>
    internal static readonly IReadOnlySet<string> CompletedUnknownOffenses =
        new HashSet<string>(["100", "220", "510"], StringComparer.Ordinal);

    /// <summary>
    /// DE 7 as the property rules read it: C = Completed, or U = Unfounded, which the FBI's property tables do not list
    /// and which counts as completed until the state program says otherwise (specification 1.10N, D21; owner decision 3).
    /// </summary>
    internal static bool CountsAsCompleted(string? attemptedCompleted) => attemptedCompleted is "C" or "U";

    /// <summary>DE 7 A = Attempted.</summary>
    internal static bool IsAttempted(string? attemptedCompleted) => attemptedCompleted == "A";
}
