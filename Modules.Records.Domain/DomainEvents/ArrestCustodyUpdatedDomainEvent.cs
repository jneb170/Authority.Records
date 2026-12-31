namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// An arrest's custody record changed (post-MVP item 5). Carries where the person went before and now, by
/// <see cref="Common.ArrestCustodyAnswers"/>, because the message that tells the jail follows it (roadmap 1G.0, D26); of the rest only
/// which parts changed, not what they say: neither whether the person is a foreign national nor of which country is kept in the outbox,
/// and the audit entry has them only among its old and new values, for who may open the arrest (<see cref="Common.ArrestCustodyFields.ChangeLabel"/>).
/// </summary>
/// <param name="PreviousAnswer">Null while the arrest had none.</param>
/// <param name="Answer">Null when the answer was taken back.</param>
public sealed record ArrestCustodyUpdatedDomainEvent(
    Guid CustodyId, Guid ArrestId, Guid JurisdictionId, Guid AgencyId, string? PreviousAnswer, string? Answer,
    IReadOnlyList<string> ChangedFields, Guid UserId) : DomainEvent;
