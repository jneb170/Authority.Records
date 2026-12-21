using MediatR;
using Modules.Records.Application.DTOs;
using Modules.Records.Application.Picklists.Commands.CreatePicklistItem;
using Modules.Records.Application.Picklists.Queries.GetPicklistItems;
using Modules.Records.Application.Picklists.Queries.GetPicklistItemCodesByIds;
using Modules.Records.Application.Picklists.Queries.GetPicklistItemsByIds;

namespace Modules.Records.UI.Services;

public sealed class PicklistService : IPicklistService
{
    private readonly ISender _sender;

    public PicklistService(ISender sender) => _sender = sender;

    public Task<IReadOnlyList<PicklistItemDto>> GetItemsAsync(string picklistType, bool activeOnly = true) =>
        _sender.Send(new GetPicklistItemsQuery(picklistType, activeOnly));

    public Task<Dictionary<Guid, string>> GetItemsByIdsAsync(IReadOnlyList<Guid> ids) =>
        _sender.Send(new GetPicklistItemsByIdsQuery(ids));

    public Task<Dictionary<Guid, string>> GetItemCodesByIdsAsync(IReadOnlyList<Guid> ids) =>
        ids.Count == 0 ? Task.FromResult(new Dictionary<Guid, string>()) : _sender.Send(new GetPicklistItemCodesByIdsQuery(ids));

    public Task<Guid> CreateItemAsync(string picklistType, string value, string label, int sortOrder) =>
        _sender.Send(new CreatePicklistItemCommand(picklistType, value, label, sortOrder));
}
