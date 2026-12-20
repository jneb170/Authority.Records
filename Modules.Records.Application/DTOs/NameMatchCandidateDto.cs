using Modules.Records.Application.Abstractions.Audit;
using Modules.Records.Application.ReadModels;
using Modules.Records.Domain.Matching;

namespace Modules.Records.Application.DTOs;

/// <summary>
/// An existing name that may be the person or business being entered, with the evidence for
/// and against. Deliberately carries no SSN, licence number or organization identifier: the
/// evidence says that they match, never what they are. <see cref="ClosedOn"/> is when an
/// organization closed (roadmap 1.13, D5); a closed one is listed after the open ones.
/// </summary>
public sealed record NameMatchCandidateDto(
    Guid NameId,
    long RecordNumber,
    string NameType,
    string LastOrBusinessName,
    string? FirstName,
    string? MiddleName,
    DateTime? DateOfBirth,
    int Score,
    MatchStrength Strength,
    bool HasConflicts,
    IReadOnlyList<MatchEvidenceDto> Evidence,
    DateOnly? ClosedOn = null) : IAuditSubject
{
    /// <summary>The candidate name, for the audit row of the match search that returned it (roadmap 1.4).</summary>
    public AuditSubject GetAuditSubject() => new(AuditSubjects.Name, NameId, RecordNumber);

    internal static NameMatchCandidateDto From(NameReadModel candidate, NameMatchResult result) => new(
        candidate.Id,
        candidate.RecordNumber,
        candidate.NameType,
        candidate.LastOrBusinessName,
        candidate.FirstName,
        candidate.MiddleName,
        candidate.DateOfBirth,
        result.Score,
        result.Strength,
        result.HasConflicts,
        result.Evidence.Select(MatchEvidenceDto.From).ToList(),
        candidate.NameType == Domain.Common.NameTypes.Business ? candidate.ClosedOn : null);
}

public sealed record MatchEvidenceDto(string Code, MatchStrength Strength, int Points, string Description)
{
    internal static MatchEvidenceDto From(MatchEvidence e) => new(e.Code, e.Strength, e.Points, e.Description);
}
