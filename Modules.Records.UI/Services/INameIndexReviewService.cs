using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;
using Modules.Records.Application.Names.Queries.FindNameMatches;

using Modules.Records.Application.Names.Merging.Commands.MergeNames;
using Modules.Records.Application.Names.Merging.Commands.RelinkNameRecord;
using Modules.Records.Application.Names.Merging.Commands.UnmergeName;

namespace Modules.Records.UI.Services;

/// <summary>Master Name Index upkeep: possible matches on entry, the duplicate queue and the nickname table.</summary>
public interface INameIndexReviewService
{
    Task<IReadOnlyList<NameMatchCandidateDto>> FindMatchesAsync(FindNameMatchesQuery query, CancellationToken cancellationToken = default);

    Task<NameDuplicatePageDto> GetDuplicatesAsync(string status, int skip, int take);
    Task DismissDuplicateAsync(Guid candidateId);
    Task ReopenDuplicateAsync(Guid candidateId);
    Task<NameDuplicateScanResult> ScanDuplicatesNowAsync();

    Task<NicknamePageDto> GetNicknamesAsync(string? search, bool includeInactive, int skip, int take);
    Task<Guid> AddNicknameAsync(string givenName, string nickname);
    Task SetNicknameActiveAsync(Guid nicknameId, bool isActive);
    Task<int> LoadStandardNicknamesAsync();

    // Merge, unmerge and relink (phase 2c)
    Task<NameMergePreviewDto?> GetMergePreviewAsync(long firstRecordNumber, long secondRecordNumber);
    Task<MergeNamesResult> MergeAsync(Guid survivorNameId, Guid retiredNameId, IReadOnlyList<string> fieldsFromRetired, string reason, Guid? duplicateCandidateId);
    Task<UnmergeNameResult> UnmergeAsync(Guid mergeId, string reason);
    Task<IReadOnlyList<NameMergeSummaryDto>> GetMergesAsync(Guid nameId);
    Task<IReadOnlyList<NameLinkDto>> GetLinksAsync(Guid nameId);
    Task<RelinkNameRecordResult> RelinkAsync(string recordType, Guid recordId, Guid fromNameId, Guid toNameId, string reason);
}
