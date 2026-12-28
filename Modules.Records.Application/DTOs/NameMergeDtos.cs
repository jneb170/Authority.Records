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
/// agencies' links, which are not counted here (issue #118). A count of a record type the reviewer
/// cannot read (its module switched off, or its read permission not held) is null, never 0, which
/// would say there are none (roadmap 1.3).
/// </summary>
/// <param name="Arrests">Null without <c>arrest.read</c>.</param>
/// <param name="Citations">Null without <c>citation.read</c>.</param>
/// <param name="Filings">Case filings naming the person; null unless the reviewer can read cases.</param>
/// <param name="Involvements">Report involvements on reports the reviewer can read; null when they can read none.</param>
/// <param name="NibrsSegments">NIBRS victims and offenders; null without <c>incident.read</c>.</param>
public sealed record NameMergeSideDto(
    Guid NameId,
    long RecordNumber,
    string NameType,
    string DisplayName,
    DateTime? DateOfBirth,
    int? Arrests,
    int? Citations,
    int? Filings,
    int? Involvements,
    int? NibrsSegments,
    int Photos,
    int DetailRows,
    // The reviewer's agency's protection orders naming the person (roadmap 1.18); null, never 0, for a reviewer who
    // cannot read orders.
    int? ProtectionOrders = null,
    // The reviewer's agency's warrants on the person that the reviewer can see (roadmap 1.16); null, never 0, for a
    // reviewer who cannot read warrants.
    int? Warrants = null,
    // The reviewer's agency's files on the name, removed ones left out (roadmap 1.8, D35): the merge moves every agency's, but
    // another agency's are never counted (D11).
    int Attachments = 0,
    // The reviewer's agency's field contacts the person is on that the reviewer can see (roadmap 1.17); null, never 0, for a
    // reviewer who cannot read field contacts.
    int? FieldContacts = null,
    // The reviewer's agency's requests to give evidence back to them, with an item the reviewer can see (roadmap 1.11); null, never 0, for
    // someone who does not work on them.
    int? EvidenceReturns = null);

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

/// <summary>
/// One merge a name took part in, as survivor or as the retired record. It carries no count of what the merge moved:
/// that spans every agency's records (1.25 PR 12c; the merge's own result and each agency's audit row count per
/// agency, roadmap 1.3, D35).
/// </summary>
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
/// <param name="IsFixed">It cannot be moved any more, as it says what was done or asked: a disposition request that is closed, or part of which was carried out.</param>
public sealed record NameLinkDto(
    string RecordType,
    Guid RecordId,
    string Description,
    string Url,
    DateTime? Date,
    bool IsFixed = false);
