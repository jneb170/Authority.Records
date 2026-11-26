namespace Modules.Records.Domain.Common;

/// <summary>
/// How the agency's work on a case ended (or why it stopped). Stable codes with display labels.
/// <para>
/// A disposition is not a NIBRS clearance, with one exception. Clearance is per incident and has
/// FBI conditions: "Cleared by arrest" records the agency's view, while the incident is cleared by
/// arrest for NIBRS through its arrestee segments; "Prosecution declined" clears nothing. Only
/// <see cref="ClearedExceptionally"/> reports a clearance: it carries a DE 4 reason (A to E) and a
/// DE 5 date, and closing the case with it clears the incident exceptionally (roadmap 1.2).
/// </para>
/// </summary>
public static class CaseDispositions
{
    // ---- Suspension reasons (case can be reopened) ----
    public const string LeadsExhausted      = "LeadsExhausted";
    public const string SuspectUnidentified = "SuspectUnidentified";
    public const string VictimUncooperative = "VictimUncooperative";
    public const string VictimUnreachable   = "VictimUnreachable";

    // ---- Closing dispositions ----
    public const string ClearedByArrest        = "ClearedByArrest";
    public const string ClearedExceptionally   = "ClearedExceptionally";
    public const string Unfounded              = "Unfounded";
    public const string ProsecutionDeclined    = "ProsecutionDeclined";
    public const string ReferredToOtherAgency  = "ReferredToOtherAgency";
    public const string NonCriminal            = "NonCriminal";
    public const string HandledByPatrol        = "HandledByPatrol";
    public const string ClosedAtIntake         = "ClosedAtIntake";

    public static readonly IReadOnlyList<(string Code, string Label)> Suspension =
    [
        (LeadsExhausted,      "Leads exhausted"),
        (SuspectUnidentified, "Suspect unidentified"),
        (VictimUncooperative, "Victim uncooperative"),
        (VictimUnreachable,   "Victim cannot be reached"),
    ];

    public static readonly IReadOnlyList<(string Code, string Label)> Closing =
    [
        (ClearedByArrest,       "Cleared by arrest"),
        (ClearedExceptionally,  "Cleared by exceptional means"),
        (Unfounded,             "Unfounded"),
        (ProsecutionDeclined,   "Prosecution declined"),
        (ReferredToOtherAgency, "Referred to another agency"),
        (NonCriminal,           "Non-criminal or civil matter"),
        (HandledByPatrol,       "Handled by patrol, no follow-up needed"),
        (ClosedAtIntake,        "Closed at intake, not assigned"),
    ];

    public static bool IsSuspensionReason(string? code) => Suspension.Any(x => x.Code == code);

    public static bool IsClosingDisposition(string? code) => Closing.Any(x => x.Code == code);

    public static string Label(string? code)
        => Suspension.Concat(Closing).FirstOrDefault(x => x.Code == code).Label ?? code ?? string.Empty;
}
