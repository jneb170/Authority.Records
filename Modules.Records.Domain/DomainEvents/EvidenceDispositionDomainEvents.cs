namespace Modules.Records.Domain.DomainEvents;

/// <summary>What happened to a disposition request (roadmap 1.11, D14).</summary>
public static class EvidenceDispositionChanges
{
    public const string Requested = "Requested";
    public const string TermsChanged = "TermsChanged";
    public const string ItemsAdded = "ItemsAdded";
    public const string ItemsRemoved = "ItemsRemoved";
    public const string CaseOfficerSignedOff = "CaseOfficerSignedOff";

    /// <summary>A supervisor signed in place of a case officer who has left the agency (D15).</summary>
    public const string SupervisorSignedOff = "SupervisorSignedOff";

    public const string ProsecutorSignOffRecorded = "ProsecutorSignOffRecorded";
    public const string Approved = "Approved";
    public const string Denied = "Denied";
    public const string Cancelled = "Cancelled";

    /// <summary>A destruction was recorded and waits for its witness.</summary>
    public const string WitnessAwaited = "WitnessAwaited";

    public const string CarriedOut = "CarriedOut";

    /// <summary>Whom a return goes back to was moved to another person or organization, which sets the sign-offs and the approval aside (D17).</summary>
    public const string RecipientRelinked = "RecipientRelinked";

    /// <summary>
    /// The recipient's record was merged into another, or the merge undone: the same person or organization, so nothing is set aside.
    /// </summary>
    public const string RecipientMoved = "RecipientMoved";
}

/// <summary>
/// Someone acted on a request to dispose of evidence (roadmap 1.11, D14). Ids and codes only: never a reason, a note, the prosecutor's
/// name or document, the party, whom a return goes back to, or that a court order is its basis.
/// </summary>
/// <param name="Change">One of <see cref="EvidenceDispositionChanges"/>.</param>
/// <param name="Kind">The kind of disposition asked for.</param>
/// <param name="TermsVersion">The version of the terms the act was on: a sign-off or a decision stands for that version alone.</param>
/// <param name="EvidenceItemIds">The items the act was on.</param>
public sealed record EvidenceDispositionChangedDomainEvent(
    Guid EvidenceDispositionRequestId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Change,
    string Kind,
    int TermsVersion,
    IReadOnlyList<Guid> EvidenceItemIds)
    : DomainEvent;
