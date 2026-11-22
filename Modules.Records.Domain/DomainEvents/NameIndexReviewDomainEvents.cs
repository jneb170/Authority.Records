namespace Modules.Records.Domain.DomainEvents;

// Nickname pairs are reference data (William and Bill), not personal data, so the events carry the names.

public sealed record NameNicknameAddedDomainEvent(
    Guid NicknameId,
    Guid JurisdictionId,
    string GivenName,
    string Nickname) : DomainEvent;

public sealed record NameNicknameDeactivatedDomainEvent(Guid NicknameId, Guid JurisdictionId) : DomainEvent;

public sealed record NameNicknameActivatedDomainEvent(Guid NicknameId, Guid JurisdictionId) : DomainEvent;

/// <summary>Raised once when standard pairs are loaded into a jurisdiction, with how many were added.</summary>
public sealed record NameNicknamesLoadedDomainEvent(Guid JurisdictionId, int Added) : DomainEvent;

/// <summary>A reviewer marked two possible duplicate names as not the same. Ids only.</summary>
public sealed record NameDuplicateDismissedDomainEvent(
    Guid CandidateId,
    Guid JurisdictionId,
    Guid FirstNameId,
    Guid SecondNameId,
    Guid UserId) : DomainEvent;

/// <summary>A reviewer put a pair marked "not the same" back on the duplicate queue. Ids only.</summary>
public sealed record NameDuplicateReopenedDomainEvent(
    Guid CandidateId,
    Guid JurisdictionId,
    Guid FirstNameId,
    Guid SecondNameId,
    Guid UserId) : DomainEvent;
