namespace Modules.Records.Domain.Common;

/// <summary>
/// What the letters to a court say by default (roadmap 1.20; specification 3.3, D10), by state. Each is worded from the statute text read on 2026-12-30
/// (tcss.legis.texas.gov: FA.58, CR.55A) and cites none: the order's own law is printed beside it. The person, the court and the cause number are printed
/// above the text, so none has a place to fill in. No legal adviser has read them; an agency words its own in the settings.
/// </summary>
public static class CourtOrderLetterTexts
{
    /// <summary>Family Code 58.259(a)(3)(B) with (b): sealed means that only the custodian of records has access.</summary>
    public const string TexasSealingVerified =
        "This agency has sealed the records in its possession that are subject to the order described above. They are stored so that only this agency's "
        + "custodian of records has access to them.";

    /// <summary>Family Code 58.259(e).</summary>
    public const string TexasNoRecords =
        "This agency has searched its records and holds no record related to the person named above that is subject to the order.";

    /// <summary>Family Code 58.259(d).</summary>
    public const string TexasCannotIdentify =
        "This agency is unable to comply with the order described above. The information in the order is incorrect or is not sufficient for this agency to "
        + "identify the records that are subject to it.";

    /// <summary>
    /// Art. 55A.353(1)(B). A record is obliterated only where returning it is impracticable. Written for an order all of whose records are, and for one that
    /// owes the letter of return beside it.
    /// </summary>
    public const string TexasObliteration =
        "The order described above covers records that could not practicably be returned to the court. This agency has obliterated every part of those records "
        + "that identifies the person who is the subject of the order.";

    /// <summary>
    /// Art. 55A.353(1)(A) and (2). It speaks of the records that were removed alone: the same order can have others that were obliterated, or that it lets the
    /// agency keep.
    /// </summary>
    public const string TexasReturnOfRecords =
        "This agency returns to the court, with this letter, the records and files that it removed under the order described above. It has deleted them, and "
        + "the index references to them, from its records system.";

    /// <summary>The state's text for a letter of <paramref name="kind"/>, or null where none is on file.</summary>
    internal static string? Default(StateProfile state, string kind) => !state.IsTexas ? null : kind switch
    {
        CourtOrders.SealingVerifiedLetter => TexasSealingVerified,
        CourtOrders.NoRecordsLetter => TexasNoRecords,
        CourtOrders.CannotIdentifyLetter => TexasCannotIdentify,
        CourtOrders.ObliterationLetter => TexasObliteration,
        CourtOrders.ReturnOfRecordsLetter => TexasReturnOfRecords,
        _ => null,
    };

    /// <summary>The state's law that asks for a letter of <paramref name="kind"/>, or null where none is on file.</summary>
    internal static string? Authority(StateProfile state, string kind) => !state.IsTexas ? null : kind switch
    {
        CourtOrders.SealingVerifiedLetter => "Family Code sec. 58.259(a)(3)(B)",
        CourtOrders.NoRecordsLetter => "Family Code sec. 58.259(e)",
        CourtOrders.CannotIdentifyLetter => "Family Code sec. 58.259(d)",
        CourtOrders.ObliterationLetter => "Code of Criminal Procedure art. 55A.353(1)(B)",
        CourtOrders.ReturnOfRecordsLetter => "Code of Criminal Procedure art. 55A.353(1)(A)",
        _ => null,
    };
}
