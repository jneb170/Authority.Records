namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Two Master Name Index entries were merged: <paramref name="RetiredNameId"/> is retired into
/// <paramref name="SurvivorNameId"/>. Carries ids, the reviewer's reason, evidence catalogue codes
/// and how many things moved; never field values.
/// </summary>
public sealed record NameMergedDomainEvent(
    Guid MergeId,
    Guid JurisdictionId,
    Guid SurvivorNameId,
    Guid RetiredNameId,
    Guid? DuplicateCandidateId,
    string Reason,
    string EvidenceCodes,
    int EntryCount,
    Guid UserId) : DomainEvent;

/// <summary>A merge was undone: the retired name is back in the index with what came from it.</summary>
public sealed record NameUnmergedDomainEvent(
    Guid MergeId,
    Guid JurisdictionId,
    Guid SurvivorNameId,
    Guid RetiredNameId,
    string Reason,
    Guid UserId) : DomainEvent;

/// <summary>
/// A report's link to the Master Name Index moved from one name to another, by a merge, an
/// unmerge or a relink, raised by the record whose link moved. A snapshot of the name on the report
/// is not changed. <paramref name="RecordType"/> is one of <see cref="Common.NameLinkRecordTypes"/>.
/// </summary>
public sealed record NameLinkMovedDomainEvent(
    string RecordType,
    Guid RecordId,
    Guid FromNameId,
    Guid ToNameId,
    Guid? MergeId,
    string? Reason,
    Guid UserId) : DomainEvent;
