using Modules.Records.Domain.Entities.Lookups;

namespace Modules.Records.Domain.DomainEvents;

// State and national lookups (roadmap 1G.1). Each is written as the change's audit row in the save that makes the change (D17), and such a row is never purged: none
// holds an identifier, a name or a typed word.

/// <summary>
/// A person asked the state's switch something (D17): the lookup's id and its kind, and nothing else. Its audit row commits with the lookup's own row or not at all, and no
/// ask leaves before both have.
/// </summary>
public sealed record LookupAskedDomainEvent(Guid LookupId, Guid AgencyId, LookupKind Kind) : DomainEvent, IAgencyAuditedDomainEvent;

/// <summary>
/// The agency's record of a person as an operator of the state's system was made, changed or ended (D7). <paramref name="What"/> names the parts, never the state's ID.
/// </summary>
/// <param name="OperatorUserId">Whose record it is.</param>
public sealed record LookupOperatorChangedDomainEvent(Guid OperatorId, Guid AgencyId, Guid OperatorUserId, string What) : DomainEvent, IAgencyAuditedDomainEvent;
