namespace Modules.Records.Domain.Common;

/// <summary>
/// Codes for sending a case to the prosecutor (a <see cref="Entities.CaseFiling"/>): where a filing
/// stands, the defendant's custody when it was filed, how it was delivered, why a prosecutor
/// declined it and how each item on the agency's packet checklist was answered. Stable codes with
/// display labels; the codes are stored.
/// <para>
/// Filing is not clearance. A prosecutor accepting a case reports nothing to the state, and a
/// decline for insufficient evidence is not an exceptional clearance.
/// </para>
/// </summary>
public static class CaseFilings
{
    // ---- Filing status ----

    /// <summary>Being put together. Can be changed or discarded; nothing has gone to the prosecutor.</summary>
    public const string Draft = "Draft";

    /// <summary>Sent to the prosecutor, waiting for the charging decision.</summary>
    public const string Filed = "Filed";

    /// <summary>Sent back for more work. Final for this filing: the case is refiled as a new filing.</summary>
    public const string Returned = "Returned";

    /// <summary>The prosecutor took the case. The investigator stays the contact through trial.</summary>
    public const string Accepted = "Accepted";

    /// <summary>The prosecutor will not charge, with a coded reason.</summary>
    public const string Declined = "Declined";

    /// <summary>A draft that was never filed. Kept, so nothing on a case is removed.</summary>
    public const string Discarded = "Discarded";

    public static readonly IReadOnlyList<(string Code, string Label)> Statuses =
    [
        (Draft,     "Draft"),
        (Filed,     "Filed, awaiting decision"),
        (Returned,  "Returned for more work"),
        (Accepted,  "Accepted"),
        (Declined,  "Declined"),
        (Discarded, "Discarded draft"),
    ];

    /// <summary>A prosecutor's answer to a filing.</summary>
    public static readonly IReadOnlyList<string> Decisions = [Accepted, Returned, Declined];

    public static bool IsDecision(string? code) => Decisions.Contains(code);

    public static string StatusLabel(string? code) => Label(Statuses, code);

    // ---- Custody status at filing ----

    public const string InCustody        = "InCustody";
    public const string OnBond           = "OnBond";
    public const string AtLargeWarrant   = "AtLargeWarrant";
    public const string AtLargeNoWarrant = "AtLargeNoWarrant";

    public static readonly IReadOnlyList<(string Code, string Label)> CustodyStatuses =
    [
        (InCustody,        "In custody"),
        (OnBond,           "Released on bond"),
        (AtLargeWarrant,   "At large, warrant issued"),
        (AtLargeNoWarrant, "At large, no warrant"),
    ];

    public static bool IsCustodyStatus(string? code) => CustodyStatuses.Any(x => x.Code == code);

    public static string CustodyLabel(string? code) => Label(CustodyStatuses, code);

    // ---- How the filing was delivered ----

    public const string Portal       = "Portal";
    public const string Email        = "Email";
    public const string HandDelivery = "HandDelivery";
    public const string OtherMethod  = "Other";

    public static readonly IReadOnlyList<(string Code, string Label)> Methods =
    [
        (Portal,       "Prosecutor's intake portal"),
        (Email,        "Email"),
        (HandDelivery, "Hand delivery"),
        (OtherMethod,  "Other"),
    ];

    public static bool IsMethod(string? code) => Methods.Any(x => x.Code == code);

    public static string MethodLabel(string? code) => Label(Methods, code);

    // ---- Why a prosecutor declined ----
    // Counts of declines by reason are one of the few direct quality measures an investigations
    // commander has, so the reason is a code, with the prosecutor's words in the note.

    public const string InsufficientEvidence = "InsufficientEvidence";
    public const string VictimDeclines       = "VictimDeclines";
    public const string WitnessUnavailable   = "WitnessUnavailable";
    public const string SearchOrSeizure      = "SearchOrSeizure";
    public const string StatementIssue       = "StatementIssue";
    public const string InterestOfJustice    = "InterestOfJustice";
    public const string OtherJurisdiction    = "OtherJurisdiction";
    public const string OtherReason          = "Other";

    public static readonly IReadOnlyList<(string Code, string Label)> DeclineReasons =
    [
        (InsufficientEvidence, "Insufficient evidence"),
        (VictimDeclines,       "Victim does not want to prosecute"),
        (WitnessUnavailable,   "Witness unavailable or uncooperative"),
        (SearchOrSeizure,      "Problem with a search or seizure"),
        (StatementIssue,       "Problem with a statement or identification"),
        (InterestOfJustice,    "In the interest of justice"),
        (OtherJurisdiction,    "Belongs to another jurisdiction or court"),
        (OtherReason,          "Other"),
    ];

    public static bool IsDeclineReason(string? code) => DeclineReasons.Any(x => x.Code == code);

    public static string DeclineReasonLabel(string? code) => Label(DeclineReasons, code);

    // ---- Packet checklist answers ----

    /// <summary>Not answered yet. Blocks filing where the agency's checklist mode is "Block".</summary>
    public const string ChecklistMissing = "Missing";

    /// <summary>Sent with the packet (attached outside the RMS, or part of it).</summary>
    public const string ChecklistIncluded = "Included";

    /// <summary>To follow, e.g. lab results. Prosecutors accept "pending" on some items.</summary>
    public const string ChecklistPending = "Pending";

    public const string ChecklistNotApplicable = "NotApplicable";

    public static readonly IReadOnlyList<(string Code, string Label)> ChecklistAnswers =
    [
        (ChecklistIncluded,      "Included"),
        (ChecklistPending,       "Pending, to follow"),
        (ChecklistNotApplicable, "Not applicable"),
        (ChecklistMissing,       "Not answered"),
    ];

    public static bool IsChecklistAnswer(string? code) => ChecklistAnswers.Any(x => x.Code == code);

    public static string ChecklistAnswerLabel(string? code) => Label(ChecklistAnswers, code);

    // ---- Disclosed items ----

    /// <summary>A narrative on the incident (the original report or a supplement), or on an arrest or a citation of it.</summary>
    public const string NarrativeItem = "Narrative";

    /// <summary>An activity-log entry on the case, struck ones included.</summary>
    public const string ActivityItem = "Activity";

    /// <summary>A file on the case, its incident, or an arrest, a citation or an item of it (roadmap 1.8, D26).</summary>
    public const string AttachmentItem = "Attachment";

    /// <summary>A booking photo of an arrest of the incident (the owner's ruling of 26 December 2026).</summary>
    public const string PhotoItem = "Photo";

    /// <summary>
    /// An arrest of the incident that the filing does not name, as its packet lists it: whose it is, when, where and for what. What is on it is disclosed
    /// under the types above; one with nothing on it is disclosed by this alone.
    /// </summary>
    public const string ArrestItem = "Arrest";

    /// <summary>A citation of the incident, the same.</summary>
    public const string CitationItem = "Citation";

    public static readonly IReadOnlyList<string> ItemTypes = [NarrativeItem, ActivityItem, AttachmentItem, PhotoItem, ArrestItem, CitationItem];

    private static string Label(IReadOnlyList<(string Code, string Label)> list, string? code)
        => list.FirstOrDefault(x => x.Code == code).Label ?? code ?? string.Empty;
}

/// <summary>
/// How the agency's packet checklist (<see cref="ConfigurationKeys.CaseFilingChecklistMode"/>)
/// treats an item nobody answered when a case is filed.
/// </summary>
public static class CaseFilingChecklistModes
{
    /// <summary>File anyway; the packet lists the item as not answered. The default.</summary>
    public const string Warn = "Warn";

    /// <summary>Every item has to be answered (included, pending or not applicable) before filing.</summary>
    public const string Block = "Block";

    public const string Default = Warn;

    public static readonly IReadOnlyList<string> All = [Warn, Block];

    public static bool Blocks(string? value) => string.Equals(value?.Trim(), Block, StringComparison.Ordinal);
}
