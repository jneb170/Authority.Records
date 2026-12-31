namespace Modules.Records.Domain.Common;

/// <summary>
/// The articles that have an agency enter a missing person's name in the state and national files soon after it receives the report
/// (roadmap 4.13, entry by type, "The four that are no crime"). They are a reminder on the entry page and nothing more (ruled 27 December
/// 2026): the entry is made in the state system, outside this product, which neither makes it nor knows whether it was made.
/// </summary>
/// <param name="ChildArticle">The article for a person younger than <paramref name="AdultAge"/> on the day the report was received.</param>
/// <param name="AdultArticle">The article for anybody of that age or older.</param>
/// <param name="WithinHours">How many hours after the report is received the law names; it has the entry made immediately, and no later.</param>
/// <param name="ChildAlso">What else the law asks within the same hours for a child, one sentence each with its article.</param>
/// <param name="AdultAlso">The same for anybody of <paramref name="AdultAge"/> or older.</param>
public sealed record MissingPersonEntryLaw(
    string ChildArticle, string AdultArticle, int AdultAge, int WithinHours,
    IReadOnlyList<string> ChildAlso, IReadOnlyList<string> AdultAlso)
{
    /// <summary>
    /// Read on 31 December 2026: art. 63.00905(a)(2) and 63.009(a)(3), "immediately, but not later than two hours after receiving the
    /// report", where the person meets the national file's criteria; art. 63.001(1-a), a child is under 18, also one who left without the custodian's
    /// consent and does not mean to return (63.001(3)(B)). Within the same two hours: 63.00905(a)(3) for a child, with no word of criteria; for a child
    /// at high risk, the notice the rules under art. 63.0091(b) must require; and 63.009(a)(3)'s report to Safe Return "if applicable".
    /// </summary>
    public static readonly MissingPersonEntryLaw Texas = new(
        "Code of Criminal Procedure art. 63.00905(a)", "Code of Criminal Procedure art. 63.009(a)", AdultAge: 18, WithinHours: 2,
        ChildAlso:
        [
            "Enter the information into the Texas Law Enforcement Telecommunications System (TLETS) and with the National Center for Missing and " +
            "Exploited Children (art. 63.00905(a)(3)).",
            "For a child at high risk, also notify every law enforcement agency within 100 miles, in other states too (art. 63.0091(b)).",
        ],
        AdultAlso:
        [
            "Report the name to the Alzheimer’s Association Safe Return emergency response center, if applicable (art. 63.009(a)(3)).",
        ]);
}
