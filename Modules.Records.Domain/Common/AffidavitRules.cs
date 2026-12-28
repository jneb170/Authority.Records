namespace Modules.Records.Domain.Common;

/// <summary>How an affidavit ends: with an oath before somebody else, or with the affiant's own declaration.</summary>
public static class AffidavitForms
{
    /// <summary>"Sworn to and subscribed before me": a second person gives the oath and signs. Every state's default.</summary>
    public const string Oath = "Oath";

    /// <summary>An unsworn declaration under penalty of perjury, where the state's law has one and the agency chose it.</summary>
    public const string Declaration = "Declaration";

    public const int MaxLength = 20;

    public static readonly IReadOnlyList<string> All = [Oath, Declaration];

    public static bool IsKnown(string? form) => form is not null && All.Contains(form);
}

/// <summary>How an affidavit was signed. Paper is the only way until signing on a screen is built (post-MVP item 12, PR 3).</summary>
public static class AffidavitSignings
{
    public const string Paper = "Paper";

    public const int MaxLength = 20;

    public static readonly IReadOnlyList<string> All = [Paper];
}

/// <summary>
/// What the law of an agency's state gives the affidavit written after an arrest (post-MVP item 12, PR 2): its title, the words it
/// ends with, who may give the oath, and the offenses for which the magistrate is handed more. One member of
/// <see cref="StateProfile"/> (<see cref="StateProfile.Affidavit"/>), so no page, print or check asks whether the agency is in Texas.
/// An agency outside Texas gets a neutral title, an oath line, no citation, no declaration form and no list of titles.
/// </summary>
/// <param name="Title">The document's title on the screen and the print.</param>
/// <param name="StatementHeading">The line before the statement, in the affiant's voice.</param>
/// <param name="OathLine">What the person giving the oath signs under; the date is written by hand.</param>
/// <param name="OathGiverTitles">The titles offered for the person who gave the oath; a title can also be typed. Empty where none is on file.</param>
/// <param name="OathLaw">The law that says who may give the oath, shown beside the titles; null where none is on file.</param>
/// <param name="DeclarationLaw">The law that lets a declaration stand in for an affidavit; null where the state has no such form here.</param>
/// <param name="ProtectiveOrderSections">
/// The penal law sections for which the affiant gives the magistrate what an emergency protective order needs, beside any offense
/// involving family violence. Empty where the state has no such rule on file.
/// </param>
/// <param name="ProtectiveOrderReminder">What the list of missing things says for those offenses; null where there is no rule.</param>
/// <param name="JuvenileNote">Why no affidavit is written here on a juvenile's arrest.</param>
public sealed record AffidavitRules(
    string Title,
    string StatementHeading,
    string OathLine,
    IReadOnlyList<string> OathGiverTitles,
    string? OathLaw,
    string? DeclarationLaw,
    IReadOnlyList<string> ProtectiveOrderSections,
    string? ProtectiveOrderReminder,
    string JuvenileNote)
{
    /// <summary>True where an agency may choose the declaration (<see cref="AffidavitForms.Declaration"/>).</summary>
    public bool HasDeclarationForm => DeclarationLaw is not null;

    /// <summary>
    /// The declaration's closing words, for an employee of a political subdivision, with the declarant's name and agency filled in and
    /// the county and date left blank to write by hand.
    /// </summary>
    public string DeclarationText(string declarantName, string agencyName) =>
        $"My name is {declarantName}, and I am an employee of the following governmental agency: {agencyName}. I am executing this " +
        "declaration as part of my assigned duties and responsibilities. I declare under penalty of perjury that the foregoing is true and correct.";

    /// <summary>The line after <see cref="DeclarationText"/>, completed by hand.</summary>
    public const string DeclarationExecutedLine =
        "Executed in ____________________ County, State of ____________________, on the ______ day of ____________________, ________.";

    /// <summary>True when <paramref name="statuteSection"/> ("22.011", "42.072(b)") is one of <see cref="ProtectiveOrderSections"/>.</summary>
    public bool IsProtectiveOrderSection(string? statuteSection)
    {
        if (string.IsNullOrWhiteSpace(statuteSection))
            return false;
        var section = statuteSection.Trim();
        return ProtectiveOrderSections.Any(s => section.Equals(s, StringComparison.OrdinalIgnoreCase)
            || (section.StartsWith(s, StringComparison.OrdinalIgnoreCase) && !char.IsAsciiDigit(section[s.Length])));
    }

    /// <summary>
    /// Texas. The oath: Government Code 602.002 (a magistrate or judge, a notary, and under (18) a peace officer engaged in the officer's
    /// duties when the oath relates to them). The declaration: Civil Practice and Remedies Code 132.001(a), (c) and (f). The emergency
    /// protective order: Code of Criminal Procedure arts. 15.052 and 17.292(a), which lists these Penal Code sections beside family violence.
    /// </summary>
    public static AffidavitRules Texas { get; } = new(
        Title: "Probable cause affidavit",
        StatementHeading: "I, the undersigned affiant, a peace officer, have good reason to believe and do believe that the person named above committed the offense or offenses listed, based on the following facts:",
        OathLine: "Sworn to and subscribed before me on",
        OathGiverTitles: ["Magistrate", "Judge", "Justice of the Peace", "Notary Public", "Peace Officer"],
        OathLaw: "Texas Government Code sec. 602.002",
        DeclarationLaw: "Texas Civil Practice and Remedies Code sec. 132.001",
        ProtectiveOrderSections: ["20A.02", "20A.03", "22.011", "22.012", "22.021", "42.072"],
        ProtectiveOrderReminder: "Give the magistrate the information for an emergency protective order (art. 15.052).",
        JuvenileNote: "A child's detention follows the Family Code, and this affidavit cites the Code of Criminal Procedure, so none is written here on a juvenile's arrest.");

    /// <summary>Any other state, and an agency whose state could not be read: nothing of Texas.</summary>
    public static AffidavitRules Neutral { get; } = new(
        Title: "Affidavit in support of arrest",
        StatementHeading: "I, the undersigned affiant, have good reason to believe and do believe that the person named above committed the offense or offenses listed, based on the following facts:",
        OathLine: "Sworn to and subscribed before me on",
        OathGiverTitles: [],
        OathLaw: null,
        DeclarationLaw: null,
        ProtectiveOrderSections: [],
        ProtectiveOrderReminder: null,
        JuvenileNote: "A juvenile's detention follows its own law, so no affidavit is written here on a juvenile's arrest.");
}
