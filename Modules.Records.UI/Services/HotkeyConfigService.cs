using MediatR;
using Modules.Records.Application.Configurations.Queries.GetClientSettings;
using Modules.Records.Application.Hotkeys;

namespace Modules.Records.UI.Services;

public sealed class HotkeyConfigService : IHotkeyConfigService
{
    private readonly ISender _sender;

    // Lazy<Task<T>> ensures only ONE DB call is ever made, even if multiple
    // components call GetBindingsAsync() concurrently before the first completes.
    private Lazy<Task<MyHotkeysDto?>>? _lazy;

    public HotkeyConfigService(ISender sender) => _sender = sender;

    public async Task<HotkeyBindings> GetBindingsAsync() => ToBindings((await LoadedAsync())?.Effective);

    public async Task<HotkeyBindings> GetAgencyBindingsAsync() => ToBindings((await LoadedAsync())?.Agency);

    private Task<MyHotkeysDto?> LoadedAsync()
    {
        _lazy ??= new Lazy<Task<MyHotkeysDto?>>(LoadAsync);
        return _lazy.Value;
    }

    private static HotkeyBindings ToBindings(ClientHotkeysDto? keys) =>
        keys is null ? HotkeyBindings.Default : new HotkeyBindings(keys.New, keys.Modify, keys.Save, keys.Release);

    // The jurisdiction's shortcuts, and the signed-in user's own in place of any they set (roadmap 5.3): the same answer the
    // React app reads. Null when it cannot be read: the defaults apply.
    private async Task<MyHotkeysDto?> LoadAsync()
    {
        try
        {
            return await _sender.Send(new GetMyHotkeysQuery());
        }
        catch
        {
            return null;
        }
    }

    public void InvalidateCache() => _lazy = null;
}
