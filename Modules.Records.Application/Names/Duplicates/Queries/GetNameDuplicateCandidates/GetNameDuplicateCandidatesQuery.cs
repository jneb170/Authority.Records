using Modules.Records.Application.Abstractions.Audit;
using MediatR;
using Modules.Records.Application.Abstractions;
using Modules.Records.Application.DTOs;
using Modules.Records.Domain.Entities;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;

/// <summary>
/// A page of the possible duplicate queue, strongest first, with both names, the evidence and
/// when the scan last ran. The evidence says what matched, never the values (no SSN, licence
/// or other identifier numbers).
/// </summary>
[RequiresPermission(Permissions.NameMerge)]
[Audited(AuditKind.List)]
public sealed record GetNameDuplicateCandidatesQuery(
    [property: AuditKeep] string Status = NameDuplicateStatuses.Open,
    int Skip = 0,
    int Take = GetNameDuplicateCandidatesQuery.DefaultPageSize) : IRequest<NameDuplicatePageDto>
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
}

/// <param name="LastScanCountsWithheld">
/// True when the last scan's counts (<see cref="LastNamesScanned"/>, <see cref="LastPairsFound"/>,
/// <see cref="LastPairsClosed"/>) may be withheld from this reviewer: they are all 0 after a scan, and the reviewer does not
/// see every name of the index (roadmap 1.3, D15), so 0 may stand for counts withheld because a name is hidden from them.
/// The queue then says when the scan ran, never "0 pairs added". Worked out from the counts given and the reviewer's access
/// only (as the classic page did), so it says nothing of whether a hidden name exists that the counts did not.
/// </param>
public sealed record NameDuplicatePageDto(
    IReadOnlyList<NameDuplicateCandidateDto> Items,
    int TotalCount,
    int OpenCount,
    DateTime? LastScanCompletedAtUtc,
    int LastNamesScanned,
    int LastPairsFound,
    int LastPairsClosed,
    bool LastScanCountsWithheld = false) : IAuditSubjects
{
    /// <summary>Both names of every pair on the page: each was shown to the reviewer.</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() => Items
        .SelectMany(pair => new[] { pair.First, pair.Second })
        .Select(side => new AuditSubject(AuditSubjects.Name, side.NameId, side.RecordNumber))
        .Distinct();
}

public sealed record NameDuplicateCandidateDto(
    Guid Id,
    string Status,
    string? ClosedReason,
    int Score,
    MatchStrength Strength,
    IReadOnlyList<MatchEvidenceDto> Evidence,
    NameDuplicateSideDto First,
    NameDuplicateSideDto Second,
    DateTime FirstFoundAtUtc,
    DateTime LastFoundAtUtc,
    DateTime? ReviewedAtUtc,
    Guid? ReviewedByUserId);

/// <summary>One of the two names. <see cref="IsAvailable"/> is false for a name that was deleted since.</summary>
public sealed record NameDuplicateSideDto(
    Guid NameId,
    long? RecordNumber,
    string? NameType,
    string? LastOrBusinessName,
    string? FirstName,
    string? MiddleName,
    DateTime? DateOfBirth,
    bool IsAvailable);
