namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An arrest's custody record changed (post-MVP item 5). Carries where the person went before and now, by
/// <see cref="Common.ArrestCustodyAnswers"/>, because the message that tells the jail follows it (roadmap 1G.0, D26); of the rest only
/// which parts changed, not what they say: a person's nationality is not kept in the outbox or the audit trail.
/// </summary>
/// <param name="PreviousAnswer">Null while the arrest had none.</param>
/// <param name="Answer">Null when the answer was taken back.</param>
public sealed record ArrestCustodyUpdatedDomainEvent(
    Guid CustodyId, Guid ArrestId, Guid JurisdictionId, Guid AgencyId, string? PreviousAnswer, string? Answer,
    IReadOnlyList<string> ChangedFields, Guid UserId) : DomainEvent;
