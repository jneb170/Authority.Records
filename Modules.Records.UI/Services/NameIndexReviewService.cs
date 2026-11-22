using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Names.Duplicates.Commands.DismissNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ReopenNameDuplicate;
using Modules.Records.Application.Names.Duplicates.Commands.ScanNameDuplicates;
using Modules.Records.Application.Names.Duplicates.Queries.GetNameDuplicateCandidates;
using Modules.Records.Application.Names.Nicknames.Commands.AddNickname;
using Modules.Records.Application.Names.Nicknames.Commands.LoadStandardNicknames;
using Modules.Records.Application.Names.Nicknames.Commands.SetNicknameActive;
using Modules.Records.Application.Names.Nicknames.Queries.GetNicknames;
using Modules.Records.Application.Names.Queries.FindNameMatches;

namespace Modules.Records.UI.Services;

public sealed class NameIndexReviewService : INameIndexReviewService
{
    private readonly ISender _sender;

    public NameIndexReviewService(ISender sender) => _sender = sender;

    public Task<IReadOnlyList<NameMatchCandidateDto>> FindMatchesAsync(FindNameMatchesQuery query, CancellationToken cancellationToken = default) =>
        _sender.Send(query, cancellationToken);

    public Task<NameDuplicatePageDto> GetDuplicatesAsync(string status, int skip, int take) =>
        _sender.Send(new GetNameDuplicateCandidatesQuery(status, skip, take));

    public Task DismissDuplicateAsync(Guid candidateId) =>
        _sender.Send(new DismissNameDuplicateCommand(candidateId));

    public Task ReopenDuplicateAsync(Guid candidateId) =>
        _sender.Send(new ReopenNameDuplicateCommand(candidateId));

    public Task<NameDuplicateScanResult> ScanDuplicatesNowAsync() =>
        _sender.Send(new ScanNameDuplicatesCommand());

    public Task<NicknamePageDto> GetNicknamesAsync(string? search, bool includeInactive, int skip, int take) =>
        _sender.Send(new GetNicknamesQuery(search, includeInactive, skip, take));

    public Task<Guid> AddNicknameAsync(string givenName, string nickname) =>
        _sender.Send(new AddNicknameCommand(givenName, nickname));

    public Task SetNicknameActiveAsync(Guid nicknameId, bool isActive) =>
        _sender.Send(new SetNicknameActiveCommand(nicknameId, isActive));

    public Task<int> LoadStandardNicknamesAsync() =>
        _sender.Send(new LoadStandardNicknamesCommand());
}
