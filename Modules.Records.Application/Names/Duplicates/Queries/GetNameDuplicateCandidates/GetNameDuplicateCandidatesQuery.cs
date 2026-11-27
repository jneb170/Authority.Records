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
    string Status = NameDuplicateStatuses.Open,
    int Skip = 0,
    int Take = GetNameDuplicateCandidatesQuery.DefaultPageSize) : IRequest<NameDuplicatePageDto>
{
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
}

public sealed record NameDuplicatePageDto(
    IReadOnlyList<NameDuplicateCandidateDto> Items,
    int TotalCount,
    int OpenCount,
    DateTime? LastScanCompletedAtUtc,
    int LastNamesScanned,
    int LastPairsFound,
    int LastPairsClosed) : IAuditSubjects
{
    /// <summary>Both names of each pair the page returned, as a names list records its names (1.25 PR 12c review).</summary>
    public IEnumerable<AuditSubject> GetAuditSubjects() =>
        Items.SelectMany(pair => new[] { AuditSubject.ById(AuditSubjects.Name, pair.First.NameId), AuditSubject.ById(AuditSubjects.Name, pair.Second.NameId) });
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
