using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.Common.Paging;
using Modules.Records.Domain.Entities.Evidence;

namespace Modules.Records.Application.Evidence.Inventories;

/// <summary>A count just opened (roadmap 1.11, D19): its id, its number and how many items the system places there.</summary>
public sealed record EvidenceInventoryOpened(Guid Id, long RecordNumber, int ExpectedCount) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() => [AuditSubject.ById(AuditSubjects.EvidenceInventory, Id)];
}

/// <summary>What the count says of one scanned tag: found where the system places it, elsewhere, unexpected, or no tag of the agency's.</summary>
public sealed record EvidenceInventoryTagDto(string TagNumber, EvidenceInventoryResult Result);

/// <summary>A batch of scans recorded.</summary>
/// <param name="LinesAdded">How many lines it added: none for a tag the count already says the same of.</param>
/// <param name="Tags">What the count now says of each tag sent, once each, in the order they were scanned.</param>
public sealed record EvidenceInventoryScansRecorded(Guid Id, int LinesAdded, IReadOnlyList<EvidenceInventoryTagDto> Tags);

/// <summary>One count in the list of them.</summary>
/// <param name="LocationPath">The counted location's path when the count opened.</param>
/// <param name="ClosedByName">Who completed or cancelled it, who may not be its conductor when it is an inventory.</param>
/// <param name="DiscrepancyCount">Its discrepancies; null until it is completed.</param>
public sealed record EvidenceInventoryListItemDto(
    Guid Id,
    long RecordNumber,
    EvidenceInventoryKind Kind,
    EvidenceInventoryStatus Status,
    Guid LocationId,
    string LocationPath,
    Guid ConductorUserId,
    string ConductorName,
    DateTime OpenedAtUtc,
    DateTime? CompletedAtUtc,
    DateTime? CancelledAtUtc,
    string? ClosedByName,
    int ExpectedCount,
    int? DiscrepancyCount) : IAuditSubject
{
    public AuditSubject GetAuditSubject() => AuditSubject.ById(AuditSubjects.EvidenceInventory, Id);
}

/// <summary>How many tags of a count have each outcome now (a tag's outcome is its last line).</summary>
/// <param name="StillToFind">Expected and not scanned yet; none once it is completed.</param>
/// <param name="Discrepancies">Found elsewhere, unexpected, unknown and missing tags together.</param>
public sealed record EvidenceInventoryTotalsDto(
    int StillToFind, int Found, int FoundElsewhere, int Unexpected, int UnknownTag, int MovedDuringCount, int Missing, int Discrepancies);

/// <summary>
/// The item a line's tag is on, to a reader who may see that item: where the system had it when the line was recorded, and where it
/// is now, so a discrepancy already resolved by a custody act shows as such.
/// </summary>
/// <param name="TagOnly">
/// Under a legal hold, and told by its tag and where it is kept now alone, as <see cref="Items.EvidenceItemDto.TagOnly"/>: everything else is
/// null or false, where the system had it among it, which is a part of its chain.
/// </param>
/// <param name="DisposedKindNow">
/// The kind of the custody event that ended its custody; of an item still in storage, of the destruction that waits for its witness.
/// </param>
/// <param name="IsReportedMissingNow">A report that it is missing waits for a second person: its status and location are still those before it.</param>
public sealed record EvidenceInventoryItemDto(
    Guid Id,
    bool TagOnly,
    string? CategoryCode,
    EvidenceStatus? StatusThen,
    Guid? LocationIdThen,
    string? LocationPathThen,
    EvidenceStatus? StatusNow,
    Guid? LocationIdNow,
    string? LocationPathNow,
    string? DisposedKindNow,
    bool IsReportedMissingNow);

/// <summary>What a count says of one tag: its last line.</summary>
/// <param name="ScannedLocationId">Where it was scanned; null when no scan found it.</param>
/// <param name="Item">Null for an unknown tag, and for an item the reader may not see (D24), which shows as its tag only.</param>
public sealed record EvidenceInventoryLineDto(
    int Sequence,
    string TagNumber,
    EvidenceInventoryResult Result,
    Guid? ScannedLocationId,
    string? ScannedLocationPath,
    DateTime RecordedAtUtc,
    string RecordedByName,
    EvidenceInventoryItemDto? Item);

/// <summary>
/// One count with its totals and a page of its tags (roadmap 1.11, D19). Its access row names the count, and each item the page
/// shows more of than its tag.
/// </summary>
/// <param name="ClosedByName">Who completed or cancelled it.</param>
/// <param name="Lines">The tags asked for (<see cref="EvidenceInventoryShow"/>), by tag.</param>
public sealed record EvidenceInventoryDto(
    Guid Id,
    long RecordNumber,
    EvidenceInventoryKind Kind,
    EvidenceInventoryStatus Status,
    Guid LocationId,
    string LocationPath,
    Guid OpenedByUserId,
    string OpenedByName,
    DateTime OpenedAtUtc,
    Guid ConductorUserId,
    string ConductorName,
    Guid? WitnessUserId,
    string? WitnessName,
    DateTime? CompletedAtUtc,
    DateTime? CancelledAtUtc,
    string? ClosedByName,
    string? CancelReason,
    int ExpectedCount,
    EvidenceInventoryTotalsDto Totals,
    EvidenceInventoryShow Show,
    PagedResult<EvidenceInventoryLineDto> Lines) : IAuditSubjects
{
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Lines.Items.Where(l => l.Item is not null).Select(l => AuditSubject.ById(AuditSubjects.EvidenceItem, l.Item!.Id))
            .Prepend(AuditSubject.ById(AuditSubjects.EvidenceInventory, Id));
}
