namespace Modules.Records.Application.DTOs;

/// <summary>Two names side by side before a merge, with the fields where they differ.</summary>
/// <param name="Problems">Why the two cannot be merged now; empty when they can.</param>
public sealed record NameMergePreviewDto(
    NameMergeSideDto First,
    NameMergeSideDto Second,
    IReadOnlyList<NameMergeFieldDto> Fields,
    Guid? DuplicateCandidateId,
    int? Score,
    IReadOnlyList<MatchEvidenceDto> Evidence,
    IReadOnlyList<string> Problems)
{
    public bool CanMerge => Problems.Count == 0;
}

/// <summary>
/// One of the two names. Report counts are the reviewer's own agency's; a merge also moves other
/// agencies' links, which are not counted here (issue #118).
/// </summary>
public sealed record NameMergeSideDto(
    Guid NameId,
    long RecordNumber,
    string NameType,
    string DisplayName,
    DateTime? DateOfBirth,
    int Arrests,
    int Citations,
    int Filings,
    int Involvements,
    int NibrsSegments,
    int Photos,
    int DetailRows,
    // The reviewer's agency's protection orders naming the person (roadmap 1.18); null, never 0, for a reviewer who
    // cannot read orders.
    int? ProtectionOrders = null,
    // The reviewer's agency's warrants on the person that the reviewer can see (roadmap 1.16); null, never 0, for a
    // reviewer who cannot read warrants.
    int? Warrants = null);

/// <summary>
/// A field the two names hold differently, as shown to the reviewer. The Social Security Number
/// is shown masked; the values themselves never leave the server.
/// </summary>
public sealed record NameMergeFieldDto(
    string Key,
    string Label,
    string? FirstDisplay,
    string? SecondDisplay,
    bool FirstIsEmpty,
    bool SecondIsEmpty);

/// <summary>One merge a name took part in, as survivor or as the retired record.</summary>
public sealed record NameMergeSummaryDto(
    Guid MergeId,
    Guid SurvivorNameId,
    long? SurvivorRecordNumber,
    Guid RetiredNameId,
    long? RetiredRecordNumber,
    DateTime MergedAtUtc,
    Guid MergedByUserId,
    string Reason,
    IReadOnlyList<MatchEvidenceDto> Evidence,
    int EntryCount,
    DateTime? UnmergedAtUtc,
    Guid? UnmergedByUserId,
    string? UnmergeReason,
    bool CanUndo)
{
    public bool IsUndone => UnmergedAtUtc.HasValue;
}

/// <summary>A record of the reader's agency linked to a name, which a reviewer can move to another name.</summary>
/// <param name="RecordType">One of <c>NameLinkRecordTypes.Relinkable</c>.</param>
/// <param name="Description">e.g. "Arrest AR-2026-000014" or "Victim 2 on incident 26-000031".</param>
/// <param name="Url">The record's page.</param>
public sealed record NameLinkDto(
    string RecordType,
    Guid RecordId,
    string Description,
    string Url,
    DateTime? Date);
