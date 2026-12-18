using Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;

namespace Modules.Records.UI.Services;

/// <summary>
/// Master Name Index upkeep on the classic Nicknames page: the nickname table. The duplicate queue and merges are the
/// React screens' (classic retirement B9), unmerge and relink the React name's (B8c), each over <c>/api/v1</c>.
/// </summary>
public interface INameIndexReviewService
{
    Task<NicknamePageDto> GetNicknamesAsync(string? search, bool includeInactive, int skip, int take);
    Task<Guid> AddNicknameAsync(string givenName, string nickname);
    Task SetNicknameActiveAsync(Guid nicknameId, bool isActive);
    Task<int> LoadStandardNicknamesAsync();
}
