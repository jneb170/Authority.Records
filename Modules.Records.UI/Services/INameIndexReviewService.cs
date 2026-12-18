using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;

using Modules.Records.Application.Names.Merging.Commands.MergeNames;

namespace Modules.Records.UI.Services;

/// <summary>Master Name Index upkeep: the duplicate queue, the nickname table and merges.</summary>
public interface INameIndexReviewService
{
    Task<NameDuplicatePageDto> GetDuplicatesAsync(string status, int skip, int take);
    Task DismissDuplicateAsync(Guid candidateId);
    Task ReopenDuplicateAsync(Guid candidateId);
    Task<NameDuplicateScanResult> ScanDuplicatesNowAsync();

    Task<NicknamePageDto> GetNicknamesAsync(string? search, bool includeInactive, int skip, int take);
    Task<Guid> AddNicknameAsync(string givenName, string nickname);
    Task SetNicknameActiveAsync(Guid nicknameId, bool isActive);
    Task<int> LoadStandardNicknamesAsync();

    // Merge (phase 2c); unmerge and relink are the React name screen's (classic retirement B8c)
    Task<NameMergePreviewDto?> GetMergePreviewAsync(long firstRecordNumber, long secondRecordNumber);
    Task<MergeNamesResult> MergeAsync(Guid survivorNameId, Guid retiredNameId, IReadOnlyList<string> fieldsFromRetired, string reason, Guid? duplicateCandidateId);
}
