namespace Modules.Records.Domain.DomainEvents;

/// <summary>What happened to a count of the agency's evidence (roadmap 1.11, D19).</summary>
public static class EvidenceInventoryChanges
{
    public const string Opened = "Opened";
    public const string Completed = "Completed";
    public const string Cancelled = "Cancelled";
}

/// <summary>
/// An inventory or audit of a storage location was opened, completed or cancelled (roadmap 1.11, D19). Ids, codes and counts by
/// outcome only: never a tag, which would tell an audit reader the state of an item they may not see (D24), nor the reason a count
/// was cancelled, which is among the entry's old and new values (roadmap 1.4), for who may open the count.
/// </summary>
/// <param name="Kind">Inventory or audit.</param>
/// <param name="LocationId">The location counted, with every one beneath it.</param>
/// <param name="Expected">How many items the system placed there when it opened. The outcomes are given when it is completed.</param>
public sealed record EvidenceInventoryChangedDomainEvent(
    Guid EvidenceInventoryId,
    Guid JurisdictionId,
    Guid AgencyId,
    string Change,
    string Kind,
    Guid LocationId,
    Guid ConductorUserId,
    Guid? WitnessUserId,
    int Expected,
    int? Found = null,
    int? FoundElsewhere = null,
    int? Unexpected = null,
    int? UnknownTag = null,
    int? MovedDuringCount = null,
    int? Missing = null)
    : DomainEvent;
