using Modules.Records.Domain.Common;

namespace Modules.Records.UI.Helpers;

/// <summary>
/// What the classic case page's close dialog offers and how it sends it (roadmap 1.2 PR 7a), kept apart from the page so
/// it is tested. "Cleared by exceptional means" clears the incident in the same save, which needs incident.clear of
/// whoever closes in one step; a primary investigator without it asks for closure and a holder approves, whatever the
/// agency's approval setting. Anyone else without it is not offered the choice, as the server would refuse it.
/// </summary>
public static class CaseClosureChoices
{
    /// <param name="incidentHasLinkedArrest">Null for a reader who may not read arrests, who is not offered "Cleared by arrest".</param>
    /// <param name="canClear">The user holds incident.clear.</param>
    /// <param name="isPrimary">The user is the case's primary investigator, who may ask for closure.</param>
    /// <param name="incidentMayBeCleared">
    /// The incident's clearance may still change: false once it is voided, archived or deleted, when the server refuses
    /// the closure and the request alike (<c>Incident.EnsureClearanceMayChange</c>).
    /// </param>
    public static IReadOnlyList<(string Code, string Label)> For(
        bool? incidentHasLinkedArrest, bool canClear, bool isPrimary, bool incidentMayBeCleared = true) =>
        CaseDispositions.Closing.Where(d =>
            // "Closed at intake" is recorded by screening a case out, not chosen here.
            d.Code != CaseDispositions.ClosedAtIntake &&
            (d.Code != CaseDispositions.ClearedExceptionally || (incidentMayBeCleared && (canClear || isPrimary))) &&
            (d.Code != CaseDispositions.ClearedByArrest || incidentHasLinkedArrest == true)).ToList();

    /// <summary>
    /// The closure is sent as a request for approval: when the agency has the primary investigator ask
    /// (<paramref name="mustAsk"/>), and for "Cleared by exceptional means" by a user who may not clear the incident.
    /// </summary>
    public static bool AsksForApproval(bool mustAsk, string? disposition, bool canClear) =>
        mustAsk || (disposition == CaseDispositions.ClearedExceptionally && !canClear);

    /// <summary>
    /// A supervisor who stands apart from a waiting request, so may approve it: one who neither works the case nor
    /// asked, unless the agency allows self-approval (<c>Case.EnsureMayApprove</c>).
    /// </summary>
    public static bool StandsApart(bool isSupervisor, bool selfApproval, bool isPrimary, bool isRequester) =>
        isSupervisor && (selfApproval || (!isPrimary && !isRequester));

    /// <summary>
    /// Approving also needs incident.clear when the request clears the incident exceptionally, as the approval clears
    /// it (roadmap 1.2).
    /// </summary>
    public static bool MayApprove(bool standsApart, bool clearanceAsked, bool canClear) =>
        standsApart && (!clearanceAsked || canClear);

    /// <summary>
    /// Sending a waiting request back: any supervisor but the one who asked, who withdraws it instead
    /// (<c>Case.ReturnClosureRequest</c>). It needs neither the approval rule nor incident.clear.
    /// </summary>
    public static bool MayReturn(bool isSupervisor, bool isRequester) => isSupervisor && !isRequester;
}
