using MediatR;
using Modules.Records.Application.Names.Nicknames.Commands.AddNickname;
using Modules.Records.Application.Names.Nicknames.Commands.LoadStandardNicknames;
using Modules.Records.Application.Names.Nicknames.Commands.SetNicknameActive;
using Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;

namespace Modules.Records.UI.Services;

public sealed class NameIndexReviewService : INameIndexReviewService
{
    private readonly ISender _sender;

    public NameIndexReviewService(ISender sender) => _sender = sender;

    public Task<NicknamePageDto> GetNicknamesAsync(string? search, bool includeInactive, int skip, int take) =>
        _sender.Send(new GetNicknamesQuery(search, includeInactive, skip, take));

    public Task<Guid> AddNicknameAsync(string givenName, string nickname) =>
        _sender.Send(new AddNicknameCommand(givenName, nickname));

    public Task SetNicknameActiveAsync(Guid nicknameId, bool isActive) =>
        _sender.Send(new SetNicknameActiveCommand(nicknameId, isActive));

    public Task<int> LoadStandardNicknamesAsync() =>
        _sender.Send(new LoadStandardNicknamesCommand());
}
