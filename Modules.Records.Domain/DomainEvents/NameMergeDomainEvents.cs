namespace Modules.Records.Domain.DomainEvents;

/// <summary>
/// Two Master Name Index entries were merged: <paramref name="RetiredNameId"/> is retired into
/// <paramref name="SurvivorNameId"/>. Carries ids, the reviewer's reason, evidence catalogue codes
/// and how many things moved; never field values. <paramref name="EntryCount"/> counts what the merging user's agency
/// may see (roadmap 1.3, D35): the changes to the names themselves, and the links on that agency's own records; each
/// other agency whose records' links moved gets its own <see cref="NameMergeLinksMovedDomainEvent"/>. The audit row leaves
/// <paramref name="EvidenceCodes"/> out: they can tell of a detail learned from a sealed report (roadmap 1.20; 3.3 D18).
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

/// <summary>
/// A name merge moved <paramref name="LinksMoved"/> links on one agency's records (arrests, citations, filings, people
/// on reports, NIBRS victims and offenders) to the surviving name (roadmap 1.3, D35). Raised once for each agency
/// other than the merging user's whose records' links moved, and audited in that agency with its own count, so each
/// agency's audit readers see their own changes and nothing of another's. The merging user's agency has its count in
/// <see cref="NameMergedDomainEvent"/>.
/// </summary>
public sealed record NameMergeLinksMovedDomainEvent(
    Guid MergeId,
    Guid JurisdictionId,
    Guid AgencyId,
    Guid SurvivorNameId,
    Guid RetiredNameId,
    int LinksMoved,
    Guid UserId) : DomainEvent, IAgencyAuditedDomainEvent;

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
